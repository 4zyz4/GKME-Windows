using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GKME.Core.Usb.Aoa;

/// <summary>One USB node that can become (or already is) an AOA accessory.</summary>
public sealed record AoaDeviceSnapshot(
    string PortKey,
    ushort VendorId,
    ushort ProductId,
    bool IsAccessory,
    string? Product,
    string? Serial,
    int? MtpInterface,
    bool HasAdbInterface,
    byte Address = 0);

/// <summary>The phone reports a driver it cannot be opened through (usually a
/// vendor MTP composite driver instead of WinUSB).</summary>
public sealed class AoaDriverRequiredException : Exception
{
    public ushort VendorId { get; }
    public ushort ProductId { get; }
    public int? InterfaceNumber { get; }
    public string? Product { get; }

    public AoaDriverRequiredException(ushort vid, ushort pid, int? mi, string? product, string message)
        : base(message)
    {
        VendorId = vid;
        ProductId = pid;
        InterfaceNumber = mi;
        Product = product;
    }
}

public sealed class AoaException : Exception
{
    public AoaException(string message) : base(message) { }
}

/// <summary>
/// Host side of Android Open Accessory 2.0.
///
/// Discovery is protocol based, not VID-list based: any USB device exposing an
/// MTP interface (class 6/1/1 or vendor FF/FF/00) is offered as an AOA
/// candidate, while a device already in accessory mode (Google 18D1:2D00…
/// 2D05) is offered directly. Opening a candidate sends GET_PROTOCOL(51) →
/// SEND_STRING(52) → START(53); the phone re-enumerates as an accessory and the
/// bulk IN/OUT pair is handed to <see cref="AoaConnection"/>.
///
/// The same physical USB port keeps the same <see cref="AoaDeviceSnapshot.PortKey"/>
/// across that re-enumeration, so the device card and the session survive the
/// switch.
/// </summary>
public sealed class AoaManager : IDisposable
{
    private static readonly HashSet<ushort> AccessoryPids = new()
    {
        0x2D00, 0x2D01, 0x2D02, 0x2D03, 0x2D04, 0x2D05,
    };

    private readonly object _usbLock = new();
    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
    private IntPtr _context;
    private int _initialized;
    private bool _initFailed;
    private bool _disposed;

    public bool Available
    {
        get
        {
            EnsureInitialized();
            return _context != IntPtr.Zero;
        }
    }

    public string? LastError { get; private set; }

    private void EnsureInitialized()
    {
        if (Volatile.Read(ref _initialized) != 0 || _initFailed || _disposed) return;
        lock (_usbLock)
        {
            if (_initialized != 0 || _initFailed) return;
            try
            {
                var result = LibUsb.libusb_init(out var ctx);
                if (result == LibUsb.Success && ctx != IntPtr.Zero)
                {
                    _context = ctx;
                    Volatile.Write(ref _initialized, 1);
                    Log.Info("AOA: libusb initialized");
                }
                else
                {
                    _initFailed = true;
                    LastError = $"libusb_init failed: {LibUsb.ErrorName(result)}";
                    Log.Warn($"AOA: {LastError}");
                }
            }
            catch (DllNotFoundException)
            {
                _initFailed = true;
                LastError = OperatingSystem.IsWindows()
                    ? "libusb-1.0.dll not found next to the executable"
                    : "libusb-1.0.so.0 not found (install libusb-1.0-0 or use the AppImage)";
                Log.Warn($"AOA: {LastError}");
            }
            catch (Exception ex)
            {
                _initFailed = true;
                LastError = ex.Message;
                Log.Warn($"AOA: libusb init failed: {ex.Message}");
            }
        }
    }

    /// <summary>Enumerates USB devices without opening them. Safe to call from
    /// the discovery thread while a connection is being opened.</summary>
    public IReadOnlyList<AoaDeviceSnapshot> Scan()
    {
        EnsureInitialized();
        var result = new List<AoaDeviceSnapshot>();
        if (_context == IntPtr.Zero) return result;

        lock (_usbLock)
        {
            IntPtr list = IntPtr.Zero;
            try
            {
                var count = LibUsb.libusb_get_device_list(_context, out list);
                if (count < 0) return result;

                for (int i = 0; i < count; i++)
                {
                    var device = Marshal.ReadIntPtr(list, i * IntPtr.Size);
                    if (device == IntPtr.Zero) continue;
                    if (LibUsb.libusb_get_device_descriptor(device, out var desc) != LibUsb.Success) continue;

                    // Root hubs, mass storage, printers, serial and video
                    // devices never carry a phone. Composite phones use class
                    // 0x00 or 0xEF, so they still pass.
                    if (desc.idVendor == 0x1D6B) continue;
                    if (desc.bDeviceClass is 0x09 or 0x08 or 0x07 or 0x02 or 0x0E) continue;

                    var isAccessory = desc.idVendor == 0x18D1 && AccessoryPids.Contains(desc.idProduct);
                    var interfaces = ReadInterfaces(device);
                    int? mtp = null;
                    var adb = false;
                    foreach (var iface in interfaces)
                    {
                        if (iface.Class == 0x06 && iface.SubClass == 0x01 && iface.Protocol == 0x01)
                            mtp ??= iface.Number;
                        else if (iface.Class == 0xFF && iface.SubClass == 0xFF && iface.Protocol == 0x00)
                            mtp ??= iface.Number;
                        if (iface.Class == 0xFF && iface.SubClass == 0x42 && iface.Protocol == 0x01)
                            adb = true;
                    }

                    // An ADB-only node (no MTP interface) is still a valid
                    // AOA target: the AOA control request goes to EP0, not to
                    // the MTP interface. This is what makes a phone with USB
                    // debugging on usable over AOA as 2D01 (accessory + ADB).
                    if (!isAccessory && mtp == null && !adb) continue;

                    var portKey = PortKey(device);
                    if (string.IsNullOrEmpty(portKey)) continue;

                    string? product = null, serial = null;
                    if (isAccessory)
                    {
                        // Never open a live accessory just to read strings: the
                        // streaming link already owns it, and the accessory's
                        // product is our own model name anyway. Use the name
                        // cached from the pre-switch MTP node.
                        _names.TryGetValue(portKey, out product);
                    }
                    else if (_names.TryGetValue(portKey, out var cachedName))
                    {
                        product = cachedName;
                    }
                    else if (TryOpen(device, out var handle))
                    {
                        try
                        {
                            if (desc.iProduct != 0)
                                product = ReadString(handle, desc.iProduct);
                            if (desc.iSerialNumber != 0)
                                serial = ReadString(handle, desc.iSerialNumber);
                        }
                        finally
                        {
                            LibUsb.libusb_close(handle);
                        }
                        if (!string.IsNullOrWhiteSpace(product))
                            _names[portKey] = product!;
                    }

                    result.Add(new AoaDeviceSnapshot(
                        portKey,
                        desc.idVendor,
                        desc.idProduct,
                        isAccessory,
                        product,
                        serial,
                        mtp,
                        adb,
                        LibUsb.libusb_get_device_address(device)));
                }
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
            finally
            {
                if (list != IntPtr.Zero) LibUsb.libusb_free_device_list(list, 1);
            }
        }

        return result;
    }

    /// <summary>
    /// Opens <paramref name="requested"/> as an accessory, switching a phone
    /// out of MTP mode first when necessary. Throws
    /// <see cref="AoaDriverRequiredException"/> when libusb cannot open the
    /// phone node (Windows: no WinUSB driver; Linux: missing permission or
    /// interface held elsewhere), and <see cref="AoaException"/> for protocol
    /// failures.
    /// </summary>
    public AoaConnection Open(AoaDeviceSnapshot requested, CancellationToken cancellationToken = default)
    {
        EnsureInitialized();
        if (_context == IntPtr.Zero)
            throw new AoaException(LastError ?? "libusb unavailable");

        if (requested.IsAccessory)
            return OpenAccessory(requested.PortKey);

        AoaDeviceSnapshot? current = null;
        for (int i = 0; i < 10; i++)
        {
            current = Find(requested.PortKey);
            if (current != null) break;
            Thread.Sleep(200);
        }
        if (current == null)
        {
            Log.Warn($"AOA: no USB device on port {requested.PortKey} after stopping adb");
            throw new AoaException("USB device disappeared before the AOA handshake");
        }

        if (current.IsAccessory)
            return OpenAccessory(current.PortKey);

        var sourceAddress = current.Address;

        // Windows needs a driver ready for the accessory node before the phone
        // re-enumerates; otherwise the device exists but libusb never sees it.
        // Installing it up front (elevated, once per process) is what makes the
        // first AOA connection deterministic.
        try { AoaDriverInstaller.EnsureAccessoryDrivers(includeComposite: current.HasAdbInterface); }
        catch (Exception ex) { Log.Warn($"AOA: accessory driver preinstall failed: {ex.Message}"); }

        var before = Scan()
            .Where(s => s.IsAccessory)
            .Select(s => s.PortKey)
            .ToHashSet(StringComparer.Ordinal);

        SendHandshake(current);

        // The phone disconnects and re-enumerates as 18D1:2Dxx. Normally the
        // physical-port key is unchanged; if Windows gives the accessory a
        // different key, accept a genuinely new accessory node as a fallback.
        var deadline = Stopwatch.StartNew();
        var lastSeen = "";
        while (deadline.Elapsed < TimeSpan.FromSeconds(15))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshots = Scan();
            var accessory = snapshots.FirstOrDefault(s =>
                s.IsAccessory && string.Equals(s.PortKey, requested.PortKey, StringComparison.Ordinal));
            if (accessory == null)
            {
                // Some OEMs use their own accessory VID/PID instead of Google
                // 18D1:2Dxx. A different device address on the same physical
                // port is the unambiguous sign that the phone re-enumerated.
                var reenumerated = sourceAddress != 0
                    ? snapshots.FirstOrDefault(s =>
                        string.Equals(s.PortKey, requested.PortKey, StringComparison.Ordinal) &&
                        s.Address != 0 && s.Address != sourceAddress)
                    : null;
                if (reenumerated != null)
                {
                    Log.Warn($"AOA: phone re-enumerated as {reenumerated.VendorId:X4}:{reenumerated.ProductId:X4} " +
                             $"on port {reenumerated.PortKey}; opening as accessory");
                    return OpenAccessory(reenumerated.PortKey, allowAnyVid: true);
                }

                var fresh = snapshots
                    .Where(s => s.IsAccessory && !before.Contains(s.PortKey))
                    .OrderBy(s => s.PortKey, StringComparer.Ordinal)
                    .ToList();
                if (fresh.Count > 0)
                {
                    accessory = fresh[0];
                    Log.Warn($"AOA: accessory appeared on port {accessory.PortKey} " +
                             $"(source was {requested.PortKey}); using it");
                }
            }
            if (accessory != null)
                return OpenAccessory(accessory.PortKey);

            lastSeen = string.Join(", ", snapshots.Select(s =>
                $"{s.PortKey}:{s.VendorId:X4}:{s.ProductId:X4}{(s.IsAccessory ? ":AOA" : "")}"));
            Thread.Sleep(250);
        }

        Log.Warn($"AOA: no accessory after START; USB devices seen: {lastSeen}");
        if (AoaDriverInstaller.IsSupported && TryFindPnpAccessory(out var pnpPid))
            throw new AoaDriverRequiredException(0x18D1, pnpPid, null, null,
                "Windows enumerates an AOA accessory but libusb cannot see it (driver missing)");
        throw new AoaException("phone did not re-enumerate as an AOA accessory");
    }

    /// <summary>
    /// Falls back to Windows PnP when libusb cannot see the accessory at all
    /// (an unbound device node). Returns the accessory product id so the UI can
    /// install WinUSB for the exact node.
    /// </summary>
    private static bool TryFindPnpAccessory(out ushort pid)
    {
        pid = 0;
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("pnputil.exe", "/enum-devices /connected")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = System.Diagnostics.Process.Start(psi);
            if (p == null) return false;
            var text = p.StandardOutput.ReadToEnd();
            p.WaitForExit(4000);
            var match = System.Text.RegularExpressions.Regex.Match(
                text, @"VID_18D1&PID_(2D0[0-9])", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!match.Success) return false;
            pid = Convert.ToUInt16(match.Groups[1].Value, 16);
            return pid != 0;
        }
        catch
        {
            return false;
        }
    }

    private AoaDeviceSnapshot? Find(string portKey)
    {
        AoaDeviceSnapshot? first = null;
        foreach (var snapshot in Scan())
        {
            if (!string.Equals(snapshot.PortKey, portKey, StringComparison.Ordinal)) continue;
            if (snapshot.IsAccessory) return snapshot;
            first ??= snapshot;
        }
        return first;
    }

    private AoaConnection OpenAccessory(string portKey, bool allowAnyVid = false)
    {
        lock (_usbLock)
        {
            IntPtr list = IntPtr.Zero;
            try
            {
                var count = LibUsb.libusb_get_device_list(_context, out list);
                if (count < 0) throw new AoaException($"USB enumeration failed: {LibUsb.ErrorName((int)count)}");

                AoaDriverRequiredException? driverError = null;
                Exception? lastError = null;
                var matched = false;

                for (int i = 0; i < count; i++)
                {
                    var device = Marshal.ReadIntPtr(list, i * IntPtr.Size);
                    if (device == IntPtr.Zero) continue;
                    if (!string.Equals(PortKey(device), portKey, StringComparison.Ordinal)) continue;
                    if (LibUsb.libusb_get_device_descriptor(device, out var desc) != LibUsb.Success) continue;
                    var isGoogleAccessory = desc.idVendor == 0x18D1 && AccessoryPids.Contains(desc.idProduct);
                    if (!isGoogleAccessory && !allowAnyVid) continue;
                    matched = true;

                    var open = LibUsb.libusb_open(device, out var handle);
                    for (int retry = 0; IsOpenBlocked(open) && retry < 5; retry++)
                    {
                        Thread.Sleep(200);
                        open = LibUsb.libusb_open(device, out handle);
                    }
                    if (open != LibUsb.Success)
                    {
                        if (IsOpenBlocked(open))
                            driverError ??= new AoaDriverRequiredException(desc.idVendor, desc.idProduct, null, null,
                                $"AOA accessory cannot be opened: {LibUsb.ErrorName(open)}");
                        else
                            lastError ??= new AoaException($"libusb_open failed: {LibUsb.ErrorName(open)}");
                        continue;
                    }

                    try
                    {
                        // Linux: let libusb detach any kernel driver bound to
                        // the interface before claiming it (and restore it on
                        // release). Windows needs no equivalent; WinUSB is
                        // installed up front instead.
                        PrepareHandleForLinux(handle);
                        if (OperatingSystem.IsWindows())
                            LibUsb.libusb_set_configuration(handle, 1);
                        var endpoints = DiscoverEndpoints(device, requireAoaInterface: isGoogleAccessory);
                        if (endpoints == null)
                        {
                            var ifaces = ReadInterfaces(device);
                            Log.Warn("AOA: accessory has no AOA bulk pair; interfaces: " +
                                     string.Join(", ", ifaces.Select(i =>
                                         $"#{i.Number} {i.Class:X2}/{i.SubClass:X2}/{i.Protocol:X2}")));
                            lastError ??= new AoaException("AOA accessory has no bulk IN/OUT pair");
                            LibUsb.libusb_close(handle);
                            continue;
                        }

                        var ep = endpoints.Value;
                        var claim = ClaimInterface(handle, ep.InterfaceNumber);
                        if (claim != LibUsb.Success)
                        {
                            var claimMessage = $"claim interface {ep.InterfaceNumber} failed: {LibUsb.ErrorName(claim)}";
                            if (OperatingSystem.IsLinux() && claim == LibUsb.ErrorBusy)
                                claimMessage += " (another process still holds the accessory interface)";
                            lastError ??= new AoaException(claimMessage);
                            LibUsb.libusb_close(handle);
                            continue;
                        }

                        Log.Info($"AOA: opening accessory {desc.idVendor:X4}:{desc.idProduct:X4} " +
                                 $"interface {ep.InterfaceNumber} IN=0x{ep.BulkIn:X2} OUT=0x{ep.BulkOut:X2}");
                        return new AoaConnection(handle, ep.InterfaceNumber, ep.BulkIn, ep.BulkOut,
                            () => LibUsb.libusb_release_interface(handle, ep.InterfaceNumber));
                    }
                    catch
                    {
                        LibUsb.libusb_close(handle);
                        throw;
                    }
                }

                if (driverError != null) throw driverError;
                if (lastError != null) throw lastError;
                throw new AoaException(matched
                    ? "AOA accessory could not be opened on this USB port"
                    : "AOA accessory not found on the expected USB port");
            }
            finally
            {
                if (list != IntPtr.Zero) LibUsb.libusb_free_device_list(list, 1);
            }
        }
    }

    private void SendHandshake(AoaDeviceSnapshot snapshot)
    {
        lock (_usbLock)
        {
            IntPtr list = IntPtr.Zero;
            try
            {
                var count = LibUsb.libusb_get_device_list(_context, out list);
                if (count < 0) throw new AoaException("USB enumeration failed");

                AoaDriverRequiredException? driverError = null;
                Exception? lastError = null;
                var matched = false;

                // A composite phone can expose several WinUSB nodes with the
                // same physical port path. Try every node at that port: only
                // the one whose interface accepts the AOA control requests is
                // the right target.
                for (int i = 0; i < count; i++)
                {
                    var device = Marshal.ReadIntPtr(list, i * IntPtr.Size);
                    if (device == IntPtr.Zero) continue;
                    if (!string.Equals(PortKey(device), snapshot.PortKey, StringComparison.Ordinal)) continue;
                    matched = true;

                    var open = LibUsb.libusb_open(device, out var handle);
                    // adb's handles can be released a moment after kill-server;
                    // retry ACCESS/BUSY briefly before asking for a driver install.
                    for (int retry = 0; IsOpenBlocked(open) && retry < 5; retry++)
                    {
                        Thread.Sleep(200);
                        open = LibUsb.libusb_open(device, out handle);
                    }
                    if (open != LibUsb.Success)
                    {
                        if (IsOpenBlocked(open))
                        {
                            // Windows: ACCESS is a UAC/busy boundary: WinUSB on
                            // the MTP interface is enough. NOT_SUPPORTED means a
                            // vendor composite driver owns the root node, so the
                            // root itself must be rebound (NEXPAD's distinction).
                            // Linux: ACCESS means /dev/bus/usb is not accessible
                            // to this process (GKME is normally root) or another
                            // process still holds the device.
                            var targetMi = open == LibUsb.ErrorAccess ? snapshot.MtpInterface : null;
                            var message = OperatingSystem.IsLinux()
                                ? $"cannot open USB device: {LibUsb.ErrorName(open)} (run as root or stop other tools holding the phone)"
                                : $"USB device cannot be opened by libusb: {LibUsb.ErrorName(open)}";
                            driverError ??= new AoaDriverRequiredException(snapshot.VendorId, snapshot.ProductId,
                                targetMi, snapshot.Product, message);
                        }
                        else
                        {
                            lastError ??= new AoaException($"libusb_open failed: {LibUsb.ErrorName(open)}");
                        }
                        continue;
                    }

                    var claimed = -1;
                    try
                    {
                        PrepareHandleForLinux(handle);
                        claimed = ClaimAnyInterface(handle, snapshot.MtpInterface);
                        if (claimed < 0)
                        {
                            // On Linux the AOA GET_PROTOCOL/SEND_STRING/START
                            // requests are vendor control transfers on EP0 and
                            // do not need an interface claim at all. That lets
                            // the handshake go through while a desktop MTP
                            // daemon or a kernel driver still holds an
                            // interface. On Windows the claim is required.
                            if (!OperatingSystem.IsLinux())
                            {
                                lastError ??= new AoaException("no claimable USB interface");
                                continue;
                            }
                            Log.Info("AOA: no claimable interface; sending handshake on the control endpoint");
                        }
                        Log.Info($"AOA: handshake on {snapshot.VendorId:X4}:{snapshot.ProductId:X4} " +
                                 (claimed >= 0 ? $"interface {claimed}" : "EP0 only"));
                        SendAoaIdentification(handle, snapshot);
                        return;
                    }
                    catch (AoaDriverRequiredException ex)
                    {
                        driverError ??= ex;
                    }
                    catch (AoaException ex)
                    {
                        lastError ??= ex;
                    }
                    finally
                    {
                        if (claimed >= 0) LibUsb.libusb_release_interface(handle, claimed);
                        LibUsb.libusb_close(handle);
                    }
                }

                if (driverError != null) throw driverError;
                if (lastError != null) throw lastError;
                throw new AoaException(matched
                    ? "AOA handshake failed on every interface of this USB port"
                    : "USB device disappeared before the AOA handshake");
            }
            finally
            {
                if (list != IntPtr.Zero) LibUsb.libusb_free_device_list(list, 1);
            }
        }
    }

    private static bool IsOpenBlocked(int error) =>
        error == LibUsb.ErrorAccess ||
        error == LibUsb.ErrorNotSupported ||
        error == LibUsb.ErrorBusy;

    /// <summary>
    /// On Linux, arm libusb's automatic kernel-driver detach for this handle.
    /// Claiming an interface then detaches its kernel driver (for example a
    /// serial or network-sharing function of a composite phone) and releasing
    /// it puts the driver back. Ignored on Windows and older libusb builds.
    /// </summary>
    private static void PrepareHandleForLinux(IntPtr handle)
    {
        if (!OperatingSystem.IsLinux()) return;
        try
        {
            var result = LibUsb.libusb_set_auto_detach_kernel_driver(handle, 1);
            if (result != LibUsb.Success && result != LibUsb.ErrorNotSupported)
                Log.Warn($"AOA: libusb_set_auto_detach_kernel_driver failed: {LibUsb.ErrorName(result)}");
        }
        catch (EntryPointNotFoundException)
        {
            // Very old libusb; ClaimInterface still tries an explicit detach.
        }
    }

    /// <summary>
    /// Claims one interface, retrying briefly on BUSY. On Linux the first BUSY
    /// also triggers an explicit kernel-driver detach as a fallback for libusb
    /// versions without auto-detach support.
    /// </summary>
    private static int ClaimInterface(IntPtr handle, int interfaceNumber)
    {
        int result = LibUsb.ErrorBusy;
        for (int attempt = 0; attempt < 6; attempt++)
        {
            result = LibUsb.libusb_claim_interface(handle, interfaceNumber);
            if (result == LibUsb.Success) return result;
            if (result != LibUsb.ErrorBusy) break;

            if (attempt == 0 && OperatingSystem.IsLinux())
            {
                try { LibUsb.libusb_detach_kernel_driver(handle, interfaceNumber); }
                catch (EntryPointNotFoundException) { }
            }
            Thread.Sleep(100);
        }
        return result;
    }

    private static int ClaimAnyInterface(IntPtr handle, int? preferred)
    {
        if (preferred is { } mi && ClaimInterface(handle, mi) == LibUsb.Success)
            return mi;
        for (int i = 0; i < 8; i++)
            if (ClaimInterface(handle, i) == LibUsb.Success)
                return i;
        return -1;
    }

    private static void SendAoaIdentification(IntPtr handle, AoaDeviceSnapshot snapshot)
    {
        var protocol = new byte[2];
        var get = LibUsb.libusb_control_transfer(
            handle, LibUsb.RequestTypeVendorIn, 51, 0, 0, protocol, 2, 1500);
        if (get < 0)
            throw new AoaDriverRequiredException(snapshot.VendorId, snapshot.ProductId,
                snapshot.MtpInterface, snapshot.Product,
                $"GET_PROTOCOL(51) failed: {LibUsb.ErrorName(get)}");

        var version = (ushort)(protocol[0] | (protocol[1] << 8));
        if (version == 0)
            throw new AoaException("phone does not support AOA (protocol version 0)");

        var host = string.IsNullOrWhiteSpace(Environment.MachineName) ? "GKME PC" : Environment.MachineName;
        var strings = new[]
        {
            "GKME",             // manufacturer — must match accessory_filter.xml
            "GKME Controller",  // model
            host,               // description (shown on the phone)
            "1.0",              // version
            "",                 // URI (empty avoids the "no app" chooser)
            "gkme-aoa",         // serial
        };

        for (int index = 0; index < strings.Length; index++)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(strings[index]);
            var data = new byte[bytes.Length + 1];
            Buffer.BlockCopy(bytes, 0, data, 0, bytes.Length);
            var sent = LibUsb.libusb_control_transfer(
                handle, LibUsb.RequestTypeVendorOut, 52, 0, (ushort)index, data, (ushort)data.Length, 1500);
            if (sent < 0)
                throw new AoaException($"SEND_STRING(52) index {index} failed: {LibUsb.ErrorName(sent)}");
        }

        var start = LibUsb.libusb_control_transfer(
            handle, LibUsb.RequestTypeVendorOut, 53, 0, 0, Array.Empty<byte>(), 0, 1500);
        // Many phones disconnect so fast that START reports NO_DEVICE; that is
        // the expected outcome, not a failure.
        if (start < 0 && start != LibUsb.ErrorNoDevice && start != LibUsb.ErrorIo)
            throw new AoaException($"START(53) failed: {LibUsb.ErrorName(start)}");

        Log.Info($"AOA: handshake sent (protocol {version}) -> {snapshot.Product ?? snapshot.PortKey}");
    }

    private static AoaEndpoints? DiscoverEndpoints(IntPtr device, bool requireAoaInterface = false)
    {
        if (LibUsb.libusb_get_active_config_descriptor(device, out var configPtr) != LibUsb.Success)
            return null;
        try
        {
            var config = Marshal.PtrToStructure<LibUsb.ConfigDescriptor>(configPtr);
            if (config.interfaces == IntPtr.Zero) return null;
            int ifaceSize = Marshal.SizeOf<LibUsb.Interface>();
            int altSize = Marshal.SizeOf<LibUsb.InterfaceDescriptor>();
            int epSize = Marshal.SizeOf<LibUsb.EndpointDescriptor>();
            AoaEndpoints? fallback = null;

            for (int i = 0; i < config.bNumInterfaces; i++)
            {
                var iface = Marshal.PtrToStructure<LibUsb.Interface>(config.interfaces + i * ifaceSize);
                if (iface.altsetting == IntPtr.Zero) continue;
                for (int a = 0; a < iface.numAltsetting; a++)
                {
                    var alt = Marshal.PtrToStructure<LibUsb.InterfaceDescriptor>(iface.altsetting + a * altSize);
                    byte bulkIn = 0, bulkOut = 0;
                    for (int e = 0; e < alt.bNumEndpoints; e++)
                    {
                        var ep = Marshal.PtrToStructure<LibUsb.EndpointDescriptor>(alt.endpoints + e * epSize);
                        if ((ep.bmAttributes & 0x03) != 0x02) continue;
                        if ((ep.bEndpointAddress & LibUsb.EndpointIn) != 0) bulkIn = ep.bEndpointAddress;
                        else bulkOut = ep.bEndpointAddress;
                    }
                    if (bulkIn == 0 || bulkOut == 0) continue;

                    var candidate = new AoaEndpoints(alt.bInterfaceNumber, bulkIn, bulkOut);
                    // The AOA accessory interface is vendor-specific FF/FF/00.
                    // Prefer it over any other bulk-capable interface (for
                    // example the ADB interface of a 2D01 composite). For a
                    // Google accessory never fall back to an arbitrary pair:
                    // that is how an AOA OUT transfer ends up on the ADB
                    // endpoint and times out.
                    if (alt.bInterfaceClass == 0xFF && alt.bInterfaceSubClass == 0xFF)
                        return candidate;
                    fallback ??= candidate;
                }
            }
            return requireAoaInterface ? null : fallback;
        }
        finally
        {
            LibUsb.libusb_free_config_descriptor(configPtr);
        }
    }

    private static List<(int Number, byte Class, byte SubClass, byte Protocol)> ReadInterfaces(IntPtr device)
    {
        var result = new List<(int, byte, byte, byte)>();
        if (LibUsb.libusb_get_active_config_descriptor(device, out var configPtr) != LibUsb.Success)
            return result;
        try
        {
            var config = Marshal.PtrToStructure<LibUsb.ConfigDescriptor>(configPtr);
            if (config.interfaces == IntPtr.Zero) return result;
            int ifaceSize = Marshal.SizeOf<LibUsb.Interface>();
            int altSize = Marshal.SizeOf<LibUsb.InterfaceDescriptor>();
            for (int i = 0; i < config.bNumInterfaces; i++)
            {
                var iface = Marshal.PtrToStructure<LibUsb.Interface>(config.interfaces + i * ifaceSize);
                if (iface.altsetting == IntPtr.Zero) continue;
                for (int a = 0; a < iface.numAltsetting; a++)
                {
                    var alt = Marshal.PtrToStructure<LibUsb.InterfaceDescriptor>(iface.altsetting + a * altSize);
                    result.Add((alt.bInterfaceNumber, alt.bInterfaceClass, alt.bInterfaceSubClass, alt.bInterfaceProtocol));
                }
            }
        }
        finally
        {
            LibUsb.libusb_free_config_descriptor(configPtr);
        }
        return result;
    }

    private static bool TryOpen(IntPtr device, out IntPtr handle)
    {
        handle = IntPtr.Zero;
        return LibUsb.libusb_open(device, out handle) == LibUsb.Success;
    }

    private static string? ReadString(IntPtr handle, byte index)
    {
        try
        {
            var buffer = new byte[256];
            var n = LibUsb.libusb_get_string_descriptor_ascii(handle, index, buffer, buffer.Length);
            if (n <= 0) return null;
            var text = System.Text.Encoding.UTF8.GetString(buffer, 0, n).Trim();
            return text.Length == 0 ? null : text;
        }
        catch
        {
            return null;
        }
    }

    internal static string PortKey(IntPtr device)
    {
        var bus = LibUsb.libusb_get_bus_number(device);
        var ports = new byte[8];
        var count = LibUsb.libusb_get_port_numbers(device, ports, ports.Length);
        if (count > 0)
            return $"{bus}:{string.Join('.', ports.Take(count))}";
        return $"{bus}:{LibUsb.libusb_get_device_address(device)}";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_usbLock)
        {
            if (_context != IntPtr.Zero)
            {
                try { LibUsb.libusb_exit(_context); } catch { }
                _context = IntPtr.Zero;
            }
        }
    }
}

internal readonly record struct AoaEndpoints(int InterfaceNumber, byte BulkIn, byte BulkOut);
