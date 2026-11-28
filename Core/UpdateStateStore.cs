using System;
using System.IO;
using System.Text.Json;
using GKME;

namespace GKME.Core;

/// <summary>Throttling state for update checks, kept separately from
/// <see cref="AppSettings"/> so a background check can record its result
/// without touching the user's preferences.</summary>
public sealed class UpdateState
{
    /// <summary>UTC ticks of the last successful check; 0 means never.</summary>
    public long LastCheckUtcTicks { get; set; }

    /// <summary>Version the user dismissed; it is not offered automatically
    /// again, while a manual check still reports it.</summary>
    public string IgnoredVersion { get; set; } = string.Empty;
}

/// <summary>Loads and saves <see cref="UpdateState"/> next to the settings
/// file. Failures are ignored: update checking must never keep GKME from
/// starting or connecting a device.</summary>
public sealed class UpdateStateStore
{
    private readonly string _filePath;

    public UpdateStateStore(string? filePath = null)
    {
        _filePath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GKME", "update.json");
    }

    public UpdateState Load()
    {
        try
        {
            if (!File.Exists(_filePath)) return new UpdateState();
            var json = File.ReadAllText(_filePath);
            return JsonSerializer.Deserialize(json, AppJsonContext.Default.UpdateState) ?? new UpdateState();
        }
        catch
        {
            return new UpdateState();
        }
    }

    public void Save(UpdateState state)
    {
        try
        {
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(state, AppJsonContext.Default.UpdateState);
            File.WriteAllText(_filePath, json);
        }
        catch { }
    }
}
