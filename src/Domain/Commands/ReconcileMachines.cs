using Evento;

namespace Domain.Commands;

/// <summary>The market's process manager has what the providers hold set against what the store holds.</summary>
public class ReconcileMachines : Command
{
    public string CorrelationId { get; set; } = string.Empty;
    public string TenantId { get; set; } = string.Empty;
    public int GraceSeconds { get; set; }
    public IDictionary<string, string> Metadata { get; set; } = new Dictionary<string, string>();
}
