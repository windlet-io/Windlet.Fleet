namespace Domain.Services;

/// <summary>
/// The one way to a GPU provider, in Windlet's words: no provider's API, status word or credential crosses it, and a second
/// provider is one more adapter (Windlet.Ui#30). It is passed to a command handler as a parameter and never stored on the aggregate.
/// A provider that did not decide throws <see cref="ProviderUndecidedException"/> from any of these, and an adapter turns every
/// fault of the call into it, an answer it cannot read included: anything else is a bug, and dead-letters the command.
/// </summary>
public interface IProvisioner
{
    /// <summary>What can be rented: each a type at a location, in the order they are tried.</summary>
    IReadOnlyList<Offer> Offers();

    /// <summary>
    /// Rents the offer under the name, a machine of that name first looked for and adopted, so a redelivered command or one
    /// whose call timed out after the provider made the machine never rents a second. The script is the machine's only copy of
    /// its enrolment: it goes to the provider and nowhere else.
    /// </summary>
    RentAnswer Rent(Offer offer, string machineName, string startupScript, long diskBytes);

    MachineState Read(ProviderMachine machine);

    /// <summary>The machine, its disks and anything the rent made, each step on its own and retried. Answers what could not go: nothing when it is all gone, or was already.</summary>
    IReadOnlyList<string> Release(ProviderMachine machine);

    /// <summary>Everything of ours the provider holds, whatever the store says. What a rent left with no machine (a disk, a script) is listed under the machine's name with no id, and <see cref="Release"/> takes it.</summary>
    IReadOnlyList<ProviderMachine> Machines();
}

/// <summary>A provider's machine type at a location. <paramref name="Available"/>: one can be had now.</summary>
public sealed record Offer(
    string Type, string Location, string GpuModel, int GpuCount, long GpuMemoryBytes, long HostMemoryBytes,
    long MinDiskBytes, long MaxDiskBytes, decimal PricePerHour, string Currency, bool Available);

/// <summary>
/// A machine at a provider: the provider's id for it, the name Windlet gave it, and when the provider made it. A machine with no
/// such time reads as old, so a reconcile may release it: at worst its rent rents again, where left alone it would cost for ever.
/// </summary>
public sealed record ProviderMachine(string Id, string Name, DateTime CreatedAt);

public enum MachineState { Renting, Booting, Up, Failed, Gone }

/// <summary>
/// Accepted, with the provider's id for the machine and where it really is (an adopted one may be at another location than the
/// offer asked), or refused for good, with one of <see cref="RentRefusals"/>.
/// </summary>
public sealed record RentAnswer(string? ProviderMachineId, string? Location, string? Refusal)
{
    public static RentAnswer Rented(string providerMachineId, string location) => new(providerMachineId, location, null);
    public static RentAnswer Refused(string refusal) => new(null, null, refusal);
}

/// <summary>Why a rent was refused for good, in Windlet's words: what an order may be told. A provider's own words stay in its adapter's log.</summary>
public static class RentRefusals
{
    public const string NoProvider = "no-provider";
    public const string NoOffer = "no-offer";
    public const string NoDisk = "no-disk";
    public const string NoCapacity = "no-capacity";
    public const string Refused = "refused";

    public static string Named(string? refusal) => refusal is NoProvider or NoOffer or NoDisk or NoCapacity ? refusal : Refused;
}

/// <summary>The provider did not decide (a timeout, a 5xx, a token refused). Nothing is recorded, so the command can come again.</summary>
public sealed class ProviderUndecidedException(string message, Exception? inner = null) : Exception(message, inner);
