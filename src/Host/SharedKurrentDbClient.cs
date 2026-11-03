using Adapter;
using KurrentDB.Client;

namespace Host;

public class SharedKurrentDbClient(KurrentDBClient client)
{
    public KurrentDBClient Client { get; } = client ?? throw new ArgumentNullException(nameof(client));
    public void Dispose() => throw new InvalidOperationException("SharedKurrentDbClient must not be disposed. It is a singleton.");

    public static KurrentDBClient BuildClient(Settings settings)
    {
        var connSettings = KurrentDBClientSettings.Create(settings.EventStore_Link);
        connSettings.ConnectionName = $"{settings.CloudRequestSource}-singleton";
        connSettings.CreateHttpMessageHandler = () =>
        {
            var handler = new HttpClientHandler();
            if (string.IsNullOrWhiteSpace(settings.EventStore_Certificate)) return handler;
            var cert = CertManager.GetCertificate(settings);
            handler.ClientCertificates.Add(cert);
            handler.ServerCertificateCustomValidationCallback = (message, cert, chain, errors) => true;
            return handler;
        };
        return new KurrentDBClient(connSettings);
    }
}