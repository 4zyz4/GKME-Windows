using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GKME.Core.Usb.Aoa;

/// <summary>
/// Binds a phone's USB node to WinUSB through libwdi, the same mechanism Zadig
/// uses. A phone in MTP mode is normally owned by Windows' WPD driver, which
/// libusb cannot open; installing WinUSB on the MTP interface (or on the root
/// composite device when a vendor driver owns that) is what makes AOA work
/// without asking the user to run a separate tool.
///
/// The app already runs elevated on Windows. The generated INF is scoped to
/// one VID/PID (and MI when compositing) and can be removed later with
/// <c>pnputil /delete-driver</c>.
/// </summary>
public static class AoaDriverInstaller
{
    private const int WdiWinUsb = 0;
    private const string Library = "libwdi";

    [StructLayout(LayoutKind.Sequential)]
    private struct WdiDeviceInfo
    {
        public IntPtr next;
        public ushort vid;
        public ushort pid;
        public int is_composite;
        public byte mi;
        public IntPtr desc;
        public IntPtr driver;
        public IntPtr device_id;
        public IntPtr hardware_id;
        public IntPtr compatible_id;
        public IntPtr upper_filter;
        public ulong driver_version;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WdiOptionsCreateList
    {
        public int list_all;
        public int list_hubs;
        public int trim_whitespaces;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WdiOptionsPrepare
    {
        public int driver_type;
        public IntPtr vendor_name;
        public IntPtr device_guid;
        public int disable_cat;
        public int disable_signing;
        public IntPtr cert_subject;
        public int use_wcid_driver;
        public int external_inf;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WdiOptionsInstall
    {
        public IntPtr hWnd;
        public int install_filter_driver;
        public int pending_install_timeout;
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int wdi_prepare_driver(
        ref WdiDeviceInfo deviceInfo, [MarshalAs(UnmanagedType.LPStr)] string path,
        [MarshalAs(UnmanagedType.LPStr)] string infName, ref WdiOptionsPrepare options);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int wdi_install_driver(
        ref WdiDeviceInfo deviceInfo, [MarshalAs(UnmanagedType.LPStr)] string path,
        [MarshalAs(UnmanagedType.LPStr)] string infName, ref WdiOptionsInstall options);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr wdi_strerror(int errorCode);

    public static bool IsSupported =>
        OperatingSystem.IsWindows() &&
        RuntimeInformation.ProcessArchitecture == Architecture.X64 &&
        PlatformInfo.IsElevated;

    // The common no-debugging accessory node, plus 2D01 (accessory + ADB) when
    // the phone exposes an ADB interface. Other PIDs are installed on demand
    // after Windows PnP actually reports them.
    private static readonly HashSet<ushort> EnsuredAccessoryPids = new();
    private static readonly object EnsureLock = new();

    /// <summary>Last installation failure, shown in the dialog and the log.</summary>
    public static string? LastError { get; private set; }

    /// <summary>
    /// Makes sure Windows already has a WinUSB package for the AOA accessory
    /// nodes. Without this, a phone whose MTP interface was already libusb
    /// accessible can switch to accessory mode and become an unbound device
    /// that libusb cannot see at all. Runs once per process; the app is
    /// elevated on Windows.
    /// </summary>
    public static void EnsureAccessoryDrivers(bool includeComposite = false)
    {
        if (!IsSupported) return;
        var pids = includeComposite
            ? new ushort[] { 0x2D00, 0x2D01 }
            : new ushort[] { 0x2D00 };

        var installedAny = false;
        foreach (var pid in pids)
        {
            lock (EnsureLock)
            {
                if (EnsuredAccessoryPids.Contains(pid)) continue;
            }
            if (DriverStoreHas(0x18D1, pid))
            {
                lock (EnsureLock) EnsuredAccessoryPids.Add(pid);
                continue;
            }

            Log.Info($"AOA: preinstalling WinUSB for accessory 18D1:{pid:X4}");
            try
            {
                if (Install(0x18D1, pid, null, "AOA accessory", scanDevices: false))
                {
                    installedAny = true;
                    lock (EnsureLock) EnsuredAccessoryPids.Add(pid);
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"AOA: accessory driver preinstall failed for {pid:X4}: {ex.Message}");
            }
        }
        if (installedAny) ScanDevices();
    }

    /// <summary>
    /// Installs WinUSB for one device node. Accessory nodes are pre-installed
    /// separately by <see cref="EnsureAccessoryDrivers"/> before the AOA START
    /// handshake, so the post-handshake re-enumeration already has a driver.
    /// </summary>
    public static bool Install(ushort vid, ushort pid, int? interfaceNumber, string? product, bool scanDevices = true)
    {
        LastError = null;
        if (!IsSupported)
        {
            LastError = "automatic WinUSB installation is available on elevated Windows x64 only";
            Log.Warn($"AOA: {LastError}");
            return false;
        }

        var deviceId = interfaceNumber is { } mi
            ? $"USB\\VID_{vid:X4}&PID_{pid:X4}&MI_{mi:X2}"
            : $"USB\\VID_{vid:X4}&PID_{pid:X4}";
        var folder = Path.Combine(Path.GetTempPath(), $"gkme_aoa_{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);

        try
        {
            var info = new WdiDeviceInfo
            {
                vid = vid,
                pid = pid,
                is_composite = interfaceNumber.HasValue ? 1 : 0,
                mi = (byte)(interfaceNumber ?? 0),
                desc = Marshal.StringToHGlobalAnsi("GKME AOA USB Device"),
                device_id = Marshal.StringToHGlobalAnsi(deviceId),
                hardware_id = Marshal.StringToHGlobalAnsi(deviceId),
            };
            var prepare = new WdiOptionsPrepare
            {
                driver_type = WdiWinUsb,
                vendor_name = Marshal.StringToHGlobalAnsi("GKME"),
            };
            var install = new WdiOptionsInstall();

            try
            {
                Log.Info($"AOA: preparing WinUSB driver for {deviceId} ({product ?? "unknown"})");
                var prepared = wdi_prepare_driver(ref info, folder, "gkme_aoa.inf", ref prepare);
                if (prepared != 0)
                {
                    LastError = ErrorText(prepared);
                    Log.Warn($"AOA: wdi_prepare_driver failed: {LastError}");
                    return false;
                }

                try
                {
                    Log.Info("AOA: prepared files: " +
                             string.Join(", ", Directory.GetFiles(folder).Select(Path.GetFileName)));
                }
                catch { }

                var infoLocal = info;
                var installLocal = install;
                var installTask = Task.Run(() =>
                    wdi_install_driver(ref infoLocal, folder, "gkme_aoa.inf", ref installLocal));
                if (!installTask.Wait(TimeSpan.FromSeconds(90)))
                {
                    LastError = "driver installer timed out";
                    Log.Warn($"AOA: wdi_install_driver timed out for {deviceId}; trying pnputil");
                    TryPnpUtilInstall(folder, deviceId);
                    return false;
                }

                var installed = installTask.Result;
                if (installed != 0)
                {
                    LastError = $"{ErrorText(installed)} (code {installed})";
                    Log.Warn($"AOA: wdi_install_driver failed for {deviceId}: {LastError}");
                    TryPnpUtilInstall(folder, deviceId);
                    return false;
                }
                Log.Info($"AOA: WinUSB installed for {deviceId}");
                if (scanDevices) ScanDevices();
                return true;
            }
            finally
            {
                Free(info.desc);
                Free(info.driver);
                Free(info.device_id);
                Free(info.hardware_id);
                Free(info.compatible_id);
                Free(info.upper_filter);
                Free(prepare.vendor_name);
                Free(prepare.device_guid);
                Free(prepare.cert_subject);
            }
        }
        catch (DllNotFoundException)
        {
            LastError = "libwdi.dll is missing next to the executable";
            Log.Warn($"AOA: {LastError}; cannot install WinUSB automatically");
            return false;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Log.Warn($"AOA: WinUSB installation failed: {ex.Message}");
            return false;
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch { }
        }
    }

    /// <summary>
    /// Fallback when libwdi's own installer refuses the package. Running
    /// pnputil against the generated INF produces the actual SetupAPI message
    /// in the log (signature policy, bad INF, device busy, ...), which is what
    /// tells us why Windows rejected it.
    /// </summary>
    private static void TryPnpUtilInstall(string folder, string deviceId)
    {
        var inf = Path.Combine(folder, "gkme_aoa.inf");
        if (!File.Exists(inf))
        {
            Log.Warn($"AOA: pnputil fallback skipped, INF not generated for {deviceId}");
            return;
        }

        try
        {
            Log.Info($"AOA: pnputil fallback for {deviceId}: {inf}");
            var psi = new ProcessStartInfo("pnputil.exe", $"/add-driver \"{inf}\" /install")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi);
            if (p == null) return;
            var stdout = p.StandardOutput.ReadToEnd();
            var stderr = p.StandardError.ReadToEnd();
            if (!p.WaitForExit(120000))
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                Log.Warn("AOA: pnputil fallback timed out");
                return;
            }
            Log.Info($"AOA: pnputil exit {p.ExitCode}: {stdout.Trim()} {stderr.Trim()}");
        }
        catch (Exception ex)
        {
            Log.Warn($"AOA: pnputil fallback failed: {ex.Message}");
        }
        finally
        {
            LogSetupApiTail();
        }
    }

    /// <summary>Pulls the AOA/driver-related tail of Windows' setup log into
    /// GKME's log. This is where the real reason (signature policy, bad INF,
    /// device busy, ...) is written when pnputil only prints a generic error.</summary>
    private static void LogSetupApiTail()
    {
        try
        {
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var path = Path.Combine(windows, "INF", "setupapi.dev.log");
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var length = (int)Math.Min(fs.Length, 48 * 1024);
            if (length <= 0) return;
            fs.Seek(-length, SeekOrigin.End);
            var buffer = new byte[length];
            var read = 0;
            while (read < length)
            {
                var n = fs.Read(buffer, read, length - read);
                if (n <= 0) break;
                read += n;
            }
            var text = System.Text.Encoding.UTF8.GetString(buffer, 0, read);
            var lines = text.Split('\n')
                .Where(l => l.Contains("gkme", StringComparison.OrdinalIgnoreCase)
                         || l.Contains("18D1", StringComparison.OrdinalIgnoreCase)
                         || l.Contains("!!!", StringComparison.Ordinal)
                         || l.Contains("error", StringComparison.OrdinalIgnoreCase))
                .TakeLast(30);
            foreach (var line in lines)
                Log.Warn("AOA: setupapi: " + line.Trim());
        }
        catch
        {
            // The log is optional; if it cannot be read, the pnputil output
            // above is still in the log.
        }
    }

    public static void ScanDevices()
    {
        try
        {
            var psi = new ProcessStartInfo("pnputil.exe", "/scan-devices")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi);
            p?.WaitForExit(5000);
        }
        catch { }
    }

    private static bool DriverStoreHas(ushort vid, ushort pid)
    {
        try
        {
            var psi = new ProcessStartInfo("pnputil.exe", "/enum-drivers")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi);
            if (p == null) return false;
            var text = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            var needle = $"VID_{vid:X4}&PID_{pid:X4}";
            return text.Contains(needle, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string ErrorText(int code)
    {
        try
        {
            var ptr = wdi_strerror(code);
            return ptr == IntPtr.Zero ? code.ToString() : Marshal.PtrToStringAnsi(ptr) ?? code.ToString();
        }
        catch
        {
            return code.ToString();
        }
    }

    private static void Free(IntPtr ptr)
    {
        if (ptr != IntPtr.Zero)
        {
            try { Marshal.FreeHGlobal(ptr); } catch { }
        }
    }
}
