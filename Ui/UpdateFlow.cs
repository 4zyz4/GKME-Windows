using System;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Controls;
using GKME.Core;
using GKME.Localization;

namespace GKME.Ui;

/// <summary>Turns update-check results into the prompts shared by the
/// startup check and the About page button.</summary>
internal static class UpdateFlow
{
    /// <summary>Version shown in prompts and compared with GitHub.</summary>
    public static string CurrentVersion =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>Runs the silent startup check when the throttle allows it.
    /// Only a genuinely new, not-yet-dismissed version opens a window.</summary>
    public static async Task RunStartupCheckAsync(Window owner)
    {
        try
        {
            if (!UpdateChecker.IsCheckDue()) return;

            var result = await UpdateChecker.CheckAsync(CurrentVersion);
            if (result.Status != UpdateCheckStatus.Available || result.Version == null) return;
            if (UpdateChecker.GetIgnoredVersion() == result.Version) return;
            if (!owner.IsVisible) return;

            await PresentAvailableAsync(owner, result.Version);
        }
        catch (Exception ex)
        {
            Log.Warn($"startup update check failed: {ex.Message}");
        }
    }

    /// <summary>Shows the update prompt. Closing it dismisses that version
    /// for automatic checks; choosing the website opens the download page.</summary>
    public static async Task PresentAvailableAsync(Window owner, string version)
    {
        var download = await UpdateAvailableDialog.ShowAsync(owner, version, CurrentVersion);
        if (download)
        {
            if (!ExternalLink.TryOpen(UpdateChecker.OfficialWebsiteUrl))
            {
                await MessageWindow.ShowAsync(
                    owner,
                    Localizer.Instance.Get("About_Title"),
                    Localizer.Instance.Get("About_UnableToOpenLink"));
            }
            return;
        }

        UpdateChecker.IgnoreVersion(version);
    }
}
