namespace Domain.Events;

/// <summary>A provider accepted a rent: the machine costs from here until it is released. Its node's name is <see cref="Name"/>.</summary>
public class MachineRentingV1 : Evento.Event
{
    public MachineRentingV1(string machineId, string order, string name, string provider, string machineType, string location,
        string providerMachineId, long diskBytes, decimal pricePerHour, string currency, DateTime rentingAt, IDictionary<string, string> metadata)
    {
        MachineId = machineId;
        Order = order;
        Name = name;
        Provider = provider;
        MachineType = machineType;
        Location = location;
        ProviderMachineId = providerMachineId;
        DiskBytes = diskBytes;
        PricePerHour = pricePerHour;
        Currency = currency;
        RentingAt = rentingAt;
        Metadata = metadata;
    }

    public string MachineId { get; }
    public string Order { get; }
    public string Name { get; }
    public string Provider { get; }
    public string MachineType { get; }
    public string Location { get; }
    public string ProviderMachineId { get; }
    public long DiskBytes { get; }
    public decimal PricePerHour { get; }
    public string Currency { get; }
    public DateTime RentingAt { get; }
    public IDictionary<string, string> Metadata { get; }
}
