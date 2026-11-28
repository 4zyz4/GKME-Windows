using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace GKME.Web;

/// <summary>
/// The certificate used when HTTPS is enabled without a domain.
///
/// <para>Browsers only expose motion sensors in a secure context, and that
/// includes <c>https://192.168.x.x</c> — the certificate does not have to be
/// publicly trusted for the page to be secure, the user only has to click
/// through the warning once. Generating a certificate locally keeps the setup
/// at "flip a switch": no domain, no CA, no files to obtain. Publicly trusted
/// certificates (a domain + DNS-01) remain available as a warning-free
/// alternative.</para>
/// </summary>
public static class SelfSignedCertificate
{
    private const int RenewBeforeDays = 30;
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(730);

    /// <summary>Where the generated file lives. LocalApplicationData keeps it
    /// per user; the app needs nothing else to find it again.</summary>
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GKME", "https", "self-signed.pfx");

    /// <summary>Makes sure <paramref name="path"/> holds a certificate that is
    /// still valid and covers every address, generating a new file otherwise.
    /// A DHCP lease change therefore heals itself the next time the web server
    /// starts.</summary>
    public static void Ensure(string path, IEnumerable<IPAddress> addresses)
    {
        // 127.0.0.1 is added so local testing never produces a name mismatch.
        var required = addresses
            .Where(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            .Select(a => a.ToString())
            .Concat(new[] { IPAddress.Loopback.ToString() })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var existing = TryLoad(path);
        if (existing != null)
        {
            try
            {
                if (IsUsable(existing, required)) return;
            }
            finally
            {
                existing.Dispose();
            }
        }

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        File.WriteAllBytes(path, CreatePfx(required));
    }

    private static X509Certificate2? TryLoad(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            return X509CertificateLoader.LoadPkcs12FromFile(path, null,
                X509KeyStorageFlags.DefaultKeySet);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsUsable(X509Certificate2 certificate, string[] required)
    {
        if (!certificate.HasPrivateKey) return false;
        if (certificate.NotAfter.ToUniversalTime() <= DateTime.UtcNow.AddDays(RenewBeforeDays))
            return false;

        X509SubjectAlternativeNameExtension? san;
        try
        {
            san = certificate.Extensions
                .OfType<X509SubjectAlternativeNameExtension>()
                .FirstOrDefault();
            if (san == null) return false;
        }
        catch
        {
            return false;
        }

        HashSet<string> present;
        try
        {
            present = san.EnumerateIPAddresses()
                .Select(a => a.ToString())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }

        return required.All(present.Contains);
    }

    private static byte[] CreatePfx(string[] addresses)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=GKME Web Controller", rsa,
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        var san = new SubjectAlternativeNameBuilder();
        foreach (var address in addresses)
        {
            if (IPAddress.TryParse(address, out var ip)) san.AddIpAddress(ip);
        }
        san.AddDnsName("localhost");
        request.CertificateExtensions.Add(san.Build());

        request.CertificateExtensions.Add(
            new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(
            new X509KeyUsageExtension(
                X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
                critical: false));
        // Server authentication only.
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, critical: false));

        var now = DateTimeOffset.Now;
        using var certificate = request.CreateSelfSigned(now.AddDays(-1), now.Add(Lifetime));
        return certificate.Export(X509ContentType.Pfx);
    }
}
