namespace Adapter;

/// <summary>
/// Tells a fault of the HOST from a fault of the MESSAGE. The consumer dead-letters a message only when the message is
/// at fault (it does not parse, no mapper knows it, its command failed in a way that earns the DLQ). When the host
/// cannot run its own code (a runtime file replaced under the running process by an SDK update, so that a message dies
/// decoding its envelope; an assembly that will not load; a type that will not initialise; no memory) the message is
/// innocent: the consumer leaves it unacknowledged and stops the host, the broker re-queues it when the connection
/// closes, and the restarted host handles it. So is it when the store does not answer (<see cref="StoreUnavailableException"/>):
/// a command that came during a restart of KurrentDB waits for it. A dead-lettered message is never replayed, so
/// dead-lettering an innocent one loses it.
/// </summary>
public static class HostFault
{
    /// <summary>True when the exception, or anything it wraps, says the host cannot run its own code or reach its store.</summary>
    public static bool Is(Exception? exception)
    {
        for (var ex = exception; ex is not null; ex = ex.InnerException)
        {
            if (ex is FileNotFoundException or FileLoadException or BadImageFormatException
                or TypeLoadException or MissingMemberException or TypeInitializationException or OutOfMemoryException
                or StoreUnavailableException)
                return true;
            if (ex is AggregateException aggregate && aggregate.InnerExceptions.Any(Is))
                return true;
        }
        return false;
    }
}
