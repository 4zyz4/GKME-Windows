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

    /// <summary>Transport of the embedded web controller.</summary>
    public WebHttpsSettings WebHttps { get; set; } = new();
}

/// <summary>HTTPS switch for the embedded web controller.
///
/// <para>Enabling it makes the host generate its own certificate for the LAN
/// addresses and serve the page over TLS. Browsers only expose motion sensors
/// (and other powerful APIs) in a secure context, and a page served over HTTPS
/// may only open <c>wss://</c> sockets, so this single switch covers both. The
/// certificate is self-signed: the phone shows a one-time "Advanced → Proceed"
/// warning, after which everything, including the WebSocket, works.</para></summary>
public sealed class WebHttpsSettings
{
    /// <summary>Serve the controller over HTTPS instead of HTTP.</summary>
    public bool Enabled { get; set; }
}
