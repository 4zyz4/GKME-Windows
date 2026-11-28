using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GKME.Core;
using GKME.Localization;

namespace GKME.Web;

/// <summary>
/// The one seam between the HTTP host and the browser bridge.
/// <see cref="StaticHost"/> stops being an HTTP server at this point: it hands
/// over the connection, the parsed request that asked for it and the peer
/// address, and whoever implements this owns the socket until it closes.
///
/// Nothing about HTTP crosses this seam, and nothing about WebSocket framing
/// crosses back — which is what lets each side be reasoned about (and tested)
/// on its own.
/// </summary>
public interface IBrowserSocketHandler
{
    Task HandleAsync(Stream stream, HttpRequest request, IPAddress peer, CancellationToken cancellationToken);
}

/// <summary>
/// The embedded HTTP/1.1 host: it accepts connections, keeps them alive across
/// requests, serves the GKME-Web front end from disk, and routes the WebSocket
/// upgrade to a <see cref="IBrowserSocketHandler"/>.
///
/// It knows nothing about gamepads or the protobuf protocol — that starts on the
/// other side of the seam, in <see cref="BrowserBridge"/>.
/// </summary>
public sealed class StaticHost : IDisposable
{
    public const int HttpPort = 37285;

    private readonly IBrowserSocketHandler _browser;
    private readonly string? _webRootOverride;
    private readonly WebTlsOptions? _tls;
    private readonly List<string> _warnings = new();
    private readonly CancellationTokenSource _cts = new();
    private TcpListener? _httpListener;
    private SslServerAuthenticationOptions? _ssl;
    private DateTime _certificateStampUtc;
    private long _lastCertificateCheckMs;
    private long _lastTlsFailureLogMs;
    private bool _disposed;

    /// <param name="browser">Who takes the socket after a <c>/ws</c> upgrade.</param>
    /// <param name="webRoot">Directory to serve; when null the usual locations
    /// next to the executable (and the dev layout) are probed.</param>
    /// <param name="port">Listening port; defaults to the advertised
    /// <see cref="HttpPort"/>. Overridable so a host can be exercised on its own.</param>
    /// <param name="tls">Certificate settings; null serves plain HTTP.</param>
    public StaticHost(IBrowserSocketHandler browser, string? webRoot = null, int port = HttpPort,
        WebTlsOptions? tls = null)
    {
        _browser = browser;
        _webRootOverride = webRoot;
        Port = port;
        _tls = tls;
    }

    public string? WebRoot { get; private set; }
    public bool Running { get; private set; }
    public string LastError { get; private set; } = "";

    /// <summary>Listening port (HTTP and HTTPS share it).</summary>
    public int Port { get; }

    /// <summary>True once a certificate is loaded and TLS is served.</summary>
    public bool Https => _ssl != null;

    /// <summary>Host name on the certificate; also the host of the advertised URL.</summary>
    public string? TlsHost => _tls?.HostName;

    /// <summary>Expiry of the loaded certificate, for the UI.</summary>
    public DateTime? CertificateNotAfter { get; private set; }

    /// <summary>Localized, non-fatal certificate problems (expiring, wrong host).</summary>
    public IReadOnlyList<string> Warnings
    {
        get { lock (_warnings) return _warnings.ToArray(); }
    }

    /// <summary>Raised with the primary URL once the server is up.</summary>
    public event Action<string>? OnStarted;

    public void Start()
    {
        if (Running) return;
        try
        {
            WebRoot = _webRootOverride
                ?? ResolveWebRoot()
                ?? throw new DirectoryNotFoundException(Localizer.Instance.Get("Web_FolderNotFound"));
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return;
        }

        // A TLS misconfiguration is reported instead of falling back to HTTP:
        // silently serving plain HTTP would leave motion sensors unavailable
        // and look like the gyro feature is broken.
        if (_tls != null && !LoadCertificate())
            return;

        try
        {
            _httpListener = new TcpListener(IPAddress.Any, Port);
            _httpListener.Start();
            _ = Task.Run(() => AcceptLoopAsync(_httpListener));
        }
        catch (Exception ex)
        {
            LastError = Localizer.Instance.Format("Web_PortUnavailable", Port, ex.Message);
            _httpListener = null;
        }

        Running = _httpListener != null;
        if (Running)
            OnStarted?.Invoke(PrimaryUrl());
    }

    public string PrimaryUrl() => BuildUrl(TlsHost is { Length: > 0 } host ? host : GetPrimaryLanAddress());

    /// <summary>Builds the controller URL for a specific interface address, or
    /// for the certificate's host name when TLS is on.</summary>
    public string BuildUrl(string address) => $"{(Https ? "https" : "http")}://{address}:{Port}/";

    // ────────────────────────── TLS ──────────────────────────

    /// <summary>Loads the PKCS#12 file once at startup. Errors are returned
    /// through <see cref="LastError"/> so the window can show them verbatim.</summary>
    private bool LoadCertificate()
    {
        var tls = _tls!;
        if (tls.HostName is not null && string.IsNullOrWhiteSpace(tls.HostName))
        {
            LastError = Localizer.Instance.Get("Web_TlsHostRequired");
            return false;
        }
        if (string.IsNullOrWhiteSpace(tls.CertificatePath))
        {
            LastError = Localizer.Instance.Get("Web_TlsCertPathRequired");
            return false;
        }
        if (!File.Exists(tls.CertificatePath))
        {
            LastError = Localizer.Instance.Format("Web_TlsCertMissing", tls.CertificatePath);
            return false;
        }

        try
        {
            var material = WebTls.Load(tls.CertificatePath, tls.Password);
            if (!material.Leaf.HasPrivateKey)
            {
                LastError = Localizer.Instance.Get("Web_TlsNoPrivateKey");
                return false;
            }

            _ssl = WebTls.ServerOptions(material);
            CertificateNotAfter = material.Leaf.NotAfter.ToLocalTime();
            _certificateStampUtc = File.GetLastWriteTimeUtc(tls.CertificatePath);
            SetWarnings(WebTls.Describe(material.Leaf, tls.HostName ?? ""));
            foreach (var warning in Warnings)
                Log.Warn($"web TLS: {warning}");
            return true;
        }
        catch (Exception ex)
        {
            LastError = Localizer.Instance.Format("Web_TlsLoadFailed", ex.Message);
            Log.Error("web TLS certificate could not be loaded", ex);
            return false;
        }
    }

    /// <summary>Re-reads the certificate when the file changed, so a renewal
    /// (win-acme, certbot, a manual copy) takes effect without restarting.
    /// Checked at most every ten seconds, on the next incoming connection.</summary>
    private void RefreshCertificateIfChanged()
    {
        if (_tls == null) return;
        var now = Environment.TickCount64;
        if (now - _lastCertificateCheckMs < 10_000) return;
        _lastCertificateCheckMs = now;

        try
        {
            var stamp = File.GetLastWriteTimeUtc(_tls.CertificatePath);
            if (stamp == _certificateStampUtc) return;

            var certificate = WebTls.Load(_tls.CertificatePath, _tls.Password);
            if (!certificate.Leaf.HasPrivateKey) return;

            // Swap the options reference; a handshake already in progress keeps
            // the old certificate until it completes. Old instances are not
            // disposed on purpose: renewals are rare and a live handshake may
            // still hold the key.
            _ssl = WebTls.ServerOptions(certificate);
            CertificateNotAfter = certificate.Leaf.NotAfter.ToLocalTime();
            _certificateStampUtc = stamp;
            SetWarnings(WebTls.Describe(certificate.Leaf, _tls.HostName ?? ""));
            Log.Info($"web TLS certificate reloaded (expires {certificate.Leaf.NotAfter:u})");
        }
        catch (Exception ex)
        {
            Log.Warn($"web TLS certificate reload failed: {ex.Message}");
        }
    }

    private void SetWarnings(IEnumerable<string> warnings)
    {
        lock (_warnings)
        {
            _warnings.Clear();
            _warnings.AddRange(warnings);
        }
    }

    /// <summary>Answers a plaintext request on the TLS port with a redirect to
    /// the same path over https. An old http:// bookmark or a photo of the QR
    /// code taken before HTTPS was enabled then heals itself instead of ending
    /// as the browser's "empty response".</summary>
    private async Task RedirectToHttpsAsync(Stream stream, IPAddress peer)
    {
        var header = await ReadRequestHeaderAsync(stream, _cts.Token);
        if (header == null) return;

        var request = HttpRequest.Parse(header);
        var path = request?.Path;
        if (string.IsNullOrEmpty(path)) path = "/";
        if (!string.IsNullOrEmpty(request?.QueryString)) path += "?" + request.QueryString;

        var host = request != null && request.Headers.TryGetValue("Host", out var value)
                   && !string.IsNullOrWhiteSpace(value)
            ? value
            : $"{GetPrimaryLanAddress()}:{Port}";

        var location = $"https://{host}{path}";
        Log.Info($"web: plain HTTP on the TLS port from {peer}; redirecting to {location}");

        var body = Encoding.UTF8.GetBytes($"This port only serves HTTPS. Open {location}\r\n");
        // 302 rather than 301: the mode can be switched back to HTTP, and a
        // cached permanent redirect would then keep forcing https.
        await HttpResponse.WriteAsync(stream, 302, "Found",
            "text/plain; charset=utf-8", body, cache: false, location: location);
    }

    /// <summary>Lists usable IPv4 LAN interfaces (skipping loopback and
    /// link-local addresses) so the user can pick which one to advertise.</summary>
    public static IReadOnlyList<LanInterfaceInfo> EnumerateLanInterfaces()
    {
        var list = new List<LanInterfaceInfo>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var address = ua.Address.ToString();
                    if (address.StartsWith("169.254.")) continue;
                    list.Add(new LanInterfaceInfo { Name = ni.Name, Address = address });
                }
            }
        }
        catch { }
        return list;
    }

    private async Task AcceptLoopAsync(TcpListener listener)
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(_cts.Token);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch { continue; }

            _ = Task.Run(() => HandleClientAsync(client));
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        Stream? stream = null;
        var clientAddress = (client.Client.RemoteEndPoint as IPEndPoint)?.Address
            ?? IPAddress.Loopback;
        try
        {
            client.NoDelay = true;
            var network = client.GetStream();
            stream = network;

            if (_tls != null)
            {
                RefreshCertificateIfChanged();
                var sslOptions = _ssl;
                if (sslOptions == null) return;

                // A TLS ClientHello always starts with a handshake record (0x16).
                // Anything else on this port is an old http:// bookmark: answer
                // with a redirect instead of closing the socket, which browsers
                // surface as a cryptic ERR_EMPTY_RESPONSE.
                var peek = new byte[1];
                var peeked = await client.Client.ReceiveAsync(
                    peek.AsMemory(0, 1), SocketFlags.Peek, _cts.Token);
                if (peeked <= 0) return;
                if (peek[0] != 0x16)
                {
                    await RedirectToHttpsAsync(network, clientAddress);
                    return;
                }

                var ssl = new SslStream(network, leaveInnerStreamOpen: false);
                await ssl.AuthenticateAsServerAsync(sslOptions, _cts.Token);
                stream = ssl;
            }

            // HTTP/1.1 keep-alive: serve requests on the same socket until the
            // peer closes or upgrades to a WebSocket.
            while (!_cts.IsCancellationRequested)
            {
                var header = await ReadRequestHeaderAsync(stream, _cts.Token);
                if (header == null) break;

                var req = HttpRequest.Parse(header);
                if (req == null || !string.Equals(req.Method, "GET", StringComparison.OrdinalIgnoreCase))
                {
                    await HttpResponse.WriteAsync(stream, 405, "Method Not Allowed", "text/plain",
                        Encoding.UTF8.GetBytes("Only GET is supported."));
                    break;
                }

                if (string.Equals(req.Path, "/ws", StringComparison.OrdinalIgnoreCase))
                {
                    // The bridge owns the socket from here on.
                    await _browser.HandleAsync(stream, req, clientAddress, _cts.Token);
                    return;
                }

                await ServeStaticAsync(stream, req);
            }
        }
        // A client that speaks plain HTTP to the TLS port is redirected above;
        // an untrusted/corrupt handshake ends here. Neither is a fault worth a
        // stack trace, but one line a minute helps when a phone still fails.
        catch (AuthenticationException ex)
        {
            var now = Environment.TickCount64;
            if (now - Interlocked.Read(ref _lastTlsFailureLogMs) > 60_000)
            {
                Interlocked.Exchange(ref _lastTlsFailureLogMs, now);
                Log.Warn($"web TLS handshake failed: {ex.Message}");
            }
        }
        catch (IOException) { }
        catch (SocketException) { }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            Log.Error("web client error", ex);
        }
        finally
        {
            try { stream?.Dispose(); } catch { }
            try { client.Close(); } catch { }
        }
    }

    // ────────────────────────── Static files ──────────────────────────

    private static readonly Dictionary<string, string> MimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".htm"] = "text/html; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
        [".mjs"] = "text/javascript; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".json"] = "application/json; charset=utf-8",
        [".map"] = "application/json; charset=utf-8",
        [".svg"] = "image/svg+xml",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".ico"] = "image/x-icon",
        [".woff"] = "font/woff",
        [".woff2"] = "font/woff2",
        [".ttf"] = "font/ttf",
        [".wasm"] = "application/wasm",
        [".txt"] = "text/plain; charset=utf-8",
        [".webmanifest"] = "application/manifest+json",
    };

    private async Task ServeStaticAsync(Stream stream, HttpRequest req)
    {
        var root = WebRoot!;
        var path = req.Path;
        if (string.IsNullOrEmpty(path) || path == "/") path = "/index.html";

        var relative = Uri.UnescapeDataString(path.TrimStart('/'));
        var full = Path.GetFullPath(Path.Combine(root, relative));

        // Path-traversal guard: the resolved file must stay inside the web root.
        var rootFull = Path.GetFullPath(root);
        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
        {
            await HttpResponse.WriteAsync(stream, 403, "Forbidden", "text/plain",
                Encoding.UTF8.GetBytes("Forbidden."));
            return;
        }

        if (Directory.Exists(full))
            full = Path.Combine(full, "index.html");

        if (!File.Exists(full))
        {
            // SPA-ish fallback: unknown extension-less routes serve index.html.
            var fallback = Path.Combine(rootFull, "index.html");
            if (!Path.HasExtension(relative) && File.Exists(fallback))
                full = fallback;
            else
            {
                await HttpResponse.WriteAsync(stream, 404, "Not Found", "text/plain",
                    Encoding.UTF8.GetBytes("Not found: " + path));
                return;
            }
        }

        byte[] bytes;
        try { bytes = await File.ReadAllBytesAsync(full, _cts.Token); }
        catch
        {
            await HttpResponse.WriteAsync(stream, 500, "Internal Server Error", "text/plain",
                Encoding.UTF8.GetBytes("Read error."));
            return;
        }

        var ext = Path.GetExtension(full);
        var mime = MimeTypes.TryGetValue(ext, out var m) ? m : "application/octet-stream";
        // Only cache immutable assets. Scripts/styles must revalidate so a web
        // update is picked up without a manual hard-refresh.
        var cacheable = ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp"
            or ".svg" or ".ico" or ".woff" or ".woff2" or ".ttf";
        await HttpResponse.WriteAsync(stream, 200, "OK", mime, bytes, cache: cacheable);
    }

    // ────────────────────────── HTTP parsing ──────────────────────────

    private static async Task<string?> ReadRequestHeaderAsync(Stream stream, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var buf = new byte[4096];
        while (sb.Length < 65536)
        {
            int n = await stream.ReadAsync(buf.AsMemory(0, buf.Length), ct);
            if (n <= 0) return sb.Length == 0 ? null : sb.ToString();
            sb.Append(Encoding.ASCII.GetString(buf, 0, n));
            if (sb.ToString().Contains("\r\n\r\n")) return sb.ToString();
        }
        return null;
    }

    // ────────────────────────── Paths ──────────────────────────

    private static string? ResolveWebRoot()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new List<string>
        {
            Path.Combine(baseDir, "web"),
            Path.Combine(baseDir, "GKME-Web"),
        };

        // Dev layout: the app runs from bin/<cfg>/<tfm>/<rid>/ and the site
        // lives in the sibling GKME-Web checkout. Walk up instead of assuming
        // a fixed depth so the same lookup works on Windows and Linux (whose
        // output folders have one component less).
        try
        {
            var dir = new DirectoryInfo(baseDir);
            for (var i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
                candidates.Add(Path.Combine(dir.FullName, "GKME-Web"));
        }
        catch { }

        foreach (var c in candidates)
        {
            if (File.Exists(Path.Combine(c, "index.html")))
                return c;
        }
        return null;
    }

    public static IEnumerable<IPAddress> GetAllLocalAddresses()
    {
        IPAddress[] addrs = Array.Empty<IPAddress>();
        try { addrs = Dns.GetHostAddresses(Dns.GetHostName()); }
        catch { }

        foreach (var a in addrs)
        {
            if (a.AddressFamily == AddressFamily.InterNetwork)
                yield return a;
        }
    }

    public static string GetPrimaryLanAddress()
    {
        foreach (var a in GetAllLocalAddresses())
        {
            var s = a.ToString();
            if (s.StartsWith("169.254.")) continue;
            return s;
        }
        return "127.0.0.1";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts.Cancel(); } catch { }
        try { _httpListener?.Stop(); } catch { }
        _httpListener = null;
        Running = false;
        try { _cts.Dispose(); } catch { }
    }
}
