using Evento;

namespace Domain.Commands;

/// <summary>The market's process manager rents a machine for an order no node has room for. The edge writes the startup script, which is never recorded.</summary>
public class RentMachine : Command
{
    public string CorrelationId { get; set; } = string.Empty;
    public string TenantId { get; set; } = string.Empty;
    public string Order { get; set; } = string.Empty;
    public string Provider { get; set; } = string.Empty;
    public string MachineType { get; set; } = string.Empty;
    public long DiskBytes { get; set; }
    public string StartupScript { get; set; } = string.Empty;
    public IDictionary<string, string> Metadata { get; set; } = new Dictionary<string, string>();
}
