namespace Domain.Events;

/// <summary>A machine and everything its rent made are gone from the provider: it costs nothing from here.</summary>
public class MachineReleasedV1 : Evento.Event
{
    public MachineReleasedV1(string machineId, string reason, DateTime releasedAt, IDictionary<string, string> metadata)
    {
        MachineId = machineId;
        Reason = reason;
        ReleasedAt = releasedAt;
        Metadata = metadata;
    }

    public string MachineId { get; }
    public string Reason { get; }
    public DateTime ReleasedAt { get; }
    public IDictionary<string, string> Metadata { get; }
}
