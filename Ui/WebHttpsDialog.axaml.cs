using System;
using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using GKME.Core;
using GKME.Localization;
using GKME.Web;

namespace GKME.Ui;

/// <summary>
/// Edits <see cref="WebHttpsSettings"/>: the domain, certificate file and port
/// the embedded web controller is served with.
///
/// <para>Validation happens here (the file must exist, load, carry a private
/// key and match the domain) so a typo never takes the controller down; the
/// restart itself belongs to <see cref="App"/>, which owns the host.</para>
/// </summary>
public partial class WebHttpsDialog : Window
{
    /// <summary>Applies the edited settings. Return an error to keep the
    /// dialog open (the host refused to start), or null when it came up.</summary>
    public event Func<WebHttpsSettings, string?>? Apply;

    public WebHttpsDialog() : this(new WebHttpsSettings())
    {
    }

    public WebHttpsDialog(WebHttpsSettings settings)
    {
        InitializeComponent();

        EnableCheck.IsChecked = settings.Enabled;
        SelfSignedCheck.IsChecked = settings.UseSelfSigned;
        HostBox.Text = settings.HostName;
        CertBox.Text = settings.CertificatePath;
        PasswordBox.Text = settings.CertificatePassword;
        PortBox.Text = settings.Port.ToString();

        EnableCheck.IsCheckedChanged += (_, _) => UpdateEnabledState();
        SelfSignedCheck.IsCheckedChanged += (_, _) => UpdateEnabledState();
        CancelButton.Click += (_, _) => Close();
        ApplyButton.Click += (_, _) => OnApply();
        BrowseButton.Click += async (_, _) => await BrowseAsync();
        UpdateEnabledState();
    }

    private void UpdateEnabledState()
    {
        var enabled = EnableCheck.IsChecked == true;
        var custom = enabled && SelfSignedCheck.IsChecked != true;
        CustomCertPanel.IsEnabled = custom;
        BrowseButton.IsEnabled = custom;
    }

    private async System.Threading.Tasks.Task BrowseAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Localizer.Instance.Get("Web_HttpsCert"),
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("PKCS#12") { Patterns = new[] { "*.pfx", "*.p12" } },
                FilePickerFileTypes.All,
            },
        });

        if (files.Count == 0) return;
        var path = files[0].TryGetLocalPath();
        if (!string.IsNullOrEmpty(path)) CertBox.Text = path;
    }

    private void OnApply()
    {
        var port = int.TryParse((PortBox.Text ?? "").Trim(), out var parsed) ? parsed : -1;
        var next = new WebHttpsSettings
        {
            Enabled = EnableCheck.IsChecked == true,
            UseSelfSigned = SelfSignedCheck.IsChecked != false,
            HostName = (HostBox.Text ?? "").Trim(),
            CertificatePath = (CertBox.Text ?? "").Trim(),
            CertificatePassword = PasswordBox.Text ?? "",
            Port = port,
        };

        var error = Validate(next);
        if (error != null)
        {
            SetStatus(error);
            return;
        }

        var applied = Apply?.Invoke(next);
        if (applied != null)
        {
            SetStatus(applied);
            return;
        }

        Close();
    }

    /// <summary>Checks everything the TLS host needs before the listener is
    /// restarted. Returns null when the settings are usable.</summary>
    private static string? Validate(WebHttpsSettings settings)
    {
        if (settings.Port is < 1 or > 65535)
            return Localizer.Instance.Get("Web_TlsPortInvalid");
        if (!settings.Enabled)
            return null;

        // The generated certificate needs no input: every local IPv4 is an IP
        // SAN and the warning page is expected.
        if (settings.UseSelfSigned)
            return null;

        if (string.IsNullOrWhiteSpace(settings.HostName))
            return Localizer.Instance.Get("Web_TlsHostRequired");
        if (settings.HostName.Contains("://", StringComparison.Ordinal)
            || settings.HostName.Contains('/')
            || settings.HostName.Contains(':')
            || settings.HostName.Contains(' '))
            return Localizer.Instance.Get("Web_TlsHostInvalid");

        if (string.IsNullOrWhiteSpace(settings.CertificatePath))
            return Localizer.Instance.Get("Web_TlsCertPathRequired");
        if (!File.Exists(settings.CertificatePath))
            return Localizer.Instance.Format("Web_TlsCertMissing", settings.CertificatePath);

        try
        {
            var material = WebTls.Load(settings.CertificatePath, settings.CertificatePassword);
            if (!material.Leaf.HasPrivateKey)
                return Localizer.Instance.Get("Web_TlsNoPrivateKey");

            var notAfter = material.Leaf.NotAfter.ToLocalTime();
            if (notAfter <= DateTime.Now)
                return Localizer.Instance.Format("Web_TlsExpired", notAfter.ToString("yyyy-MM-dd"));

            if (!material.Leaf.MatchesHostname(settings.HostName))
                return Localizer.Instance.Format("Web_TlsHostMismatch", settings.HostName);
        }
        catch (Exception ex)
        {
            return Localizer.Instance.Format("Web_TlsLoadFailed", ex.Message);
        }

        return null;
    }

    private void SetStatus(string text) => StatusText.Text = text;
}
