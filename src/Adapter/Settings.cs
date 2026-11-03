using Microsoft.Extensions.Configuration;

namespace Adapter;

/// <summary>
/// What the host needs, from the environment or from the Development placeholders in appsettings.Development.json: never a
/// value committed for production. The keys are the environment variables' names.
/// </summary>
public class Settings
{
    [ConfigurationKeyName("EVENTSTORE_LINK")]
    public string EventStore_Link { get; set; } = string.Empty;
    [ConfigurationKeyName("EVENTSTORE_CERTIFICATE")]
    public string EventStore_Certificate { get; set; } = string.Empty;
    [ConfigurationKeyName("EVENTSTORE_CERTIFICATEPRIVATEKEY")]
    public string EventStore_CertificatePrivateKey { get; set; } = string.Empty;
    [ConfigurationKeyName("BUS_LINK")]
    public string BUS_LINK { get; set; } = string.Empty;
    [ConfigurationKeyName("QUEUE_NAME")]
    public string QueueName { get; set; } = "sbq-windlet-fleet";
    [ConfigurationKeyName("EVENT_CATEGORY")]
    public string EventCategory { get; set; } = "WindletFleet";
    [ConfigurationKeyName("CLOUD_REQUEST_SOURCE")]
    public string CloudRequestSource { get; set; } = "fleet";
    /// <summary>What every machine's name starts with, the environment's own: a reconcile touches nothing outside it.</summary>
    [ConfigurationKeyName("MACHINE_NAME_PREFIX")]
    public string MachineNamePrefix { get; set; } = "windlet-m-";
}
