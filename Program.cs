using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using GKME.Core;
using GKME.Localization;
using GKMD;
using GKMD.Internal.Usbip;

namespace GKME;

class Program
{
    // Exit codes for the installer's one-shot driver commands. 3010 is
    // ERROR_SUCCESS_REBOOT_REQUIRED, the Windows Installer convention a
    // setup ran process reports when it finished but needs a restart.
    private const int ExitSuccess = 0;
    private const int ExitFailure = 1;
    private const int ExitNotInstalled = 2;
    private const int ExitRebootRequired = 3010;

    [STAThread]
    public static int Main(string[] args)
    {
        // The Windows installer drives the bundled usbip-win2 UDE driver
        // through these two commands: install it during setup, remove it on
        // uninstall. Handle them before any Avalonia initialisation so the
        // process stays headless and exits with a plain status code.
        if (TryRunUsbipMaintenance(args, out int maintenanceExitCode))
            return maintenanceExitCode;

        var version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "?";
        Log.StartupBanner("GKME", version);

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            var ex = e.ExceptionObject as Exception;
            if (ex != null)
            {
                ExceptionLogger.Record(ex, "AppDomain.CurrentDomain.UnhandledException");
            }

            ErrorReporter.Show(
                Localizer.Instance.Get("Error_Title"),
                ErrorReporter.Describe("Error_UnhandledException", ex));

            var lifetime = Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
            lifetime?.Shutdown(-1);

            if (e.IsTerminating)
            {
                Thread.Sleep(Timeout.Infinite);
            }
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            ExceptionLogger.Record(e.Exception, "UnobservedTaskException");
            ErrorReporter.Show(
                Localizer.Instance.Get("Error_Title"),
                ErrorReporter.Describe("Error_UnobservedTask", e.Exception));
            e.SetObserved();

            try
            {
                var lifetime = Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
                if (lifetime != null)
                    lifetime.Shutdown(-1);
            }
            catch { }
        };

        return BuildAvaloniaApp()
            .StartWithClassicDesktopLifetime(args);
    }

    /// <summary>Handles the installer-only <c>--install-usbip</c>,
    /// <c>--uninstall-usbip</c> and <c>--usbip-status</c> switches. Returns
    /// false for a normal launch. The driver work is GKMD's own
    /// install/removal path, so it records what GKME installed and an
    /// uninstall never removes a usbip-win2 package that another program
    /// brought.</summary>
    private static bool TryRunUsbipMaintenance(string[] args, out int exitCode)
    {
        exitCode = ExitSuccess;
        if (!OperatingSystem.IsWindows() || args.Length == 0)
            return false;

        string command = args[0].Trim().ToLowerInvariant();
        if (command != "--install-usbip" && command != "--uninstall-usbip" &&
            command != "--usbip-status")
            return false;

        void Progress(string message) =>
            Log.Info($"usbip maintenance: {message}");

        if (command == "--usbip-status")
        {
            exitCode = UsbipStatusExitCode();
            Log.Info($"usbip maintenance: {command} -> exit {exitCode}");
            return true;
        }

        try
        {
            if (command == "--install-usbip")
                GKContext.InstallUsbipBackend(Progress);
            else
                GKContext.UninstallUsbipBackend(Progress, force: true);

            exitCode = ExitSuccess;
        }
        catch (UsbipRebootRequiredException ex)
        {
            Progress(ex.Message);
            exitCode = ExitRebootRequired;
        }
        catch (Exception ex)
        {
            Log.Error($"usbip maintenance: {command} failed", ex);

            // InstallUsbipBackend reports a pending restart as a plain
            // InvalidOperationException; the status probe is the reliable
            // verdict there.
            exitCode = NeedsReboot() ? ExitRebootRequired : ExitFailure;
        }

        Log.Info($"usbip maintenance: {command} -> exit {exitCode}");
        return true;
    }

    private static bool NeedsReboot()
    {
        try { return GKContext.GetUsbipBackendStatus().NeedsReboot; }
        catch { return false; }
    }

    /// <summary>Read-only probe used by the installer's finished page:
    /// 0 = transport usable, 2 = missing, 3010 = installed but reboot
    /// pending, 1 = the probe itself failed.</summary>
    private static int UsbipStatusExitCode()
    {
        try
        {
            var status = GKContext.GetUsbipBackendStatus();
            if (status.IsAvailable) return ExitSuccess;
            return status.NeedsReboot ? ExitRebootRequired : ExitNotInstalled;
        }
        catch
        {
            return ExitFailure;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();

        if (PlatformInfo.IsLinux)
            builder = builder.With(LinuxFontOptions());

        return builder;
    }

    /// <summary>UI families a Linux desktop is likely to use, in preference
    /// order: KDE and most handhelds use Noto Sans, current GNOME uses
    /// Adwaita Sans / Cantarell, Ubuntu uses Ubuntu Sans, and DejaVu Sans /
    /// Liberation Sans are the fallback present on nearly every desktop
    /// install.</summary>
    private static readonly string[] LinuxUiFontFamilies =
    {
        "Noto Sans",
        "Adwaita Sans",
        "Cantarell",
        "Ubuntu Sans",
        "Ubuntu",
        "Inter",
        "Fira Sans",
        "Lato",
        "Open Sans",
        "DejaVu Sans",
        "Liberation Sans",
    };

    /// <summary>Linux font setup. Avalonia asks Skia for its default typeface;
    /// on Linux the family name can come back empty, in which case Avalonia
    /// takes the first family fontconfig lists. With fonts-noto-cjk installed
    /// that is "Noto Sans CJK …", so English text renders with a CJK font's
    /// Latin glyphs instead of the desktop's UI font. Pick the first preferred
    /// family that fc-list reports as installed and use it as the default,
    /// keeping today's behaviour when none is available.
    ///
    /// Separately, a minimal install (or WSLg) seen through root can have no
    /// CJK font at all, so Chinese would render as missing-glyph boxes. Use
    /// the bundled WQY Micro Hei for CJK codepoints in that case; otherwise
    /// let the system CJK font handle the fallback.</summary>
    private static FontManagerOptions LinuxFontOptions()
    {
        var options = new FontManagerOptions();

        if (TryGetInstalledFontFamilies(out var installed))
        {
            foreach (var family in LinuxUiFontFamilies)
            {
                if (!installed.Contains(family)) continue;

                options.DefaultFamilyName = family;
                Log.Info($"linux fonts: UI family '{family}'");
                break;
            }
        }

        if (!HasSystemCjkFont())
            options.FontFallbacks = CjkFallbacks();

        return options;
    }

    /// <summary>Collects the family names fontconfig knows about (one line
    /// per face, comma-separated aliases). Returns false when fc-list is
    /// missing or fails, which leaves the platform default in place.</summary>
    private static bool TryGetInstalledFontFamilies(out HashSet<string> families)
    {
        families = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var output = RunFcList(3000, ":", "family");
            if (output == null) return false;

            foreach (var line in output.Split('\n'))
            {
                foreach (var name in line.Split(','))
                {
                    var trimmed = name.Trim();
                    if (trimmed.Length > 0) families.Add(trimmed);
                }
            }

            return families.Count > 0;
        }
        catch
        {
            return false;
        }
    }

    private static string? RunFcList(int timeoutMs, params string[] arguments)
    {
        var psi = new ProcessStartInfo("fc-list")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments) psi.ArgumentList.Add(argument);

        using var p = Process.Start(psi);
        if (p == null) return null;

        // Read while the process runs: waiting for exit first can deadlock once
        // fc-list fills the pipe buffer, and the timeout must also cover a
        // hung fontconfig cache rebuild.
        var output = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs))
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            try { p.WaitForExit(1000); } catch { }
            try { output.Wait(1000); } catch { }
            return null;
        }

        return p.ExitCode == 0 ? output.GetAwaiter().GetResult() : null;
    }

    /// <summary>Asks fontconfig whether any font covers Chinese. A missing
    /// <c>fc-list</c> (or a failure) is treated as "no CJK font", which only
    /// means the embedded fallback gets registered — never worse.</summary>
    private static bool HasSystemCjkFont()
    {
        try
        {
            var output = RunFcList(3000, ":lang=zh");
            return output != null && !string.IsNullOrWhiteSpace(output);
        }
        catch
        {
            return false;
        }
    }

    private static FontFallback[] CjkFallbacks() => new[]
    {
        new FontFallback
        {
            FontFamily = new FontFamily(
                "avares://GKME/Assets/Fonts/wqy-microhei.ttf#WenQuanYi Micro Hei"),
            // CJK radicals, kana, unified ideographs (including extension
            // A and compatibility forms), CJK punctuation and fullwidth
            // forms.
            UnicodeRange = UnicodeRange.Parse(
                "U+2E80-9FFF,U+F900-FAFF,U+FE30-FE4F,U+FF00-FFEF,U+20000-2FA1F"),
        },
    };
}
