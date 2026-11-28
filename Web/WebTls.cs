using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using GKME.Localization;

namespace GKME.Web;

/// <summary>What the embedded host needs to serve TLS: the PKCS#12 file (with
/// its optional password) and, for a publicly trusted certificate, the name it
/// was issued for. <see cref="HostName"/> is also the host part of the
/// advertised URL in that case.
///
/// <para><see cref="HostName"/> is null for the built-in self-signed
/// certificate: the URL then follows the selected LAN address (the certificate
/// carries every local IPv4 as an IP SAN), which is what the one-switch HTTPS
/// mode uses.</para></summary>
public sealed record WebTlsOptions(string? HostName, string CertificatePath, string? Password);

/// <summary>A PKCS#12 split into the leaf (the one with the private key) and
/// the certificates that have to travel with it. Android clients in particular
/// reject a chain-less leaf, so the intermediates are kept and handed to
/// <c>SslStreamCertificateContext</c> instead of being dropped.</summary>
public sealed record WebCertificate(X509Certificate2 Leaf, X509Certificate2Collection Chain);

/// <summary>Loading and sanity-checking the certificate.
///
/// <para>Everything here is deliberately non-fatal: a certificate that expired
/// last week still lets the phone connect after a warning page, so the host
/// keeps starting and the UI explains what to fix instead of going dark.</para></summary>
public static class WebTls
{
    /// <summary>Reads a PKCS#12 file. Uses the .NET 9+ loader rather than the
    /// obsolete <c>X509Certificate2</c> file constructors.</summary>
    public static WebCertificate Load(string path, string? password)
    {
        var pwd = string.IsNullOrEmpty(password) ? null : password;
        var certificates = X509CertificateLoader.LoadPkcs12CollectionFromFile(
            path, pwd, X509KeyStorageFlags.DefaultKeySet);

        var leaf = certificates.Cast<X509Certificate2>().FirstOrDefault(c => c.HasPrivateKey)
            ?? certificates[0];

        var chain = new X509Certificate2Collection();
        foreach (var certificate in certificates)
        {
            if (!ReferenceEquals(certificate, leaf)) chain.Add(certificate);
        }

        return new WebCertificate(leaf, chain);
    }

    /// <summary>Builds the handshake options. The extra certificates are
    /// attached as a context so the phone receives the full chain; <c>offline</c>
    /// keeps chain building from reaching for OCSP/CRL over the network.</summary>
    public static SslServerAuthenticationOptions ServerOptions(WebCertificate material)
    {
        SslStreamCertificateContext? context = null;
        try
        {
            context = SslStreamCertificateContext.Create(
                material.Leaf, material.Chain, offline: true);
        }
        catch
        {
            // A context is an optimisation for chain completeness, not a
            // requirement: serving the bare leaf still works for clients that
            // can fetch the intermediate themselves.
        }

        return new SslServerAuthenticationOptions
        {
            ServerCertificate = material.Leaf,
            ServerCertificateContext = context,
            // The controller is authenticated by the session handshake, not by
            // a client certificate; the transport only has to be private.
            ClientCertificateRequired = false,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            // HTTP/1.1 only: the host speaks HTTP/1.1 and upgrades that same
            // connection to a WebSocket, so ALPN must not offer h2.
            ApplicationProtocols = new List<SslApplicationProtocol>
            {
                SslApplicationProtocol.Http11,
            },
        };
    }

    /// <summary>Localized problems with a loaded certificate for
    /// <paramref name="hostName"/>. An empty list means the certificate is
    /// usable; expiry is reported separately so the caller can decide whether
    /// it is a warning or an error.</summary>
    public static List<string> Describe(X509Certificate2 certificate, string hostName)
    {
        var problems = new List<string>();
        var notAfter = certificate.NotAfter.ToLocalTime();
        var now = DateTime.Now;

        if (!certificate.HasPrivateKey)
            problems.Add(Localizer.Instance.Get("Web_TlsNoPrivateKey"));
        else if (notAfter <= now)
            problems.Add(Localizer.Instance.Format("Web_TlsExpired", notAfter.ToString("yyyy-MM-dd")));
        else if (notAfter <= now.AddDays(14))
            problems.Add(Localizer.Instance.Format("Web_TlsExpiring", notAfter.ToString("yyyy-MM-dd")));

        // MatchesHostname checks the subject alternative names and the
        // subject, including wildcards; it needs a non-empty host.
        if (!string.IsNullOrWhiteSpace(hostName) && !certificate.MatchesHostname(hostName))
            problems.Add(Localizer.Instance.Format("Web_TlsHostMismatch", hostName));

        return problems;
    }
}
