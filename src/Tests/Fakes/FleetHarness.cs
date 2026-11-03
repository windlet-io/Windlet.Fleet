using Adapter;
using Domain.Services;
using Evento;
using Microsoft.Extensions.Logging.Abstractions;

namespace Tests.Fakes;

/// <summary>
/// The fleet as the host wires it, in memory: the Worker writing through one repository, every payload validated against the
/// catalogue, one fake provider. What market-pm decides arrives as its commands, sent here like any other. The time is the test's.
/// </summary>
public sealed class FleetHarness
{
    public const string MachineId = "7c1d2e3f-4a5b-4c6d-8e7f-9a0b1c2d3e4f";
    public const string OtherMachineId = "8d2e3f4a-5b6c-4d7e-9f8a-0b1c2d3e4f5a";
    public const string Prefix = "windlet-test-m-";
    public const string Script = "#!/bin/sh\necho the-one-time-enrolment";
    public static readonly string Name = MachineNames.Of(Prefix, MachineId);
    public static readonly DateTime Start = new(2026, 11, 3, 9, 0, 0, DateTimeKind.Utc);

    public InMemoryDomainRepository Store { get; } = new();
    public FakeProvisioner Provider { get; } = new();
    public FakeProvisioner OtherProvider { get; } = new();
    public Worker Worker { get; }
    public DateTime Now { get; set; } = Start;

    public FleetHarness(IDomainRepository? store = null)
    {
        Provider.UtcNow = () => Now;
        OtherProvider.UtcNow = () => Now;
        Worker = new Worker(store ?? Store, new WorkerOptions
        {
            UtcNow = () => Now,
            MachineNamePrefix = Prefix,
            Provisioners = new Dictionary<string, IProvisioner> { ["fake"] = Provider, ["other"] = OtherProvider }
        }, NullLogger.Instance, SchemaCatalogue.FromDirectory());
    }

    /// <summary>Sends a sample through the Worker, at the harness's time (the CloudEvent's time is the edge's stamp, the command's $applies).</summary>
    public void Send(string sample, Dictionary<string, dynamic?>? edits = null) =>
        Worker.Process(Helpers.BuildCloudRequest($"./PayloadSamples/{sample}.json", edits ?? [], Now));

    public List<Event> Stream(string id = MachineId) => Store.EventStore.TryGetValue(id, out var e) ? e : [];
}
