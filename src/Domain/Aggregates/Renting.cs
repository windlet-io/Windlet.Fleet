using Domain.Commands;
using Domain.Events;
using Domain.Services;
using Evento;

namespace Domain.Aggregates;

/// <summary>
/// A machine rented from a provider, once: refused, or rented and released, its id is spent, and another try is another machine.
/// Stream key = its Windlet id. The provider is called inside each handler, through the seam passed to it, and a provider that
/// did not decide throws through here with nothing raised. Every guard is a silent no-op.
/// </summary>
public class Renting : AggregateBase
{
    /// <summary>Why a machine went without a release-machine's reason: reconcile found the provider could not raise it, or that it was gone.</summary>
    public const string FailedAtProvider = "failed-at-provider";

    private string _id = string.Empty;
    public override string AggregateId => _id;

    private string? _name;
    private string? _provider;
    private DateTime _rentingAt;
    private string? _providerMachineId;
    private bool _released;
    private bool Decided => _id.Length > 0;
    private bool Held => _providerMachineId is not null && !_released;

    public Renting()
    {
        RegisterTransition<MachineRentingV1>(Apply);
        RegisterTransition<MachineRentRefusedV1>(Apply);
        RegisterTransition<MachineReleasedV1>(Apply);
    }

    public static Renting Create() => new();

    /// <summary>
    /// Each offer of the type is tried in turn, those to be had now first, so a location that cannot raise the machine is followed by
    /// the next. One not to be had now is still asked: the machine an earlier try made and did not hear of may be why, and it is
    /// adopted. What is recorded is where the machine is, at that location's price. Null: no such provider here.
    /// </summary>
    public void Rent(RentMachine cmd, string name, IProvisioner? provisioner, DateTime utcNow)
    {
        Ensure.NotNull(cmd, nameof(cmd));
        Ensure.NotNull(cmd.Metadata, nameof(cmd.Metadata));
        if (Decided) return;
        var at = CommandTime.AppliesOf(cmd.Metadata) ?? utcNow;
        if (provisioner is null)
        {
            Refuse(cmd, RentRefusals.NoProvider, at);
            return;
        }
        var ofType = provisioner.Offers().Where(o => o.Type == cmd.MachineType).ToList();
        if (ofType.Count == 0)
        {
            Refuse(cmd, RentRefusals.NoOffer, at);
            return;
        }
        var fitting = ofType.Where(o => cmd.DiskBytes >= o.MinDiskBytes && cmd.DiskBytes <= o.MaxDiskBytes).OrderByDescending(o => o.Available).ToList();
        if (fitting.Count == 0)
        {
            Refuse(cmd, RentRefusals.NoDisk, at);
            return;
        }
        var refusal = RentRefusals.NoCapacity;
        foreach (var offer in fitting)
        {
            var answer = provisioner.Rent(offer, name, cmd.StartupScript, cmd.DiskBytes);
            if (answer.ProviderMachineId is { } providerMachineId)
            {
                var location = answer.Location ?? offer.Location;
                var priced = ofType.FirstOrDefault(o => o.Location == location) ?? offer;
                RaiseEvent(new MachineRentingV1(cmd.CorrelationId, cmd.Order, name, cmd.Provider, offer.Type, location, providerMachineId, cmd.DiskBytes, priced.PricePerHour, priced.Currency, at, cmd.Metadata));
                return;
            }
            // Capacity is what any location may run short of: a refusal of another kind says more, and stands.
            if (refusal == RentRefusals.NoCapacity) refusal = RentRefusals.Named(answer.Refusal);
        }
        Refuse(cmd, refusal, at);
    }

    /// <summary>Released only once all of it is gone. Answers what could not go, for a person; nothing is recorded then, so the command can come again.</summary>
    public IReadOnlyList<string> Release(ReleaseMachine cmd, IReadOnlyDictionary<string, IProvisioner> provisioners, DateTime utcNow)
    {
        Ensure.NotNull(cmd, nameof(cmd));
        Ensure.NotNull(cmd.Metadata, nameof(cmd.Metadata));
        if (!Held) return [];
        if (!provisioners.TryGetValue(_provider!, out var provisioner)) return [$"machine {_name}: this host has no provider {_provider}"];
        return ReleaseHeld(new ProviderMachine(_providerMachineId!, _name!, _rentingAt), provisioner, cmd.Reason, cmd.Metadata, utcNow);
    }

    /// <summary>
    /// What a provider lists under this machine's name. Held and running, it stays. Held and failed or gone, it is released, a fact on this
    /// machine's stream though the command is the reconcile's, whether the machine or only what it left is listed: with no id, the held
    /// machine is read to say which. Anything else the store says should not be there (refused, released, another id under the name), so
    /// it goes and adds no fact to this stream.
    /// </summary>
    public IReadOnlyList<string> Reconcile(ReconcileMachines cmd, ProviderMachine listed, IProvisioner provisioner, DateTime utcNow)
    {
        Ensure.NotNull(cmd, nameof(cmd));
        Ensure.NotNull(cmd.Metadata, nameof(cmd.Metadata));
        if (!Held) return provisioner.Release(listed);
        if (listed.Id.Length > 0 && listed.Id != _providerMachineId) return provisioner.Release(listed);
        var held = new ProviderMachine(_providerMachineId!, _name!, _rentingAt);
        return provisioner.Read(held) is MachineState.Failed or MachineState.Gone
            ? ReleaseHeld(held, provisioner, FailedAtProvider, cmd.Metadata, utcNow)
            : [];
    }

    private IReadOnlyList<string> ReleaseHeld(ProviderMachine machine, IProvisioner provisioner, string reason, IDictionary<string, string> metadata, DateTime utcNow)
    {
        var left = provisioner.Release(machine);
        if (left.Count == 0)
            RaiseEvent(new MachineReleasedV1(_id, reason, CommandTime.AppliesOf(metadata) ?? utcNow, new Dictionary<string, string>(metadata) { ["$correlationId"] = _id }));
        return left;
    }

    private void Refuse(RentMachine cmd, string reason, DateTime at) =>
        RaiseEvent(new MachineRentRefusedV1(cmd.CorrelationId, cmd.Order, cmd.Provider, cmd.MachineType, reason, at, cmd.Metadata));

    private void Apply(MachineRentingV1 e)
    {
        _id = e.MachineId;
        _name = e.Name;
        _provider = e.Provider;
        _rentingAt = e.RentingAt;
        _providerMachineId = e.ProviderMachineId;
    }

    private void Apply(MachineRentRefusedV1 e) => _id = e.MachineId;

    private void Apply(MachineReleasedV1 e) => _released = true;
}
