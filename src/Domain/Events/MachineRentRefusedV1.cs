namespace Domain.Events;

/// <summary>A rent refused for good: nothing is rented, and the order that waits is told. Another try is another machine, with an id of its own.</summary>
public class MachineRentRefusedV1 : Evento.Event
{
    public MachineRentRefusedV1(string machineId, string order, string provider, string machineType, string reason, DateTime refusedAt, IDictionary<string, string> metadata)
    {
        MachineId = machineId;
        Order = order;
        Provider = provider;
        MachineType = machineType;
        Reason = reason;
        RefusedAt = refusedAt;
        Metadata = metadata;
    }

    public string MachineId { get; }
    public string Order { get; }
    public string Provider { get; }
    public string MachineType { get; }
    public string Reason { get; }
    public DateTime RefusedAt { get; }
    public IDictionary<string, string> Metadata { get; }
}
