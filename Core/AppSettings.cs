namespace GKME.Core;

/// <summary>User preferences persisted to <c>%LOCALAPPDATA%\GKME\settings.json</c>.</summary>
public sealed class AppSettings
{
    /// <summary>Language code: <c>system</c>, <c>en</c>, <c>zh-CN</c>,
    /// <c>zh-HK</c>, <c>zh-TW</c>, <c>ru</c> or <c>fr</c>.</summary>
    public string Language { get; set; } = "system";

    /// <summary>True once the user accepted the GPLv3 on first launch. The
    /// Windows installer asks for the same consent itself, so this flag is
    /// only consulted on platforms without an installer (Linux).</summary>
    public bool LicenseAccepted { get; set; }

    /// <summary>Transport of the embedded web controller. Off by default: the
    /// plain HTTP server keeps working for every device, HTTPS is opt-in
    /// because it needs a certificate for a domain that resolves to this PC.</summary>
    public WebHttpsSettings WebHttps { get; set; } = new();
}

/// <summary>HTTPS settings for the embedded web controller.
///
/// <para>Browsers only expose motion sensors (and other powerful APIs) in a
/// secure context, and a page served over HTTPS may only open <c>wss://</c>
/// sockets. Serving the controller itself over TLS therefore fixes both at
/// once: the page and its <c>/ws</c> endpoint stay same-origin.</para></summary>
public sealed class WebHttpsSettings
{
    /// <summary>Requires <see cref="HostName"/> and <see cref="CertificatePath"/>
    /// when <see cref="UseSelfSigned"/> is false.</summary>
    public bool Enabled { get; set; }

    /// <summary>Generate and use a self-signed certificate for this PC's LAN
    /// addresses. Nothing to install or configure; browsers show a one-time
    /// "Advanced → Proceed" warning because the certificate is not publicly
    /// trusted.</summary>
    public bool UseSelfSigned { get; set; } = true;

    /// <summary>Name on the certificate, e.g. <c>pad.example.com</c>. Only used
    /// when <see cref="UseSelfSigned"/> is false. Its DNS A record must resolve
    /// to this PC's LAN address (DNS only, not proxied).</summary>
    public string HostName { get; set; } = "";

    /// <summary>Listening port; the same one is used for HTTP and HTTPS.</summary>
    public int Port { get; set; } = 37285;

    /// <summary>PKCS#12 file holding the certificate and its private key.</summary>
    public string CertificatePath { get; set; } = "";

    /// <summary>Password of the PKCS#12 file, empty when it has none.</summary>
    public string CertificatePassword { get; set; } = "";
}
