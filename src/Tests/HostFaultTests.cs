using System.Reflection;
using System.Text.Json;
using Adapter;
using NUnit.Framework;

namespace Tests;

// The consumer dead-letters a message only when the MESSAGE is at fault; a host that cannot run its own code (an SDK
// update swapping a runtime file under it) stops and leaves the message queued.
[TestFixture]
public class HostFaultTests
{
    private static readonly FileNotFoundException MissingRuntimeFile =
        new("Could not load file or assembly.", "System.Text.Encodings.Web, Version=10.0.0.0");

    [Test]
    public void A_Runtime_File_Swapped_Under_The_Host_Is_A_Host_Fault() =>
        Assert.That(HostFault.Is(MissingRuntimeFile), Is.True);

    [Test]
    public void A_Host_Fault_Wrapped_By_A_Reflection_Invoked_Mapper_Is_Still_One() =>
        Assert.That(HostFault.Is(new TargetInvocationException(MissingRuntimeFile)), Is.True);

    [Test]
    public void A_Host_Fault_Inside_An_AggregateException_Is_Still_One() =>
        Assert.That(HostFault.Is(new AggregateException(new InvalidOperationException("other"), new TypeLoadException("gone"))), Is.True);

    [Test]
    public void Types_That_Will_Not_Load_Or_Initialise_Are_Host_Faults()
    {
        Assert.Multiple(() =>
        {
            Assert.That(HostFault.Is(new FileLoadException("locked")), Is.True);
            Assert.That(HostFault.Is(new MissingMethodException("Worker", "Process")), Is.True);
            Assert.That(HostFault.Is(new TypeInitializationException("Mapper", null)), Is.True);
            Assert.That(HostFault.Is(new BadImageFormatException("bad image")), Is.True);
        });
    }

    [Test]
    public void A_Store_That_Does_Not_Answer_Is_A_Host_Fault_And_The_Command_Stays_Queued() =>
        Assert.That(HostFault.Is(new InvalidOperationException("save failed", new StoreUnavailableException("KurrentDB did not answer", new TimeoutException()))), Is.True);

    [Test]
    public void A_Message_At_Fault_Is_Not_A_Host_Fault()
    {
        Assert.Multiple(() =>
        {
            Assert.That(HostFault.Is(new JsonException("not a CloudEvent")), Is.False, "a message that does not parse");
            Assert.That(HostFault.Is(new ArgumentException("I can't recognize the DataSchema")), Is.False, "a mapper refusing it");
            Assert.That(HostFault.Is(new Exception("I can't find a mapper for schema")), Is.False, "an unknown command");
            Assert.That(HostFault.Is(new InvalidOperationException("command failed")), Is.False);
            Assert.That(HostFault.Is(null), Is.False);
        });
    }
}
