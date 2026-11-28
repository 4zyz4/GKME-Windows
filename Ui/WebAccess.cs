using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using GKME.Core;
using GKME.Localization;
using GKME.Web;

namespace GKME.Ui;

/// <summary>How the embedded web controller is reachable right now: the
/// certificate's host name when TLS is on, or the picked LAN interface when it
/// is not. Warnings are already localized.</summary>
public sealed record WebAccessOptions(
    bool Running,
    bool Https,
    string? TlsHost,
    int Port,
    DateTime? CertificateNotAfter,
    IReadOnlyList<string> Warnings);

/// <summary>
/// The embedded web controller's advertised address: the list of usable LAN
/// interfaces, the chosen one, and the URL / host / QR code that follow from it.
/// Split out of the view model so the web entry is one small module instead of
/// being interleaved with the device board and the dialogs.
/// </summary>
public sealed class WebAccess : INotifyPropertyChanged
{
    private WebAccessOptions _options = new(false, false, null, StaticHost.HttpPort, null, Array.Empty<string>());
    private LanInterfaceInfo? _selected;
    private string _url = "";
    private string _host = "";
    private string _status = "";
    private string _hint = "";
    private string _warning = "";
    private Bitmap? _qrCode;

    public ObservableCollection<LanInterfaceInfo> Interfaces { get; } = new();

    /// <summary>Selected interface; drives the advertised HTTP URL and QR code.</summary>
    public LanInterfaceInfo? Selected
    {
        get => _selected;
        set
        {
            if (ReferenceEquals(_selected, value)) return;
            _selected = value;
            OnPropertyChanged();
            Update();
        }
    }

    /// <summary>LAN URL of the embedded web controller (HTTP or HTTPS).</summary>
    public string Url
    {
        get => _url;
        private set
        {
            _url = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasUrl));
        }
    }

    /// <summary>Current advertised host, e.g. "http://192.168.1.5:37285".</summary>
    public string Host
    {
        get => _host;
        private set { _host = value; OnPropertyChanged(); }
    }

    /// <summary>Certificate state when HTTPS is on, e.g. "valid until …".</summary>
    public string Status
    {
        get => _status;
        private set { _status = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasStatus)); }
    }

    /// <summary>DNS hint or mismatch for the certificate's host name.</summary>
    public string Hint
    {
        get => _hint;
        private set { _hint = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasHint)); }
    }

    /// <summary>Non-fatal certificate problems (expiring, wrong host name).</summary>
    public string Warning
    {
        get => _warning;
        private set { _warning = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasWarning)); }
    }

    /// <summary>QR code pointing at <see cref="Url"/>.</summary>
    public Bitmap? QrCode
    {
        get => _qrCode;
        private set { _qrCode = value; OnPropertyChanged(); }
    }

    public bool HasUrl => !string.IsNullOrEmpty(_url);
    public bool HasStatus => !string.IsNullOrEmpty(_status);
    public bool HasHint => !string.IsNullOrEmpty(_hint);
    public bool HasWarning => !string.IsNullOrEmpty(_warning);

    /// <summary>True when the controller is served over TLS.</summary>
    public bool IsHttps => _options.Https;

    /// <summary>True when HTTPS uses the generated certificate: the URL follows
    /// the selected LAN address instead of a certificate name.</summary>
    public bool IsSelfSigned => _options.Https && string.IsNullOrWhiteSpace(_options.TlsHost);

    /// <summary>True when the controller is served over plain HTTP.</summary>
    public bool IsHttp => _options.Running && !_options.Https;

    /// <summary>True when the interface picker drives the advertised URL, which
    /// is the case for HTTP and for the self-signed HTTPS mode.</summary>
    public bool ShowInterfacePicker => _options.Running && string.IsNullOrWhiteSpace(_options.TlsHost);

    /// <summary>Populates the interface list and applies the transport the
    /// embedded host is actually running with.</summary>
    public void Configure(WebAccessOptions options)
    {
        _options = options;

        Interfaces.Clear();
        foreach (var nic in StaticHost.EnumerateLanInterfaces())
            Interfaces.Add(nic);

        var previous = _selected?.Address;
        var primary = StaticHost.GetPrimaryLanAddress();
        _selected = Interfaces.FirstOrDefault(i => i.Address == previous)
            ?? Interfaces.FirstOrDefault(i => i.Address == primary)
            ?? Interfaces.FirstOrDefault();

        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(IsHttps));
        OnPropertyChanged(nameof(IsHttp));
        OnPropertyChanged(nameof(IsSelfSigned));
        OnPropertyChanged(nameof(ShowInterfacePicker));
        Update();
    }

    private void Update()
    {
        if (!_options.Running)
        {
            // Nothing is listening: showing an address would be a lie. The card
            // still renders because it carries the failure reason.
            Clear();
            return;
        }

        if (_options.Https && !string.IsNullOrWhiteSpace(_options.TlsHost))
        {
            // A publicly trusted certificate: the certificate's name is the URL.
            var url = $"https://{_options.TlsHost}:{_options.Port}/";
            Url = url;
            Host = $"https://{_options.TlsHost}:{_options.Port}";
            try { QrCode = QrCodeImage.Render(url); }
            catch { QrCode = null; }

            Warning = string.Join("\n", _options.Warnings);
            Status = _options.CertificateNotAfter is { } until
                ? Localizer.Instance.Format("Web_TlsActive", until.ToString("yyyy-MM-dd"))
                : "";
            Hint = Localizer.Instance.Format("Web_TlsDnsHint", _options.TlsHost, StaticHost.GetPrimaryLanAddress());
            _ = CheckDnsAsync(_options.TlsHost);
            return;
        }

        var address = _selected?.Address;
        if (string.IsNullOrEmpty(address))
        {
            Clear();
            return;
        }

        // HTTP, or the generated certificate whose IP SANs follow the interface.
        var scheme = _options.Https ? "https" : "http";
        var modeUrl = $"{scheme}://{address}:{_options.Port}/";
        Url = modeUrl;
        Host = $"{scheme}://{address}:{_options.Port}";
        try { QrCode = QrCodeImage.Render(modeUrl); }
        catch { QrCode = null; }
        Hint = "";

        if (_options.Https)
        {
            // The one thing the user has to know about a self-signed cert.
            var warnings = new List<string>(_options.Warnings)
            {
                Localizer.Instance.Get("Web_TlsSelfSignedWarning"),
            };
            Warning = string.Join("\n", warnings);
            Status = _options.CertificateNotAfter is { } until
                ? Localizer.Instance.Format("Web_TlsSelfSignedActive", until.ToString("yyyy-MM-dd"))
                : "";
        }
        else
        {
            Warning = "";
            Status = "";
        }
    }

    private void Clear()
    {
        Url = "";
        Host = "";
        QrCode = null;
        Status = "";
        Hint = "";
        Warning = "";
    }

    /// <summary>Confirms that the certificate's name really points at this
    /// machine — the one misconfiguration that looks like "HTTPS is broken"
    /// while the server itself is fine. Resolves on a worker thread because
    /// <see cref="System.Net.Dns"/> can block for seconds.</summary>
    private async Task CheckDnsAsync(string host)
    {
        var local = StaticHost.GetAllLocalAddresses()
            .Select(a => a.ToString())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        string hint;
        try
        {
            var addresses = await Task.Run(() => System.Net.Dns.GetHostAddresses(host));
            var match = addresses
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => a.ToString())
                .FirstOrDefault(a => local.Contains(a));
            hint = match != null
                ? Localizer.Instance.Format("Web_TlsDnsOk", host, match)
                : Localizer.Instance.Format("Web_TlsDnsMismatch", host,
                    string.Join(", ", addresses.Select(a => a.ToString())));
        }
        catch (Exception)
        {
            hint = Localizer.Instance.Format("Web_TlsDnsFailed", host);
        }

        Dispatcher.UIThread.Post(() =>
        {
            // A settings change may have swapped the host while we resolved.
            if (!_options.Https || !string.Equals(_options.TlsHost, host, StringComparison.OrdinalIgnoreCase))
                return;
            Hint = hint;
        });
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
