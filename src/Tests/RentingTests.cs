using System.Text.Json;
using Domain.Events;
using Domain.Services;
using Tests.Fakes;

namespace Tests;

/// <summary>A machine's rent and release, driven through the Worker with the samples, read back as the events it raised and what the provider holds.</summary>
public class RentingTests
{
    private FleetHarness _fleet = null!;

    [SetUp]
    public void Setup() => _fleet = new FleetHarness();

    private static string Named(Evento.Event e) => e.GetType().Name;

    [Test]
    public void A_rent_records_the_machine_with_its_name_type_location_and_price()
    {
        _fleet.Send("rent-machine");

        var renting = (MachineRentingV1)_fleet.Stream().Single();
        Assert.Multiple(() =>
        {
            Assert.That(renting.MachineId, Is.EqualTo(FleetHarness.MachineId));
            Assert.That(renting.Order, Is.EqualTo("5b0c6a7e-1d2f-4e3a-9b8c-7d6e5f4a3b2c"));
            Assert.That(renting.Name, Is.EqualTo(FleetHarness.Name));
            Assert.That(renting.Provider, Is.EqualTo("fake"));
            Assert.That(renting.MachineType, Is.EqualTo(FakeProvisioner.Type));
            Assert.That(renting.Location, Is.EqualTo("LOC-1"));
            Assert.That(renting.ProviderMachineId, Is.EqualTo("provider-id-1"));
            Assert.That(renting.DiskBytes, Is.EqualTo(107374182400));
            Assert.That(renting.PricePerHour, Is.EqualTo(0.75m));
            Assert.That(renting.Currency, Is.EqualTo("EUR"));
            Assert.That(renting.RentingAt, Is.EqualTo(FleetHarness.Start));
        });
        var asked = _fleet.Provider.Rents.Single();
        Assert.That((asked.Name, asked.Script, asked.DiskBytes), Is.EqualTo((FleetHarness.Name, FleetHarness.Script, 107374182400L)));
    }

    [Test]
    public void The_startup_script_reaches_the_provider_and_no_event_holds_it()
    {
        _fleet.Send("rent-machine");
        _fleet.Send("release-machine");

        var recorded = string.Join("\n", _fleet.Stream().Select(e => JsonSerializer.Serialize(e, e.GetType())));
        Assert.That(recorded, Does.Not.Contain("the-one-time-enrolment"));
        Assert.That(_fleet.Stream(), Has.Count.EqualTo(2));
    }

    [Test]
    public void A_redelivered_rent_calls_no_provider_and_adds_nothing()
    {
        _fleet.Send("rent-machine");
        _fleet.Send("rent-machine");

        Assert.That(_fleet.Provider.Rents, Has.Count.EqualTo(1));
        Assert.That(_fleet.Stream(), Has.Count.EqualTo(1));
    }

    [Test]
    public void A_create_that_timed_out_records_nothing_and_its_redelivery_adopts_the_machine_it_made()
    {
        _fleet.Provider.NextRentTimesOutAfterMaking = true;
        _fleet.Send("rent-machine");
        Assert.That(_fleet.Stream(), Is.Empty);
        Assert.That(_fleet.Provider.Held, Has.Count.EqualTo(1));

        _fleet.Send("rent-machine");

        Assert.That(_fleet.Provider.Held, Has.Count.EqualTo(1), "never a second machine");
        Assert.That(((MachineRentingV1)_fleet.Stream().Single()).ProviderMachineId, Is.EqualTo("provider-id-1"));
    }

    [Test]
    public void A_location_that_cannot_raise_the_machine_is_followed_by_the_next()
    {
        _fleet.Provider.OffersHeld.Add(FakeProvisioner.OfferAt("LOC-2"));
        _fleet.Provider.RefusedAt["LOC-1"] = RentRefusals.NoCapacity;

        _fleet.Send("rent-machine");

        Assert.That(((MachineRentingV1)_fleet.Stream().Single()).Location, Is.EqualTo("LOC-2"));
    }

    [Test]
    public void A_rent_refused_everywhere_is_a_fact_the_order_is_told_of_and_its_id_is_spent()
    {
        _fleet.Provider.RefusedAt["LOC-1"] = RentRefusals.NoCapacity;

        _fleet.Send("rent-machine");
        _fleet.Provider.RefusedAt.Clear();
        _fleet.Send("rent-machine");

        var refused = (MachineRentRefusedV1)_fleet.Stream().Single();
        Assert.That((refused.Reason, refused.Order, refused.Provider, refused.MachineType),
            Is.EqualTo((RentRefusals.NoCapacity, "5b0c6a7e-1d2f-4e3a-9b8c-7d6e5f4a3b2c", "fake", FakeProvisioner.Type)));
        Assert.That(_fleet.Provider.Held, Is.Empty, "another try is another id");
    }

    [TestCase(RentRefusals.Refused, RentRefusals.NoCapacity)]
    [TestCase(RentRefusals.NoCapacity, RentRefusals.Refused)]
    public void A_refusal_that_says_more_than_capacity_stands_whichever_location_said_it(string first, string second)
    {
        _fleet.Provider.OffersHeld.Add(FakeProvisioner.OfferAt("LOC-2"));
        _fleet.Provider.RefusedAt["LOC-1"] = first;
        _fleet.Provider.RefusedAt["LOC-2"] = second;

        _fleet.Send("rent-machine");

        Assert.That(((MachineRentRefusedV1)_fleet.Stream().Single()).Reason, Is.EqualTo(RentRefusals.Refused));
    }

    [Test]
    public void A_providers_own_words_never_reach_the_refusal()
    {
        _fleet.Provider.RefusedAt["LOC-1"] = "sold out at FIN-01, ticket 4411";

        _fleet.Send("rent-machine");

        Assert.That(((MachineRentRefusedV1)_fleet.Stream().Single()).Reason, Is.EqualTo(RentRefusals.Refused));
    }

    private static readonly object[] NothingToTry =
    [
        new object?[] { new Dictionary<string, dynamic?> { ["Provider"] = "nobody" }, RentRefusals.NoProvider },
        new object?[] { new Dictionary<string, dynamic?> { ["MachineType"] = "9Z.1V" }, RentRefusals.NoOffer },
        new object?[] { new Dictionary<string, dynamic?> { ["DiskBytes"] = 2L * 1024 * 1024 * 1024 }, RentRefusals.NoDisk },
    ];

    [TestCaseSource(nameof(NothingToTry))]
    public void A_rent_with_nothing_to_try_is_refused_in_words_and_rents_nothing(Dictionary<string, dynamic?> edits, string reason)
    {
        _fleet.Send("rent-machine", edits);

        Assert.That(((MachineRentRefusedV1)_fleet.Stream().Single()).Reason, Is.EqualTo(reason));
        Assert.That(_fleet.Provider.Rents, Is.Empty);
    }

    [Test]
    public void A_type_with_none_to_be_had_now_is_refused_for_capacity_and_rents_nothing()
    {
        _fleet.Provider.OffersHeld[0] = FakeProvisioner.OfferAt("LOC-1", available: false);

        _fleet.Send("rent-machine");

        Assert.That(((MachineRentRefusedV1)_fleet.Stream().Single()).Reason, Is.EqualTo(RentRefusals.NoCapacity));
        Assert.That(_fleet.Provider.Held, Is.Empty);
    }

    [Test]
    public void A_retry_adopts_the_machine_it_made_though_that_took_the_last_one_to_be_had()
    {
        _fleet.Provider.NextRentTimesOutAfterMaking = true;
        _fleet.Send("rent-machine");
        _fleet.Provider.OffersHeld[0] = FakeProvisioner.OfferAt("LOC-1", available: false);

        _fleet.Send("rent-machine");

        Assert.That(((MachineRentingV1)_fleet.Stream().Single()).ProviderMachineId, Is.EqualTo("provider-id-1"), "never told no capacity while the machine exists");
    }

    [Test]
    public void A_retry_records_where_the_adopted_machine_is_at_that_locations_price_whichever_offer_it_asked()
    {
        _fleet.Provider.OffersHeld[0] = FakeProvisioner.OfferAt("LOC-1", price: 0.75m);
        _fleet.Provider.NextRentTimesOutAfterMaking = true;
        _fleet.Send("rent-machine");
        _fleet.Provider.OffersHeld[0] = FakeProvisioner.OfferAt("LOC-1", available: false, price: 0.75m);
        _fleet.Provider.OffersHeld.Add(FakeProvisioner.OfferAt("LOC-2", price: 0.90m));

        _fleet.Send("rent-machine");

        var renting = (MachineRentingV1)_fleet.Stream().Single();
        Assert.That(_fleet.Provider.Rents.Last().Offer.Location, Is.EqualTo("LOC-2"), "those to be had now are asked first");
        Assert.That((renting.Location, renting.PricePerHour), Is.EqualTo(("LOC-1", 0.75m)));
    }

    [Test]
    public void A_provider_that_does_not_decide_a_rent_records_nothing_so_the_command_can_come_again()
    {
        _fleet.Provider.Undecided = true;
        _fleet.Send("rent-machine");
        Assert.That(_fleet.Stream(), Is.Empty);

        _fleet.Provider.Undecided = false;
        _fleet.Send("rent-machine");
        Assert.That(_fleet.Stream().Select(Named), Is.EqualTo(new[] { nameof(MachineRentingV1) }));
    }

    [Test]
    public void A_release_takes_the_machine_and_records_why()
    {
        _fleet.Send("rent-machine");
        _fleet.Now = FleetHarness.Start.AddHours(1);

        _fleet.Send("release-machine", new Dictionary<string, dynamic?> { ["Reason"] = "never-up" });

        var released = (MachineReleasedV1)_fleet.Stream().Last();
        Assert.That((released.MachineId, released.Reason, released.ReleasedAt), Is.EqualTo((FleetHarness.MachineId, "never-up", FleetHarness.Start.AddHours(1))));
        Assert.That(_fleet.Provider.Held, Is.Empty);
    }

    [Test]
    public void A_redelivered_release_calls_no_provider_and_a_released_id_is_never_rented_again()
    {
        _fleet.Send("rent-machine");
        _fleet.Send("release-machine");
        _fleet.Send("release-machine");
        _fleet.Send("rent-machine");

        Assert.That(_fleet.Provider.Releases, Has.Count.EqualTo(1));
        Assert.That(_fleet.Provider.Rents, Has.Count.EqualTo(1));
        Assert.That(_fleet.Stream().Select(Named), Is.EqualTo(new[] { nameof(MachineRentingV1), nameof(MachineReleasedV1) }));
    }

    [Test]
    public void What_could_not_go_records_no_release_and_the_next_command_takes_it()
    {
        _fleet.Send("rent-machine");
        _fleet.Provider.CannotGo[FleetHarness.Name] = "the disk of the machine";

        _fleet.Send("release-machine");
        Assert.That(_fleet.Stream().Select(Named), Is.EqualTo(new[] { nameof(MachineRentingV1) }));

        _fleet.Provider.CannotGo.Clear();
        _fleet.Send("release-machine");
        Assert.That(_fleet.Stream().Select(Named), Is.EqualTo(new[] { nameof(MachineRentingV1), nameof(MachineReleasedV1) }));
    }

    [Test]
    public void A_provider_that_does_not_decide_a_release_records_nothing()
    {
        _fleet.Send("rent-machine");
        _fleet.Provider.Undecided = true;

        _fleet.Send("release-machine");

        Assert.That(_fleet.Stream().Select(Named), Is.EqualTo(new[] { nameof(MachineRentingV1) }));
    }

    [Test]
    public void A_release_of_a_machine_the_store_does_not_hold_or_that_was_refused_calls_no_provider()
    {
        _fleet.Send("release-machine");
        _fleet.Provider.RefusedAt["LOC-1"] = RentRefusals.NoCapacity;
        _fleet.Send("rent-machine");
        _fleet.Send("release-machine");

        Assert.That(_fleet.Provider.Releases, Is.Empty);
        Assert.That(_fleet.Stream().Select(Named), Is.EqualTo(new[] { nameof(MachineRentRefusedV1) }));
    }

    [Test]
    public void A_name_reads_back_as_its_id_only_under_the_prefix()
    {
        var id = FleetHarness.MachineId;
        Assert.Multiple(() =>
        {
            Assert.That(MachineNames.IdOf("p-", MachineNames.Of("p-", id)), Is.EqualTo(id));
            Assert.That(MachineNames.IdOf("q-", MachineNames.Of("p-", id)), Is.Null);
            Assert.That(MachineNames.IdOf("p-", "p-a-machine-by-hand"), Is.Null);
            Assert.That(MachineNames.IdOf("p-", "p-" + id.ToUpperInvariant()), Is.Null);
        });
    }
}
