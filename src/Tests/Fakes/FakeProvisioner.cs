using Domain.Services;

namespace Tests.Fakes;

/// <summary>
/// A provider in memory: its offers and machines, adopting a name it already holds as a real adapter must. A test sets what it
/// should answer, and reads what it was asked and what it still holds.
/// </summary>
public sealed class FakeProvisioner : IProvisioner
{
    public const string Type = "1G.8V";
    private const long Gib = 1024L * 1024 * 1024;

    public static Offer OfferAt(string location, bool available = true, string type = Type, decimal price = 0.75m) =>
        new(type, location, "Test GPU", 1, 24 * Gib, 64 * Gib, 50 * Gib, 1024 * Gib, price, "EUR", available);

    public List<Offer> OffersHeld { get; } = [OfferAt("LOC-1")];
    public Dictionary<string, ProviderMachine> Held { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Locations { get; } = new(StringComparer.Ordinal);
    public Func<DateTime> UtcNow { get; set; } = () => DateTime.UnixEpoch;
    public Dictionary<string, MachineState> States { get; } = new(StringComparer.Ordinal);
    public List<(Offer Offer, string Name, string Script, long DiskBytes)> Rents { get; } = [];
    public List<string> Releases { get; } = [];

    /// <summary>What a location answers instead of a machine, by location.</summary>
    public Dictionary<string, string> RefusedAt { get; } = new(StringComparer.Ordinal);
    /// <summary>The next rent makes the machine and then does not answer, as a call that timed out.</summary>
    public bool NextRentTimesOutAfterMaking { get; set; }
    public bool Undecided { get; set; }
    /// <summary>What listing the machines throws.</summary>
    public Exception? MachinesThrow { get; set; }
    /// <summary>What a release cannot take, by machine name.</summary>
    public Dictionary<string, string> CannotGo { get; } = new(StringComparer.Ordinal);
    /// <summary>What a release of the machine throws, by machine name.</summary>
    public Dictionary<string, Exception> ReleaseThrows { get; } = new(StringComparer.Ordinal);

    private int _made;

    private void Decide()
    {
        if (Undecided) throw new ProviderUndecidedException("the provider did not answer in time");
    }

    public IReadOnlyList<Offer> Offers()
    {
        Decide();
        return OffersHeld;
    }

    public RentAnswer Rent(Offer offer, string machineName, string startupScript, long diskBytes)
    {
        Decide();
        Rents.Add((offer, machineName, startupScript, diskBytes));
        if (Held.TryGetValue(machineName, out var adopted)) return RentAnswer.Rented(adopted.Id, Locations[machineName]);
        if (!offer.Available) return RentAnswer.Refused(RentRefusals.NoCapacity);
        if (RefusedAt.TryGetValue(offer.Location, out var refusal)) return RentAnswer.Refused(refusal);
        var machine = new ProviderMachine($"provider-id-{++_made}", machineName, UtcNow());
        Held[machineName] = machine;
        Locations[machineName] = offer.Location;
        if (!NextRentTimesOutAfterMaking) return RentAnswer.Rented(machine.Id, offer.Location);
        NextRentTimesOutAfterMaking = false;
        throw new ProviderUndecidedException("the create timed out");
    }

    public MachineState Read(ProviderMachine machine)
    {
        Decide();
        return States.GetValueOrDefault(machine.Name, MachineState.Up);
    }

    public IReadOnlyList<string> Release(ProviderMachine machine)
    {
        Decide();
        Releases.Add(machine.Name);
        if (ReleaseThrows.TryGetValue(machine.Name, out var thrown)) throw thrown;
        if (CannotGo.TryGetValue(machine.Name, out var left)) return [left];
        Held.Remove(machine.Name);
        return [];
    }

    public IReadOnlyList<ProviderMachine> Machines()
    {
        Decide();
        if (MachinesThrow is not null) throw MachinesThrow;
        return Held.Values.ToList();
    }
}
