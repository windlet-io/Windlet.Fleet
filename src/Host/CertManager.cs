using System.Security.Cryptography.X509Certificates;
using Adapter;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.OpenSsl;
using Org.BouncyCastle.Pkcs;
using Org.BouncyCastle.Security;

namespace Host;

public class CertManager 
{
    public static X509Certificate2 GetCertificate(Settings settings)
    {
        var cert = LoadCertificate(settings.EventStore_Certificate);
        var privateKey = LoadPrivateKey(settings.EventStore_CertificatePrivateKey);
        return ConvertToX509Certificate2(cert, privateKey);
    }

    static Org.BouncyCastle.X509.X509Certificate LoadCertificate(string cert)
    {
        using var reader = new StringReader(cert);
        var pemReader = new PemReader(reader);
        return (Org.BouncyCastle.X509.X509Certificate)pemReader.ReadObject();
    }

    static AsymmetricKeyParameter LoadPrivateKey(string key)
    {
        using var reader = new StringReader(key);
        var pemReader = new PemReader(reader);
        var keyObject = pemReader.ReadObject();
        if (keyObject is AsymmetricCipherKeyPair keyPair)
            return keyPair.Private;
        throw new InvalidDataException("Invalid private key format");
    }

    static X509Certificate2 ConvertToX509Certificate2(Org.BouncyCastle.X509.X509Certificate cert, AsymmetricKeyParameter privateKey)
    {
        // Create the PFX (PKCS#12) store with a MemoryStream
        using (var stream = new MemoryStream())
        {
            var store = new Pkcs12StoreBuilder().Build();

            var certificateEntry = new X509CertificateEntry(cert);
            store.SetCertificateEntry("cert", certificateEntry);
            store.SetKeyEntry("cert", new AsymmetricKeyEntry(privateKey), new[] { certificateEntry });

            // Save the PFX with no password
            store.Save(stream, null, new SecureRandom());

            return X509CertificateLoader.LoadPkcs12(stream.ToArray(), null, X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.Exportable);
        }
    }
}