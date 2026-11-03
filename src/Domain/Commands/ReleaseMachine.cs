using Evento;

namespace Domain.Commands;

/// <summary>The market's process manager releases a machine: idle past its bound, or not up in time.</summary>
public class ReleaseMachine : Command
{
    public string CorrelationId { get; set; } = string.Empty;
    public string TenantId { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public IDictionary<string, string> Metadata { get; set; } = new Dictionary<string, string>();
}
