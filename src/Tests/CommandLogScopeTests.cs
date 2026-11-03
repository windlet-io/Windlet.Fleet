using System.Text.Json;
using Adapter;
using CloudEventData;
using Microsoft.Extensions.Logging;
using NUnit.Framework;

namespace Tests;

[TestFixture]
public class CommandLogScopeTests
{
    private sealed class ScopeSpy : ILogger
    {
        public object? State { get; private set; }
        public bool Disposed { get; private set; }
        public IDisposable BeginScope<TState>(TState state) where TState : notnull
        {
            State = state;
            return new Closing(this);
        }
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) { }
        private sealed class Closing(ScopeSpy spy) : IDisposable { public void Dispose() => spy.Disposed = true; }
    }

    private static CloudEventRequest Request(object? data) => new() { Type = "SomeCommand", Data = data! };

    [Test]
    public void A_commands_lines_carry_its_correlation_id_and_type_until_it_is_handled()
    {
        var logger = new ScopeSpy();
        using (var scope = new CommandLogScope(logger))
        {
            scope.Open(Request(JsonDocument.Parse("""{"CorrelationId":"a1b2c3d4-order"}""").RootElement));
            var state = ((IEnumerable<KeyValuePair<string, object?>>)logger.State!).ToDictionary(p => p.Key, p => p.Value);
            Assert.That(state["windlet.correlationId"], Is.EqualTo("a1b2c3d4-order"));
            Assert.That(state["windlet.commandType"], Is.EqualTo("SomeCommand"));
            Assert.That(logger.Disposed, Is.False);
        }
        Assert.That(logger.Disposed, Is.True);
    }

    [TestCase("""{"correlationId":"e5f6-order"}""", "e5f6-order")]
    [TestCase("""{"Other":"x"}""", "unknown")]
    [TestCase("""{"CorrelationId":7}""", "unknown")]
    [TestCase("""[1,2]""", "unknown")]
    [TestCase("""{"CorrelationId":"\ud800"}""", "unknown")]
    [TestCase("""{"CorrelationId":"X\n2026-11-01 info: a forged line"}""", "unknown")]
    [TestCase("not json", "unknown")]
    [TestCase("", "unknown")]
    public void A_payload_it_cannot_read_never_fails_the_command(string data, string expected)
    {
        Assert.That(CommandLogScope.CorrelationIdOf(Request(data)), Is.EqualTo(expected));
    }

    [Test]
    public void A_type_that_is_no_name_is_not_written()
    {
        var logger = new ScopeSpy();
        using var scope = new CommandLogScope(logger);
        scope.Open(new CloudEventRequest { Type = "Some\nforged line", Data = "{}" });
        var state = ((IEnumerable<KeyValuePair<string, object?>>)logger.State!).ToDictionary(p => p.Key, p => p.Value);
        Assert.That(state["windlet.commandType"], Is.EqualTo("unknown"));
    }

    [Test]
    public void No_message_opens_no_scope()
    {
        var logger = new ScopeSpy();
        using var scope = new CommandLogScope(logger);
        scope.Open(null);
        Assert.That(logger.State, Is.Null);
    }
}
