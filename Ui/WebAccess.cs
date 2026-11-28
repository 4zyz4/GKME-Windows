using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Media.Imaging;
using GKME.Core;
using GKME.Localization;
using GKME.Web;

namespace GKME.Ui;

/// <summary>How the embedded web controller is reachable right now. Warnings are
/// already localized.</summary>
public sealed record WebAccessOptions(
    bool Running,
    bool Https,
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
    private WebAccessOptions _options = new(false, false, StaticHost.HttpPort, null, Array.Empty<string>());
    private LanInterfaceInfo? _selected;
    private string _url = "";
    private string _host = "";
    private string _status = "";
    private string _warning = "";
    private Bitmap? _qrCode;

    public ObservableCollection<LanInterfaceInfo> Interfaces { get; } = new();

    /// <summary>Selected interface; drives the advertised URL and QR code.</summary>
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

    /// <summary>Non-fatal certificate problems plus the self-signed hint.</summary>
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
    public bool HasWarning => !string.IsNullOrEmpty(_warning);

    /// <summary>True when the controller is served over TLS.</summary>
    public bool IsHttps => _options.Https;

    /// <summary>True when the controller is served over plain HTTP.</summary>
    public bool IsHttp => _options.Running && !_options.Https;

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

        var address = _selected?.Address;
        if (string.IsNullOrEmpty(address))
        {
            Clear();
            return;
        }

        var scheme = _options.Https ? "https" : "http";
        var url = $"{scheme}://{address}:{_options.Port}/";
        Url = url;
        Host = $"{scheme}://{address}:{_options.Port}";
        try { QrCode = QrCodeImage.Render(url); }
        catch { QrCode = null; }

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
        Warning = "";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
