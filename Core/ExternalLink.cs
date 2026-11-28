using System;
using System.Diagnostics;

namespace GKME.Core;

/// <summary>Opens links in the user's default browser.</summary>
public static class ExternalLink
{
    /// <summary>Returns false when no browser could be started; callers turn
    /// that into a localized message instead of crashing.</summary>
    public static bool TryOpen(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"could not open {url}: {ex.Message}");
            return false;
        }
    }
}
