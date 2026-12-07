using Adapter;
using Domain.Events;
using Tests.Fakes;

namespace Tests;

/// <summary>
/// Who sent a command (Windlet.Ui#48) is the edge's, on every command and in no schema: the Worker lifts it off the payload before it
/// validates, and every event the command appends records it in its metadata as sender-id and sender-kind.
/// </summary>
public class SenderTests
{
    private static readonly Dictionary<string, dynamic?> Pm = new() { ["SenderId"] = "market-pm", ["SenderKind"] = "system" };
    private FleetHarness _fleet = null!;

    [SetUp]
    public void Setup() => _fleet = new FleetHarness();

    private (string?, string?)[] Senders() =>
        _fleet.Store.EventStore.Values.SelectMany(e => e)
            .Select(e => (e.Metadata.TryGetValue(Sender.IdKey, out var id) ? id : null, e.Metadata.TryGetValue(Sender.KindKey, out var kind) ? kind : null))
            .ToArray();

    [Test]
    public void Every_event_a_command_appends_names_who_sent_it()
    {
        _fleet.Send("rent-machine", Pm);
        _fleet.Send("release-machine", Pm);

        Assert.That(_fleet.Stream().Select(e => e.GetType().Name), Is.EqualTo(new[] { nameof(MachineRentingV1), nameof(MachineReleasedV1) }));
        Assert.That(Senders(), Is.All.EqualTo(("market-pm", "system")));
    }

    [Test]
    public void A_release_reconcile_decides_names_who_sent_the_reconcile()
    {
        _fleet.Send("rent-machine");
        _fleet.Provider.States[FleetHarness.Name] = Domain.Services.MachineState.Failed;

        _fleet.Send("reconcile-machines", Pm);

        var released = _fleet.Stream().OfType<MachineReleasedV1>().Single();
        Assert.That((released.Metadata[Sender.IdKey], released.Metadata[Sender.KindKey]), Is.EqualTo(("market-pm", "system")));
    }

    [Test]
    public void A_command_with_no_sender_still_appends_with_none_named()
    {
        _fleet.Send("rent-machine");

        Assert.That(Senders(), Is.All.EqualTo(((string?)null, (string?)null)));
    }

    [Test]
    public void A_key_on_a_sender_that_is_no_agent_is_refused_by_its_field_and_appends_nothing()
    {
        var refused = Assert.Throws<ArgumentException>(() => _fleet.Send("rent-machine", new Dictionary<string, dynamic?> { ["SenderId"] = "market-pm", ["SenderKind"] = "system", ["SenderKey"] = "k-2", ["SenderKeyLabel"] = "ci runner" }))!;

        Assert.That(refused.Message, Does.Contain("SenderKey"));
        Assert.That(_fleet.Store.EventStore, Is.Empty);
    }

    [Test]
    public void An_agents_key_is_recorded_beside_its_sender()
    {
        _fleet.Send("rent-machine", new Dictionary<string, dynamic?> { ["SenderId"] = "acct-ada", ["SenderKind"] = "agent", ["SenderKey"] = "k-2", ["SenderKeyLabel"] = "ci runner" });

        Assert.That(_fleet.Stream().Select(e => (e.Metadata[Sender.KeyKey], e.Metadata[Sender.KeyLabelKey])), Is.All.EqualTo(("k-2", "ci runner")), "Windlet.Ui#184");
    }

    [TestCase("market-pm", "root", "SenderKind")]
    [TestCase("market-pm", "System", "SenderKind")]
    [TestCase(" ", "system", "SenderId")]
    public void A_sender_the_edge_never_writes_is_refused_by_its_field_and_appends_nothing(string id, string kind, string field)
    {
        var refused = Assert.Throws<ArgumentException>(() => _fleet.Send("rent-machine", new Dictionary<string, dynamic?> { ["SenderId"] = id, ["SenderKind"] = kind }))!;

        Assert.That(refused.Message, Does.Contain(field));
        Assert.That(_fleet.Store.EventStore, Is.Empty);
        Assert.That(_fleet.Provider.Rents, Is.Empty);
    }
}
