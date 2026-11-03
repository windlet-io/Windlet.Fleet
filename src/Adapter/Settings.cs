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
    [ConfigurationKeyName("VERDA_BASE_URL")]
    public string VerdaBaseUrl { get; set; } = "https://api.verda.com/v1";
    /// <summary>Both empty: no such provider on this host, and every rent of it is refused.</summary>
    [ConfigurationKeyName("VERDA_CLIENT_ID")]
    public string VerdaClientId { get; set; } = string.Empty;
    [ConfigurationKeyName("VERDA_CLIENT_SECRET")]
    public string VerdaClientSecret { get; set; } = string.Empty;
    /// <summary>The OS images a node runs on, in order: a type takes the first it supports.</summary>
    [ConfigurationKeyName("VERDA_IMAGES")]
    public string VerdaImages { get; set; } = "24.04.cuda13.0.docker,24.04.cuda12.9-v100.docker,26.04.cuda13.1.docker";
    [ConfigurationKeyName("VERDA_SSH_KEY_ID")]
    public string VerdaSshKeyId { get; set; } = string.Empty;
}
