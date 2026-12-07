using CloudEventData;
using Domain.Aggregates;
using Domain.Commands;
using Domain.Services;
using Evento;
using Microsoft.Extensions.Logging;

namespace Adapter;

/// <summary>The seams the Worker needs from the host: the platform clock (the fallback when a command carries no `time`), the providers by the catalogue's name, and this environment's machine names. Tests pin them.</summary>
public class WorkerOptions
{
    public Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;
    public IReadOnlyDictionary<string, IProvisioner> Provisioners { get; set; } = new Dictionary<string, IProvisioner>();
    public string MachineNamePrefix { get; set; } = new Settings().MachineNamePrefix;
}

public class Worker
{
    private readonly IDomainRepository _domainRepository;
    private readonly ILogger _logger;
    private readonly WorkerOptions _options;
    private readonly SchemaCatalogue? _schemas;

    private readonly Dictionary<string, Func<CloudEventRequest, Command>> _deserializers = CreateDeserializersMapping();

    public Worker(IDomainRepository domainRepository, ILogger logger) : this(domainRepository, new WorkerOptions(), logger) { }

    /// <param name="schemas">The command catalogue every payload is validated against before it is mapped; null validates nothing (a test of the domain alone).</param>
    public Worker(IDomainRepository domainRepository, WorkerOptions options, ILogger logger, SchemaCatalogue? schemas = null)
    {
        _domainRepository = domainRepository;
        _options = options;
        _logger = logger;
        _schemas = schemas;
    }

    public void Process(CloudEventRequest cloudRequest)
    {
        // A message without a schema or a source is the MESSAGE's fault: refused by name, dead-lettered by the consumer.
        if (cloudRequest.DataSchema is null)
            throw new ArgumentException($"CloudRequest '{cloudRequest.Id}' has no DataSchema: send '<command>/1.0', e.g. 'rent-machine/1.0'.");
        if (cloudRequest.Source is null)
            throw new ArgumentException($"CloudRequest '{cloudRequest.Id}' has no Source: send 'fleet'.");

        if (!_deserializers.ContainsKey(cloudRequest.DataSchema.ToString()))
            throw new Exception($"I can't find a mapper for schema:'{cloudRequest.DataSchema}' source:'{cloudRequest.Source}'");

        // Who sent it is the edge's, on every command and declared by no schema: lifted into the command's metadata (Windlet.Ui#48).
        var sender = Sender.Lift(cloudRequest);

        // A payload the schema refuses is the MESSAGE's fault: refused by name, never mapped, dead-lettered by the consumer.
        if (_schemas?.Validate(cloudRequest.DataSchema.ToString(), cloudRequest.Data?.ToString() ?? "null") is { } refusal)
            throw new ArgumentException($"'{cloudRequest.DataSchema}' refused the payload of CloudRequest '{cloudRequest.Id}': {refusal}");

        var command = _deserializers[cloudRequest.DataSchema.ToString()](cloudRequest)
            ?? throw new Exception($"I received CloudRequest Type:'{cloudRequest.Type}' Source:'{cloudRequest.Source}' Schema:'{cloudRequest.DataSchema}' but I was unable to deserialize a Command out of it");
        Sender.Record(command, sender);

        IAggregate aggregate;
        try
        {
            aggregate = command switch
            {
                RentMachine rent => Handle(rent),
                ReleaseMachine release => Handle(release),
                ReconcileMachines reconcile => Handle(reconcile),
                _ => throw new Exception($"Received CloudRequest Type:'{cloudRequest.Type}' Source:'{cloudRequest.Source}' Schema:'{cloudRequest.DataSchema}' but I can't find an available handler for it")
            };
        }
        catch (ProviderUndecidedException e)
        {
            // Transient appends nothing (ARCHITECTURE.md): the process manager sends the command again while it is still due.
            _logger.LogError("{Type}: the provider did not decide, nothing is recorded and the command can come again: {Why}", cloudRequest.Type, e.Message);
            return;
        }

        if (aggregate.UncommitedEvents().Any())
        {
            var events = aggregate.UncommitedEvents().ToList();
            _domainRepository.Save(aggregate);
            foreach (var evt in events)
                _logger.LogInformation("Handled '{Type}' AggregateId:'{Id}' [0]Resulted event:'{Event}'", cloudRequest.Type, aggregate.AggregateId, evt.GetType().Name);
        }
        else
            _logger.LogInformation("Handled CloudRequest Type:'{Type}' Source:'{Source}' Schema:'{Schema}' with no events to save", cloudRequest.Type, cloudRequest.Source, cloudRequest.DataSchema);
    }

    private static Dictionary<string, Func<CloudEventRequest, Command>> CreateDeserializersMapping()
    {
        var mappers = typeof(Worker).Assembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && t.Namespace == "Adapter.Mappers")
            .ToList();
        var deserialisers = new Dictionary<string, Func<CloudEventRequest, Command>>();
        foreach (var mapper in mappers)
        {
            var instance = Activator.CreateInstance(mapper);
            var schemaField = mapper.GetProperty("Schema")?.GetValue(instance)?.ToString();
            var methodInfo = mapper.GetMethod("Map");
            // A mapper's refusal is thrown as it was made, naming the field: not wrapped by the reflection that called it.
            Command func(CloudEventRequest request)
            {
                try
                {
                    return (Command)methodInfo!.Invoke(instance, [request])!;
                }
                catch (System.Reflection.TargetInvocationException e) when (e.InnerException is not null)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                    throw;
                }
            }
            deserialisers.Add(schemaField!, func);
        }
        return deserialisers;
    }

    /// <summary>A redelivered rent reaches a stream already decided, and calls no provider. An unknown provider is a refusal the order is told of.</summary>
    private IAggregate Handle(RentMachine command)
    {
        var aggregate = TryGet<Renting>(command.CorrelationId) ?? Renting.Create();
        aggregate.Rent(command, MachineNames.Of(_options.MachineNamePrefix, command.CorrelationId), _options.Provisioners.GetValueOrDefault(command.Provider), _options.UtcNow());
        return aggregate;
    }

    private IAggregate Handle(ReleaseMachine command)
    {
        if (TryGet<Renting>(command.CorrelationId) is not { } aggregate)
        {
            _logger.LogInformation("ReleaseMachine for an unknown machine — ignored");
            return NoOp();
        }
        Tell(aggregate.Release(command, _options.Provisioners, _options.UtcNow()));
        return aggregate;
    }

    /// <summary>
    /// Each machine is settled on its own and saved on its own stream: one that cannot be settled is named in the log, costs only itself
    /// this time, and the next reconcile finds it. A store that does not answer is a host fault, so a machine is never taken for one
    /// the store does not hold because the store could not say.
    /// </summary>
    private IAggregate Handle(ReconcileMachines command)
    {
        foreach (var (provider, provisioner) in _options.Provisioners)
        {
            IReadOnlyList<ProviderMachine> machines;
            try
            {
                machines = provisioner.Machines();
            }
            catch (Exception e) when (!HostFault.Is(e))
            {
                _logger.LogError(e, "ReconcileMachines: provider {Provider} did not list its machines, the next reconcile finds what it holds", provider);
                continue;
            }
            foreach (var listed in machines)
            {
                try
                {
                    Settle(command, provider, provisioner, listed);
                }
                catch (Exception e) when (!HostFault.Is(e))
                {
                    _logger.LogError(e, "ReconcileMachines: {Name} at {Provider} could not be settled, the next reconcile finds it if it is still listed", listed.Name, provider);
                }
            }
        }
        return NoOp();
    }

    private void Settle(ReconcileMachines command, string provider, IProvisioner provisioner, ProviderMachine listed)
    {
        if (MachineNames.IdOf(_options.MachineNamePrefix, listed.Name) is not { } id)
        {
            _logger.LogInformation("ReconcileMachines: {Name} at {Provider} is not under this environment's names — left alone", listed.Name, provider);
            return;
        }
        if (TryGet<Renting>(id) is not { } renting)
        {
            // A rent that did not hear back leaves exactly this, and its retry adopts the machine: released first, it would rent another.
            if (_options.UtcNow() - listed.CreatedAt < TimeSpan.FromSeconds(command.GraceSeconds))
            {
                _logger.LogInformation("ReconcileMachines: {Name} at {Provider} is not in the store yet — left for its rent", listed.Name, provider);
                return;
            }
            _logger.LogWarning("ReconcileMachines: {Name} at {Provider} is not in the store — released", listed.Name, provider);
            Tell(provisioner.Release(listed));
            return;
        }
        Tell(renting.Reconcile(command, listed, provisioner, _options.UtcNow()));
        if (!renting.UncommitedEvents().Any()) return;
        _domainRepository.Save(renting);
        _logger.LogInformation("ReconcileMachines: {Name} at {Provider} failed there — released", listed.Name, provider);
    }

    /// <summary>What could not go still costs, and no command will say so again if the process manager stops asking: named for a person.</summary>
    private void Tell(IReadOnlyList<string> left)
    {
        foreach (var what in left)
            _logger.LogError("Could not release {What}: it may still cost, and is tried again when the command comes again", what);
    }

    private T? TryGet<T>(string id) where T : class, IAggregate, new()
    {
        try
        {
            return _domainRepository.GetById<T>(id);
        }
        catch (AggregateNotFoundException)
        {
            return null;
        }
    }

    /// <summary>An aggregate with nothing to save, so Process ACKs the message instead of throwing "no handler".</summary>
    private static IAggregate NoOp() => Renting.Create();
}
