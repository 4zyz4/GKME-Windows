using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace GKME.Core;

/// <summary>Outcome of one update check.</summary>
public enum UpdateCheckStatus
{
    /// <summary>A newer release exists.</summary>
    Available,

    /// <summary>The remote release is not newer than the running build.</summary>
    UpToDate,

    /// <summary>The request or the response could not be used.</summary>
    Failed,
}

/// <summary>Result of <see cref="UpdateChecker.CheckAsync"/>.</summary>
/// <param name="Status">What the check found.</param>
/// <param name="Version">Normalized version (for example <c>4.11.0</c>) when
/// <see cref="UpdateCheckStatus.Available"/>; otherwise null.</param>
public sealed record UpdateCheckResult(UpdateCheckStatus Status, string? Version = null);

/// <summary>Checks GitHub Releases for a newer GKME build.
///
/// <para>Only <c>/releases/latest</c> is read, so GitHub skips pre-releases
/// and nightly builds are never offered. Automatic checks run at most once
/// every three days; the throttle and the dismissed version live in
/// <see cref="UpdateStateStore"/>.</para></summary>
public static class UpdateChecker
{
    /// <summary>Official website; shared by the About page badge and the
    /// "go to download" action of the update prompt.</summary>
    public const string OfficialWebsiteUrl = "https://gkme.databk.top";

    /// <summary>Latest stable release; unauthenticated requests allow 60
    /// calls per hour, far more than a three-day interval needs.</summary>
    private const string LatestReleaseApi =
        "https://api.github.com/repos/4zyz4/GKME/releases/latest";

    private static readonly TimeSpan CheckInterval = TimeSpan.FromDays(3);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
    private static readonly HttpClient Http = new() { Timeout = RequestTimeout };
    private static readonly object StateGate = new();

    /// <summary>True when a successful check is at least three days old.
    /// The first launch and a clock that moved backwards both check again.</summary>
    public static bool IsCheckDue()
    {
        var last = new UpdateStateStore().Load().LastCheckUtcTicks;
        if (last == 0) return true;

        var elapsed = DateTime.UtcNow.Ticks - last;
        return elapsed >= CheckInterval.Ticks || elapsed < 0;
    }

    /// <summary>Version the user dismissed, or null.</summary>
    public static string? GetIgnoredVersion()
    {
        var version = new UpdateStateStore().Load().IgnoredVersion;
        return string.IsNullOrWhiteSpace(version) ? null : version;
    }

    /// <summary>Stops automatic prompts for <paramref name="version"/>; a
    /// manual check still reports it.</summary>
    public static void IgnoreVersion(string version)
    {
        lock (StateGate)
        {
            var store = new UpdateStateStore();
            var state = store.Load();
            state.IgnoredVersion = version;
            store.Save(state);
        }
    }

    /// <summary>Requests the latest release and compares it with
    /// <paramref name="currentVersion"/>.</summary>
    public static async Task<UpdateCheckResult> CheckAsync(string currentVersion)
    {
        try
        {
            var tag = await FetchLatestTagAsync(currentVersion).ConfigureAwait(false);
            var latest = VersionNumbers(tag);
            if (latest == null)
            {
                Log.Warn($"update check: invalid tag_name '{tag}'");
                return new UpdateCheckResult(UpdateCheckStatus.Failed);
            }

            var current = VersionNumbers(currentVersion);
            if (current == null)
            {
                Log.Warn($"update check: invalid current version '{currentVersion}'");
                return new UpdateCheckResult(UpdateCheckStatus.Failed);
            }

            // A parsed response counts as a check even when no update exists.
            MarkChecked();

            if (CompareVersion(latest, current) <= 0)
            {
                Log.Info("update check: already up to date");
                return new UpdateCheckResult(UpdateCheckStatus.UpToDate);
            }

            var version = string.Join('.', latest);
            Log.Info($"update check: {version} available");
            return new UpdateCheckResult(UpdateCheckStatus.Available, version);
        }
        catch (Exception ex)
        {
            Log.Warn($"update check failed: {ex.Message}");
            return new UpdateCheckResult(UpdateCheckStatus.Failed);
        }
    }

    private static async Task<string> FetchLatestTagAsync(string currentVersion)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApi);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        // The GitHub API rejects requests without a User-Agent.
        request.Headers.UserAgent.ParseAdd($"GKME-Windows/{currentVersion}");

        using var response = await Http.SendAsync(request).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"HTTP {(int)response.StatusCode}");

        using var document = JsonDocument.Parse(body);
        if (!document.RootElement.TryGetProperty("tag_name", out var tag))
            throw new InvalidOperationException("missing tag_name");
        return tag.GetString()?.Trim() ?? "";
    }

    private static void MarkChecked()
    {
        lock (StateGate)
        {
            var store = new UpdateStateStore();
            var state = store.Load();
            state.LastCheckUtcTicks = DateTime.UtcNow.Ticks;
            store.Save(state);
        }
    }

    /// <summary>Extracts the numeric segments from a GitHub tag
    /// (<c>v4.11.0</c>) or a build version (<c>4.11.0-nightly.20261128</c>)
    /// and returns them as <c>[4, 11, 0]</c>; null when unparsable.</summary>
    internal static IReadOnlyList<int>? VersionNumbers(string raw)
    {
        var text = raw.Trim();
        if (text.StartsWith('v') || text.StartsWith('V')) text = text[1..];

        var end = 0;
        while (end < text.Length && (char.IsAsciiDigit(text[end]) || text[end] == '.'))
            end++;

        var core = text[..end].TrimEnd('.');
        if (core.Length == 0) return null;

        var parts = core.Split('.');
        var numbers = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
                return null;
        }
        return numbers;
    }

    /// <summary>Compares two version segments, treating missing segments as
    /// zero; a positive result means <paramref name="a"/> is newer.</summary>
    internal static int CompareVersion(IReadOnlyList<int> a, IReadOnlyList<int> b)
    {
        var size = Math.Max(a.Count, b.Count);
        for (var i = 0; i < size; i++)
        {
            var diff = (i < a.Count ? a[i] : 0) - (i < b.Count ? b[i] : 0);
            if (diff != 0) return diff;
        }
        return 0;
    }
}
