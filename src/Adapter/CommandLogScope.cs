using System.Text.Json;
using CloudEventData;
using Microsoft.Extensions.Logging;

namespace Adapter;

/// <summary>
/// Every line written while a command is handled carries the command's correlation id and type, so a command's path through
/// the API, the queue and this component is one filter in the log store. Declared before the consumer's try, it is still
/// open in the catches, where the line that matters most is written. It never fails a command: a payload it cannot read
/// is named unknown and the mapper refuses it as usual.
/// </summary>
public sealed class CommandLogScope(ILogger logger) : IDisposable
{
    private IDisposable? _scope;

    public void Open(CloudEventRequest? request)
    {
        if (request is null) return;
        _scope = logger.BeginScope("{windlet.correlationId} {windlet.commandType}", CorrelationIdOf(request), Named(request.Type));
    }

    public void Dispose() => _scope?.Dispose();

    public static string CorrelationIdOf(CloudEventRequest request)
    {
        try
        {
            using var data = JsonDocument.Parse(request.Data?.ToString() ?? string.Empty);
            if (data.RootElement.ValueKind == JsonValueKind.Object)
                foreach (var property in data.RootElement.EnumerateObject())
                    if (property.Name.Equals("CorrelationId", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String)
                        return Named(property.Value.GetString());
        }
        catch (Exception)
        {
        }
        return "unknown";
    }

    /// <summary>A client wrote it and a console prints a scope as it is: what does not read as the id the log queries filter by is not written.</summary>
    private static string Named(string? value) =>
        value is { Length: > 0 and <= 128 } && value.All(c => char.IsAsciiLetterOrDigit(c) || "._:/=+-".Contains(c)) ? value : "unknown";
}
