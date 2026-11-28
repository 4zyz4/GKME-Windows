using System.Threading.Tasks;
using Avalonia.Controls;
using GKME.Localization;

namespace GKME.Ui;

/// <summary>Shows the newest release and offers the official download page.
/// Closing the dialog means "do not remind me about this version again".</summary>
public partial class UpdateAvailableDialog : Window
{
    /// <summary>True when the user chose <em>Go to website</em>.</summary>
    public bool DownloadRequested { get; private set; }

    public UpdateAvailableDialog() : this("", "")
    {
    }

    public UpdateAvailableDialog(string version, string currentVersion)
    {
        InitializeComponent();
        MessageTextBlock.Text = Localizer.Instance.Format(
            "Update_AvailableMessage", version, currentVersion);

        CloseButton.Click += (_, _) => Close();
        DownloadButton.Click += (_, _) =>
        {
            DownloadRequested = true;
            Close();
        };
    }

    /// <summary>Returns true when the user wants to open the download page.</summary>
    public static async Task<bool> ShowAsync(Window owner, string version, string currentVersion)
    {
        var dialog = new UpdateAvailableDialog(version, currentVersion);
        await dialog.ShowDialog(owner);
        return dialog.DownloadRequested;
    }
}
