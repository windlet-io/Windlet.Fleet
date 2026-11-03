using Adapter;
using Evento;
using Grpc.Core;
using KurrentDB.Client;

namespace Host;

/// <summary>
/// The store's repository with KurrentDB's own exceptions read as the fleet's: a deleted stream as an aggregate that is not
/// there (the fleet treats a tombstoned stream as one that never was), and a store that does not answer as
/// <see cref="StoreUnavailableException"/>, so the consumer leaves the command queued instead of dead-lettering it.
/// </summary>
public sealed class StoreFaults(IDomainRepository inner) : IDomainRepository
{
    // A write to a deleted stream is not mapped: no replay can ever land it, so KurrentDB's own answer dead-letters the command
    // with its reason. A read of one is an aggregate that is not there.
    public IEnumerable<Event> Save<TAggregate>(TAggregate aggregate) where TAggregate : IAggregate => Call(() => inner.Save(aggregate), aggregate.AggregateId, read: false);

    public Task<IEnumerable<Event>> SaveAsync<TAggregate>(TAggregate aggregate) where TAggregate : IAggregate => Call(() => inner.SaveAsync(aggregate), aggregate.AggregateId, read: false);

    public TResult GetById<TResult>(string correlationId) where TResult : IAggregate, new() => Call(() => inner.GetById<TResult>(correlationId), correlationId, read: true);

    public TResult GetById<TResult>(string correlationId, int eventsToLoad) where TResult : IAggregate, new() =>
        Call(() => inner.GetById<TResult>(correlationId, eventsToLoad), correlationId, read: true);

    public void DeleteAggregate<TAggregate>(string correlationId, bool hard) => inner.DeleteAggregate<TAggregate>(correlationId, hard);

    private static T Call<T>(Func<T> call, string id, bool read)
    {
        try
        {
            return call();
        }
        catch (Exception ex) when (read && Find<StreamDeletedException>(ex))
        {
            throw new AggregateNotFoundException($"the stream of {id} was deleted");
        }
        catch (Exception ex) when (Unanswered(ex))
        {
            throw new StoreUnavailableException($"the store did not answer for {id}", ex);
        }
    }

    /// <summary>
    /// KurrentDB unreachable, without a leader, past its deadline, or any gRPC failure of the call (a restart mid-call surfaces as
    /// Internal or Cancelled), anywhere in what was thrown. KurrentDB answers about the stream or the append with a typed exception
    /// that wraps its RpcException (deleted, not found, wrong version, too large): that is the command's answer, and the search
    /// stops. Credentials it refuses (denied, not authenticated) are the host's configuration, not the command's: unanswered,
    /// so the host stops and the command stays queued for the host that is configured.
    /// </summary>
    public static bool Unanswered(Exception? exception)
    {
        for (var ex = exception; ex is not null; ex = ex.InnerException)
        {
            if (ex is AccessDeniedException or NotAuthenticatedException) return true;
            if (ex is StreamDeletedException or StreamNotFoundException or WrongExpectedVersionException
                or MaximumAppendSizeExceededException) return false;
            if (ex is DiscoveryException or NotLeaderException or TimeoutException) return true;
            if (ex is RpcException) return true;
            if (ex is AggregateException aggregate && aggregate.InnerExceptions.Any(Unanswered)) return true;
        }
        return false;
    }

    private static bool Find<T>(Exception? exception) where T : Exception
    {
        for (var ex = exception; ex is not null; ex = ex.InnerException)
        {
            if (ex is T) return true;
            if (ex is AggregateException aggregate && aggregate.InnerExceptions.Any(Find<T>)) return true;
        }
        return false;
    }
}
