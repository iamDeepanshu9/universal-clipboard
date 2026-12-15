using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace UniversalClipboard;

internal static class DeviceIdentity
{
    private const string Subject = "CN=Universal Clipboard Windows";
    private const string Label = "Universal Clipboard pairing identity";

    internal static X509Certificate2 Load()
    {
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        foreach (X509Certificate2 certificate in store.Certificates)
        {
            if (certificate.Subject == Subject && certificate.FriendlyName == Label &&
                certificate.HasPrivateKey && certificate.NotAfter > DateTime.Now)
                return certificate;
            certificate.Dispose();
        }

        using var key = RSA.Create(2048);
        var request = new CertificateRequest(Subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.2") }, true));
        using var temporary = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
        string password = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        byte[] pfx = temporary.Export(X509ContentType.Pkcs12, password);
        try
        {
            var certificate = X509CertificateLoader.LoadPkcs12(pfx, password,
                X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.PersistKeySet);
            certificate.FriendlyName = Label;
            store.Add(certificate);
            return certificate;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfx);
        }
    }

    internal static string Fingerprint(X509Certificate certificate) =>
        Convert.ToHexStringLower(certificate.GetCertHash(HashAlgorithmName.SHA256));
}
