using Adapter;
using Domain.Aggregates;
using Domain.Events;
using Domain.Services;
using Evento;
using Tests.Fakes;

namespace Tests;

/// <summary>What the providers hold set against what the store holds: only what is ours and should not be there goes.</summary>
public class ReconcileTests
{
    private static readonly string OrphanName = MachineNames.Of(FleetHarness.Prefix, FleetHarness.OtherMachineId);
    private FleetHarness _fleet = null!;

    [SetUp]
    public void Setup() => _fleet = new FleetHarness();

    private void Holds(string name, string id = "at-the-provider") => _fleet.Provider.Held[name] = new ProviderMachine(id, name);

    [Test]
    public void A_machine_of_ours_the_store_does_not_hold_is_released()
    {
        Holds(OrphanName);

        _fleet.Send("reconcile-machines");

        Assert.That(_fleet.Provider.Held, Is.Empty);
        Assert.That(_fleet.Store.EventStore, Is.Empty, "no stream to record it on: the log names it");
    }

    [TestCase("verda-a6000-1")]
    [TestCase("windlet-land-live")]
    [TestCase("windlet-prod-m-7c1d2e3f-4a5b-4c6d-8e7f-9a0b1c2d3e4f")]
    [TestCase("windlet-test-m-not-an-id")]
    public void A_machine_not_under_this_environments_names_is_left_alone(string name)
    {
        Holds(name);

        _fleet.Send("reconcile-machines");

        Assert.That(_fleet.Provider.Held.Keys, Is.EqualTo(new[] { name }));
        Assert.That(_fleet.Provider.Releases, Is.Empty);
    }

    [TestCase(MachineState.Renting)]
    [TestCase(MachineState.Booting)]
    [TestCase(MachineState.Up)]
    public void A_machine_the_store_holds_as_rented_stays_while_the_provider_has_it_running(MachineState state)
    {
        _fleet.Send("rent-machine");
        _fleet.Provider.States[FleetHarness.Name] = state;

        _fleet.Send("reconcile-machines");

        Assert.That(_fleet.Provider.Held, Has.Count.EqualTo(1));
        Assert.That(_fleet.Stream(), Has.Count.EqualTo(1));
    }

    [TestCase(MachineState.Failed)]
    [TestCase(MachineState.Gone)]
    public void A_machine_the_provider_could_not_raise_is_released_on_its_stream(MachineState state)
    {
        _fleet.Send("rent-machine");
        _fleet.Provider.States[FleetHarness.Name] = state;

        _fleet.Send("reconcile-machines");

        Assert.That(((MachineReleasedV1)_fleet.Stream().Last()).Reason, Is.EqualTo(Renting.FailedAtProvider));
        Assert.That(_fleet.Provider.Held, Is.Empty);
    }

    [Test]
    public void A_machine_the_store_holds_as_released_or_refused_goes_and_adds_no_fact()
    {
        _fleet.Send("rent-machine");
        _fleet.Send("release-machine");
        Holds(FleetHarness.Name, "provider-id-1");

        _fleet.Provider.RefusedAt["LOC-1"] = RentRefusals.NoCapacity;
        _fleet.Send("rent-machine", new Dictionary<string, dynamic?> { ["CorrelationId"] = FleetHarness.OtherMachineId });
        Holds(OrphanName);

        _fleet.Send("reconcile-machines");

        Assert.That(_fleet.Provider.Held, Is.Empty);
        Assert.That(_fleet.Stream(), Has.Count.EqualTo(2));
        Assert.That(_fleet.Stream(FleetHarness.OtherMachineId), Has.Count.EqualTo(1));
    }

    [Test]
    public void Another_id_under_a_held_machines_name_goes_and_the_machine_stays_rented()
    {
        _fleet.Send("rent-machine");
        Holds(FleetHarness.Name, "made-again-by-someone");

        _fleet.Send("reconcile-machines");

        Assert.That(_fleet.Provider.Releases, Is.EqualTo(new[] { FleetHarness.Name }));
        Assert.That(_fleet.Stream().Select(e => e.GetType().Name), Is.EqualTo(new[] { nameof(MachineRentingV1) }));
    }

    [Test]
    public void What_could_not_go_stays_for_the_next_reconcile()
    {
        Holds(OrphanName);
        _fleet.Provider.CannotGo[OrphanName] = "its disk";

        _fleet.Send("reconcile-machines");
        Assert.That(_fleet.Provider.Held, Has.Count.EqualTo(1));

        _fleet.Provider.CannotGo.Clear();
        _fleet.Send("reconcile-machines");
        Assert.That(_fleet.Provider.Held, Is.Empty);
    }

    [Test]
    public void A_provider_that_does_not_decide_costs_only_its_own_machines_this_time()
    {
        _fleet.Provider.Undecided = true;
        Holds(OrphanName);
        _fleet.OtherProvider.Held[OrphanName] = new ProviderMachine("elsewhere", OrphanName);

        _fleet.Send("reconcile-machines");

        Assert.That(_fleet.Provider.Held, Has.Count.EqualTo(1));
        Assert.That(_fleet.OtherProvider.Held, Is.Empty);
    }

    [Test]
    public void A_store_that_does_not_answer_stops_the_host_and_nothing_is_released()
    {
        var fleet = new FleetHarness(new StoreDown());
        fleet.Provider.Held[OrphanName] = new ProviderMachine("at-the-provider", OrphanName);

        var fault = Assert.Catch(() => fleet.Send("reconcile-machines"))!;

        Assert.That(HostFault.Is(fault), Is.True);
        Assert.That(fleet.Provider.Releases, Is.Empty, "a machine is never taken for one the store does not hold because the store could not say");
    }

    private sealed class StoreDown : IDomainRepository
    {
        private static StoreUnavailableException Down => new("the store does not answer", new TimeoutException());
        public IEnumerable<Event> Save<TAggregate>(TAggregate aggregate) where TAggregate : IAggregate => throw Down;
        public Task<IEnumerable<Event>> SaveAsync<TAggregate>(TAggregate aggregate) where TAggregate : IAggregate => throw Down;
        public TResult GetById<TResult>(string correlationId) where TResult : IAggregate, new() => throw Down;
        public TResult GetById<TResult>(string correlationId, int eventsToLoad) where TResult : IAggregate, new() => throw Down;
        public void DeleteAggregate<TAggregate>(string correlationId, bool hard) => throw Down;
    }
}
