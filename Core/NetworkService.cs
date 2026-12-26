using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using GamepadEmu.Protocol;
using GKME.Core.Bluetooth;
using GKME.Core.Transport;
using GKME.Core.Usb;
using GKME.Core.Usb.Aoa;
using Google.Protobuf;
using GKMD;
using GKMD.Internal.Usbip;

namespace GKME.Core;

public class NetworkService : IDisposable
{
    public const int Port = 37284;

    public const byte TypeClientToServer = 0x00;
    public const byte TypeServerToClient = 0x01;
    public const byte TypeGamepadInput = 0x02;

    private readonly ConcurrentDictionary<string, DiscoveredDevice> _discovered = new();
    // Routing cache for inbound UDP packets: keyed by the phone's source
    // address so the 1 kHz input path needs no per-packet "ip:port" string.
    private readonly ConcurrentDictionary<IPAddress, GamepadSession> _udpSessions = new();
    private readonly GKContext _gkContext = new();
    // The one virtual keyboard/mouse pair and precision touchpad shared by all
    // connected phones. Sessions register a source and the hub merges them.
    private readonly VirtualHidHub _virtualHid;

    // Every session-lifetime rule (serialise, replace, retire, drain, register)
    // lives here; transports only move bytes.
    private readonly SessionIntake _intake;

    // ── USB/ADB transport ──
    private readonly AdbManager _adb = new();
    private readonly object _usbLock = new();
    private readonly Dictionary<string, DiscoveredDevice> _usbDiscovered = new();
    private Thread? _usbScanThread;

    // USB/AOA runs in parallel with ADB: the same cable can offer either
    // transport, and only the one the user clicks is opened.
    private readonly AoaManager _aoa = new();
    private readonly Dictionary<string, DiscoveredDevice> _aoaDiscovered = new();
    private Thread? _aoaScanThread;

    // BLE discovery runs in parallel with WiFi/USB. Phones advertising the
    // GKME GATT service are published as normal device cards and connected
    // through BLE GATT; no pairing or classic inquiry is involved.
    private readonly object _bluetoothLock = new();
    private readonly Dictionary<string, DiscoveredDevice> _bluetoothDiscovered = new();
    private Thread? _bluetoothScanThread;
    private bool _bluetoothLoggedUnsupported;
    // adb holds the phone's USB interface while it runs (WinUSB on Windows,
    // a claimed usbfs interface on Linux). Pause our own ADB probe loop and
    // kill the server before an AOA handshake, otherwise libusb_open /
    // libusb_claim_interface fails with ACCESS or BUSY.
    private volatile bool _usbScanPausedForAoa;

    public bool HidMaestroAvailable { get; private set; }

    /// <summary>True once an adb executable has been located. USB discovery only
    /// produces cards while this is true.</summary>
    public bool UsbAdbAvailable => _adb.Available;
    public string? UsbAdbError => _adb.LastError;

    /// <summary>Resolves a previously persisted controller mode for a device
    /// (keyed by <see cref="DeviceIdentity.DeviceId"/>), or null when none is
    /// saved. Used by every connection path (manual + auto-reconnect) so the
    /// initial controller matches what the user last picked.</summary>
    public Func<DiscoveredDevice, ControllerMode?>? SavedModeResolver { get; set; }

    static NetworkService()
    {
        // HIDMaestro's TimeoutScale only honors [0.1, 100.0]; anything below the
        // floor is silently ignored (Factor falls back to 1.0). 0.1 is the floor
        // and shrinks every internal device-removal wait budget by 10x.
        Environment.SetEnvironmentVariable("GKMD_TIMEOUT_SCALE", "0.1");
    }

    public NetworkService()
    {
        _virtualHid = new VirtualHidHub(_gkContext, () => HidMaestroAvailable);
        _virtualHid.RebootRequired += () =>
        {
            RebootRequired = true;
            OnRebootRequired?.Invoke();
        };
        _virtualHid.UsbipInstallRequired += () => OnUsbipInstallRequired?.Invoke();

        _intake = new SessionIntake(CreateSession, () => RebootRequired);
        _intake.SessionStarted += s => OnSessionStarted?.Invoke(s);
        _intake.SessionEnded += s =>
        {
            DropUdpSessionCache(s);
            OnSessionEnded?.Invoke(s);
        };
        // A browser client has no broadcast that can expire, so its card is
        // dropped when its session ends. Ordered after the forward above so
        // listeners see the session gone (and the endpoint free) before the
        // device is unpublished.
        _intake.SessionEnded += s => { if (s.Device.IsWeb) OnDeviceLost?.Invoke(s.Device); };
        // AOA paused ADB discovery so the adb server could release the phone's
        // WinUSB interface; resume once no AOA session owns the cable.
        _intake.SessionEnded += s =>
        {
            if (s.Device.IsAoa &&
                !_intake.ActiveSessions.Any(other => other.Device.IsAoa))
                _usbScanPausedForAoa = false;
        };
        _intake.SessionConnectionLost += identity => OnSessionConnectionLost?.Invoke(identity);
        _intake.DeviceInfoUpdated += d => OnDeviceInfoUpdated?.Invoke(d);
        _intake.RebootRequired += _ => { RebootRequired = true; OnRebootRequired?.Invoke(); };
        _intake.UsbipInstallRequired += _ => OnUsbipInstallRequired?.Invoke();
        _intake.ControllerError += (s, ex) => OnControllerError?.Invoke(s, ex);
    }

    /// <summary>Builds the session object the intake will drive. The controller
    /// persona is picked from the device's persisted mode, so every path
    /// (manual, USB, web, auto-reconnect) starts with what the user chose.</summary>
    private GamepadSession CreateSession(DiscoveredDevice device, Func<IMessage, Task> downlink)
    {
        var initialMode = SavedModeResolver?.Invoke(device) ?? ControllerMode.Ds4;
        return new GamepadSession(
            device,
            downlink,
            OnAudioSendStart,
            _gkContext,
            HidMaestroAvailable,
            initialMode,
            _virtualHid);
    }

    private UdpClient? _udpClient;
    private Thread? _recvThread;
    private Thread? _sendThread;
    private volatile bool _stopped;
    private readonly ConcurrentQueue<SendItem> _sendQueue = new();
    private readonly AutoResetEvent _sendEvent = new(false);
    private bool _disposed;
    private volatile byte _sendPriority;
    private readonly object _sendPriorityLock = new();

    /// <summary>Send frequency for the dedicated send thread.</summary>
    private enum SendPriority : byte
    {
        /// <summary>Idle — poll ~100ms (10 Hz). Used when only input is present.</summary>
        Idle = 0,
        /// <summary>Audio PCM is being drained — poll ~8ms (125 Hz).</summary>
        Audio,
    }

    private sealed class SendItem
    {
        public required IPEndPoint Endpoint;
        public required byte[] Buffer;
        public required int Length;
    }

    public bool InitializeHidMaestro()
    {
        try
        {
            Log.Info("InitializeHidMaestro: loading profiles");
            
            int loaded = _gkContext.LoadDefaultProfiles();
            if (loaded == 0)
            {
                Log.Error("InitializeHidMaestro: LoadDefaultProfiles returned 0 (profile catalog empty)");
                return false;
            }

            PatchTimeoutScale(_gkContext);

            // The Windows installer pre-installs the SDK's bundled driver, so
            // this is normally just a fast verify-and-repair probe. When the
            // transport is missing or unusable it throws and the catch below
            // raises the in-app install prompt, which installs the same
            // embedded package.
            Log.Info($"InitializeHidMaestro: {loaded} profiles, usbip backend available={GKContext.IsUsbipBackendAvailable}");
            _gkContext.InstallDriver();

            HidMaestroAvailable = true;
            RebootRequired = false;
            UsbipInstallRequired = false;
            Log.Info("InitializeHidMaestro: virtual controller transport ready");
            return true;
        }
        catch (UsbipRebootRequiredException ex)
        {
            // The upgrade was applied but only a reboot will load it. Surface
            // a prompt rather than treating it as a driver failure.
            Log.Warn($"InitializeHidMaestro: USB/IP upgrade requires a reboot: {ex.Message}");
            HidMaestroAvailable = false;
            RebootRequired = true;
            OnRebootRequired?.Invoke();
            return false;
        }
        catch (UsbipInstallRequiredException ex)
        {
            // Nothing is installed (or it is too old): the user chooses when
            // to install. Surface a prompt rather than a driver failure.
            Log.Warn($"InitializeHidMaestro: USB/IP transport not ready (upgrade={ex.IsUpgrade}): {ex.Message}");
            HidMaestroAvailable = false;
            UsbipInstallRequired = true;
            OnUsbipInstallRequired?.Invoke();
            return false;
        }
        catch (Exception ex)
        {
            Log.Error("InitializeHidMaestro failed", ex);
            HidMaestroAvailable = false;
            return false;
        }
    }

    private static void PatchTimeoutScale(GKContext ctx)
    {
        try
        {
            var flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            var seen = new HashSet<object>();
            PatchTimeoutScaleRecursive(ctx, flags, seen);
        }
        catch { }
    }

    private static void PatchTimeoutScaleRecursive(object obj, BindingFlags flags, HashSet<object> seen)
    {
        if (obj == null || !seen.Add(obj)) return;
#pragma warning disable IL2075
        var t = obj.GetType();
#pragma warning restore IL2075

#pragma warning disable IL2072
        SetFieldInt(t, obj, "perAttemptTimeoutMs", 500, flags);
        SetFieldInt(t, obj, "timeoutMs", 500, flags);
        SetFieldInt(t, obj, "callbackTimeoutMs", 500, flags);

        foreach (var f in t.GetFields(flags))
        {
            var val = f.GetValue(obj);
            if (val != null && f.FieldType.IsClass && f.FieldType.Namespace?.StartsWith("GKMD") == true)
                PatchTimeoutScaleRecursive(val, flags, seen);
        }
#pragma warning restore IL2072
    }

    private static void SetFieldInt(Type t, object obj, string name, int value, BindingFlags flags)
    {
#pragma warning disable IL2072
        var f = t.GetField(name, flags);
#pragma warning restore IL2072
        if (f != null && f.FieldType == typeof(int))
            f.SetValue(obj, value);
    }

    public IReadOnlyCollection<DiscoveredDevice> DiscoveredDevices
    {
        get
        {
            var now = DateTime.UtcNow;
            var list = _discovered.Values.Where(d => (now - d.LastSeen).TotalSeconds < 15).ToList();
            lock (_usbLock)
            {
                list.AddRange(_usbDiscovered.Values);
                list.AddRange(_aoaDiscovered.Values);
            }
            lock (_bluetoothLock)
            {
                list.AddRange(_bluetoothDiscovered.Values);
            }
            return list;
        }
    }

    public IReadOnlyCollection<GamepadSession> ActiveSessions => _intake.ActiveSessions;

    public event Action<DiscoveredDevice>? OnDeviceDiscovered;
    /// <summary>Raised when a previously discovered USB device disappears —
    /// its cable was unplugged, or its GKME service stopped listening.</summary>
    public event Action<DiscoveredDevice>? OnDeviceLost;
    /// <summary>Raised when a session's Hello fills in the device name / MAC
    /// (notably for manual IP connections that were not seen via broadcast).</summary>
    public event Action<DiscoveredDevice>? OnDeviceInfoUpdated;
    public event Action<GamepadSession>? OnSessionStarted;
    public event Action<GamepadSession>? OnSessionEnded;
    public event Action<DeviceIdentity>? OnSessionConnectionLost;
    /// <summary>Raised when creating a virtual controller fails (attach error,
    /// missing permission, driver failure). The full exception goes to the log
    /// file; the UI only points the user at it.</summary>
    public event Action<GamepadSession, Exception>? OnControllerError;
    /// <summary>Raised when the USBip transport needs a reboot before
    /// controllers can be created. The UI shows a reboot prompt.</summary>
    public event Action? OnRebootRequired;

    /// <summary>Raised when an AOA connect is blocked by the phone's USB driver.
    /// The UI offers to install WinUSB for that device.</summary>
    public event Action<AoaDriverRequiredException>? OnAoaDriverRequired;

    /// <summary>Sticky flag: the USBip upgrade was applied but only a reboot
    /// will load it. Set during startup, before a UI can subscribe, so the
    /// view model re-checks it once the window exists.</summary>
    public bool RebootRequired { get; private set; }

    /// <summary>Set the sticky reboot-required flag when a transport change
    /// applied outside initialization (the install dialog ran an installer
    /// that asked for a reboot). While set, every new connection is refused;
    /// the caller raises its own reboot prompt.</summary>
    public void MarkRebootRequired() => RebootRequired = true;

    /// <summary>Raised when usbip-win2 must be installed or upgraded. The
    /// UI shows the install prompt.</summary>
    public event Action? OnUsbipInstallRequired;

    /// <summary>Sticky flag: usbip-win2 is missing or too old. Set during
    /// startup so a view model that subscribes later still sees it.</summary>
    public bool UsbipInstallRequired { get; private set; }

    private static string GetSessionKey(IPAddress address) =>
        DeviceIdentity.NetworkEndpointId(address, Port);

    private GamepadSession? FindUdpSession(IPAddress address)
    {
        if (_udpSessions.TryGetValue(address, out var cached))
        {
            if (cached.IsConnected) return cached;
            ((ICollection<KeyValuePair<IPAddress, GamepadSession>>)_udpSessions)
                .Remove(new KeyValuePair<IPAddress, GamepadSession>(address, cached));
        }

        var key = GetSessionKey(address);
        if (_intake.TryGet(key, out var session) && session.IsConnected
            && !session.Device.IsUsb && !session.Device.IsAoa
            && !session.Device.IsWeb && !session.Device.IsBluetooth)
        {
            _udpSessions[address] = session;
            return session;
        }
        return null;
    }

    private void DropUdpSessionCache(GamepadSession session)
    {
        var device = session.Device;
        if (device.IsUsb || device.IsAoa || device.IsWeb || device.IsBluetooth) return;
        ((ICollection<KeyValuePair<IPAddress, GamepadSession>>)_udpSessions)
            .Remove(new KeyValuePair<IPAddress, GamepadSession>(device.IpAddress, session));
    }

    internal static ServerToClient BuildServerHello() => new()
    {
        ServerHello = new ServerHello
        {
            ProtocolVersion = 1,
            HostName = Environment.MachineName,
            MaxDownlinkRateHz = 1000,
            RecommendedUplinkIntervalUs = 0,
        }
    };

    public void StartDiscovery()
    {
        if (_recvThread != null) return;
        _stopped = false;
        _udpClient = new UdpClient(new IPEndPoint(IPAddress.Any, Port));
        _udpClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReceiveTimeout, 200);
        _udpClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.SendTimeout, 200);

        // 收包线程：专用 Thread，高于正常优先级，直接上报 GamepadInput
        _recvThread = new Thread(RecvLoop)
        {
            IsBackground = true,
            Name = "GKNetRecv",
            Priority = ThreadPriority.AboveNormal,
        };
        _recvThread.Start();

        // 发包线程：专用 Thread，高于正常优先级，从队列取包发 UDP
        _sendThread = new Thread(SendLoop)
        {
            IsBackground = true,
            Name = "GKNetSend",
            Priority = ThreadPriority.AboveNormal,
        };
        _sendThread.Start();

        StartUsbScan();
        StartAoaScan();
        StartBluetoothScan();
    }

    private void StartBluetoothScan()
    {
        if (_bluetoothScanThread != null) return;
        if (!BluetoothNative.IsSupported())
        {
            if (!_bluetoothLoggedUnsupported)
            {
                _bluetoothLoggedUnsupported = true;
                Log.Info("Bluetooth: no Bluetooth radio available; Bluetooth GKME discovery disabled");
            }
            return;
        }
        _bluetoothScanThread = new Thread(BluetoothScanLoop)
        {
            IsBackground = true,
            Name = "GkBluetoothScan",
            Priority = ThreadPriority.BelowNormal,
        };
        _bluetoothScanThread.Start();
    }

    private void StartAoaScan()
    {
        if (_aoaScanThread != null) return;
        _aoaScanThread = new Thread(AoaScanLoop)
        {
            IsBackground = true,
            Name = "GkAoaScan",
            Priority = ThreadPriority.BelowNormal,
        };
        _aoaScanThread.Start();
    }

    private void StartUsbScan()
    {
        if (_usbScanThread != null) return;
        _usbScanThread = new Thread(UsbScanLoop)
        {
            IsBackground = true,
            Name = "GKUsbScan",
            Priority = ThreadPriority.BelowNormal,
        };
        _usbScanThread.Start();
    }

    /// <summary>Polls `adb devices`, then probes each authorized phone for the
    /// real device name, ANDROID_ID and a listening GKME service. Only phones
    /// whose service is actually accepting connections are published — the USB
    /// equivalent of a phone that has started broadcasting on WiFi. Retries
    /// locating adb (it may be installed / dropped in after launch) without
    /// spamming the log.</summary>
    private void UsbScanLoop()
    {
        while (!_stopped && !_adb.Available)
        {
            if (_usbScanPausedForAoa)
            {
                Thread.Sleep(500);
                continue;
            }
            try
            {
                if (_adb.TryInitialize() && _adb.EnsureServer()) break;
            }
            catch { }
            Thread.Sleep(3000);
        }
        if (!_adb.Available) return;

        while (!_stopped)
        {
            if (_usbScanPausedForAoa)
            {
                Thread.Sleep(500);
                continue;
            }
            try
            {
                var devices = _adb.ListDevices();
                var seen = new HashSet<string>();
                foreach (var d in devices)
                {
                    // Only a fully authorized device can be running the service.
                    if (!d.IsReady) continue;

                    var probe = _adb.ProbeUsbDevice(d.Serial);
                    // Service not started yet — keep the card hidden so the USB
                    // list matches the WiFi list (only live services show up).
                    if (!probe.ServiceListening) continue;

                    var key = DeviceIdentity.UsbEndpointId(d.Serial);
                    seen.Add(key);
                    DiscoveredDevice? publish = null;
                    DiscoveredDevice current;
                    lock (_usbLock)
                    {
                        if (!_usbDiscovered.TryGetValue(key, out var dev))
                        {
                            dev = new DiscoveredDevice
                            {
                                DeviceName = probe.DeviceName ?? d.DisplayName,
                                MacAddress = probe.AndroidId ?? "",
                                IpAddress = IPAddress.Loopback,
                                IsUsb = true,
                                AdbSerial = d.Serial,
                                AdbState = d.State,
                            };
                            _usbDiscovered[key] = dev;
                            publish = dev;
                        }
                        else
                        {
                            dev.LastSeen = DateTime.UtcNow;
                            dev.AdbState = d.State;
                            dev.DeviceName = probe.DeviceName ?? d.DisplayName;
                            if (!string.IsNullOrWhiteSpace(probe.AndroidId))
                                dev.MacAddress = probe.AndroidId!;
                        }
                        current = dev;
                    }
                    if (publish != null)
                        OnDeviceDiscovered?.Invoke(publish);

                    // The phone is reachable again but its session's transport may
                    // have dropped (cable replugged, service restarted). The virtual
                    // controller survived that loss; re-open the link so the same
                    // session resumes — the USB equivalent of a phone resuming its
                    // WiFi broadcast after a brief dropout.
                    if (_intake.Contains(key))
                        TryReattachUsbSession(key, current);
                }

                List<DiscoveredDevice>? lost = null;
                lock (_usbLock)
                {
                    foreach (var key in _usbDiscovered.Keys.ToList())
                    {
                        if (seen.Contains(key)) continue;
                        if (_usbDiscovered.Remove(key, out var gone))
                            (lost ??= new List<DiscoveredDevice>()).Add(gone);
                    }
                }
                if (lost != null)
                {
                    foreach (var gone in lost)
                        OnDeviceLost?.Invoke(gone);
                }
            }
            catch { }
            Thread.Sleep(1500);
        }
    }

    /// <summary>
    /// Publishes AOA-capable USB nodes next to the ADB cards. A phone in MTP
    /// mode is a candidate; once the AOA handshake runs, the same physical
    /// port stays the card's identity while the node becomes an accessory.
    /// Devices that are clearly not phones (MTP cameras) are filtered out to
    /// keep the board readable.
    /// </summary>
    private void AoaScanLoop()
    {
        while (!_stopped)
        {
            try
            {
                if (!_aoa.Available)
                {
                    Thread.Sleep(3000);
                    continue;
                }

                var snapshots = _aoa.Scan();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var s in snapshots)
                {
                    if (!s.IsAccessory && LooksLikeNonPhone(s.Product)) continue;
                    // A phone with USB debugging on exposes an ADB interface
                    // AND can still be switched to AOA (2D01 accessory+ADB).
                    // Publish both cards and let the user choose; only one
                    // transport can be live on the cable at a time.

                    var key = DeviceIdentity.AoaEndpointId(s.PortKey);
                    seen.Add(key);
                    DiscoveredDevice? publish = null;
                    DiscoveredDevice current;
                    lock (_usbLock)
                    {
                        if (!_aoaDiscovered.TryGetValue(key, out var dev))
                        {
                            dev = new DiscoveredDevice
                            {
                                DeviceName = s.Product ?? $"Android phone ({s.PortKey})",
                                MacAddress = "",
                                IpAddress = IPAddress.Loopback,
                                IsAoa = true,
                                AoaPortKey = s.PortKey,
                                AoaIsAccessory = s.IsAccessory,
                                AoaProduct = s.Product,
                                AoaHasAdbInterface = s.HasAdbInterface,
                            };
                            _aoaDiscovered[key] = dev;
                            publish = dev;
                        }
                        else
                        {
                            dev.LastSeen = DateTime.UtcNow;
                            dev.AoaIsAccessory = s.IsAccessory;
                            dev.AoaHasAdbInterface = s.HasAdbInterface;
                            if (!string.IsNullOrWhiteSpace(s.Product))
                            {
                                dev.DeviceName = s.Product!;
                                dev.AoaProduct = s.Product;
                            }
                        }
                        current = dev;
                    }
                    if (publish != null) OnDeviceDiscovered?.Invoke(publish);

                    if (_intake.Contains(key))
                        TryReattachAoaSession(key, current);
                }

                List<DiscoveredDevice>? lost = null;
                lock (_usbLock)
                {
                    foreach (var key in _aoaDiscovered.Keys.ToList())
                    {
                        if (seen.Contains(key)) continue;
                        if (_aoaDiscovered.Remove(key, out var gone))
                            (lost ??= new List<DiscoveredDevice>()).Add(gone);
                    }
                }
                if (lost != null)
                    foreach (var gone in lost)
                        OnDeviceLost?.Invoke(gone);
            }
            catch (Exception ex)
            {
                Log.Warn($"AOA scan failed: {ex.Message}");
            }
            Thread.Sleep(2000);
        }
    }

    /// <summary>
    /// Publishes nearby/remembered Bluetooth phones as device cards. An inquiry
    /// is issued so a phone that just started its Bluetooth GKME service and
    /// became discoverable is picked up automatically; while a Bluetooth
    /// session is active the loop only refreshes the cached list to avoid
    /// scan traffic disturbing the live BLE GATT link.
    /// </summary>
    private void BluetoothScanLoop()
    {
        // A single inquiry can occasionally come back empty (cold radio or
        // just after a link closes). Require two consecutive misses before
        // removing a card so the list does not flicker.
        var missingScans = new Dictionary<string, int>(StringComparer.Ordinal);
        while (!_stopped)
        {
            bool bluetoothActive = _intake.ActiveSessions.Any(s => s.Device.IsBluetooth);
            try
            {
                var devices = BluetoothNative.Scan(issueInquiry: !bluetoothActive);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var d in devices)
                {
                    var key = DeviceIdentity.BluetoothEndpointId(d.Address);
                    seen.Add(key);
                    missingScans.Remove(key);
                    DiscoveredDevice? publish = null;
                    DiscoveredDevice current;
                    lock (_bluetoothLock)
                    {
                        if (!_bluetoothDiscovered.TryGetValue(key, out var dev))
                        {
                            dev = new DiscoveredDevice
                            {
                                DeviceName = d.DisplayName,
                                MacAddress = "",
                                IpAddress = IPAddress.None,
                                IsBluetooth = true,
                                BluetoothAddress = d.Address,
                                BluetoothAddressType = d.BluetoothAddressType,
                            };
                            _bluetoothDiscovered[key] = dev;
                            publish = dev;
                        }
                        else
                        {
                            dev.LastSeen = DateTime.UtcNow;
                            if (!_intake.Contains(key) && string.IsNullOrWhiteSpace(dev.DeviceName)
                                && !string.IsNullOrWhiteSpace(d.DisplayName))
                                dev.DeviceName = d.DisplayName;
                        }
                        current = dev;
                    }
                    if (publish != null)
                        OnDeviceDiscovered?.Invoke(publish);

                    if (_intake.Contains(key))
                        TryReattachBluetoothSession(key, current);
                }

                // Scanning is skipped while a BLE GATT session is active, so
                // keep the card of an active session and still let the
                // re-attach path find it after a dropped link.
                List<(string Key, DiscoveredDevice Device)>? activeMissing = null;
                List<DiscoveredDevice>? lost = null;
                lock (_bluetoothLock)
                {
                    foreach (var pair in _bluetoothDiscovered.ToList())
                    {
                        if (seen.Contains(pair.Key)) continue;
                        if (_intake.Contains(pair.Key))
                        {
                            missingScans.Remove(pair.Key);
                            (activeMissing ??= new List<(string, DiscoveredDevice)>())
                                .Add((pair.Key, pair.Value));
                            continue;
                        }
                        missingScans.TryGetValue(pair.Key, out int misses);
                        if (misses < 1)
                        {
                            missingScans[pair.Key] = misses + 1;
                            continue;
                        }
                        missingScans.Remove(pair.Key);
                        if (_bluetoothDiscovered.Remove(pair.Key, out var gone))
                            (lost ??= new List<DiscoveredDevice>()).Add(gone);
                    }
                }
                if (lost != null)
                {
                    foreach (var gone in lost)
                        OnDeviceLost?.Invoke(gone);
                }
                if (activeMissing != null)
                {
                    foreach (var (key, current) in activeMissing)
                        TryReattachBluetoothSession(key, current);
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"Bluetooth scan failed: {ex.Message}");
            }

            Thread.Sleep(bluetoothActive ? 2000 : 1500);
        }
    }

    private static bool LooksLikeNonPhone(string? product)
    {
        if (string.IsNullOrWhiteSpace(product)) return false;
        return product.Contains("camera", StringComparison.OrdinalIgnoreCase)
            || product.Contains("webcam", StringComparison.OrdinalIgnoreCase)
            || product.Contains("scanner", StringComparison.OrdinalIgnoreCase)
            || product.Contains("printer", StringComparison.OrdinalIgnoreCase);
    }

    public void StopDiscovery()
    {
        _stopped = true;
        _sendEvent.Set();
        try { _udpClient?.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReceiveTimeout, 1); } catch { }
        try { _udpClient?.Close(); } catch { }
        _udpClient = null;

        if (_recvThread != null)
        {
            _recvThread.Join();
            _recvThread = null;
        }
        if (_sendThread != null)
        {
            _sendThread.Join();
            _sendThread = null;
        }
        if (_usbScanThread != null)
        {
            try { _usbScanThread.Join(2500); } catch { }
            _usbScanThread = null;
        }
        if (_aoaScanThread != null)
        {
            try { _aoaScanThread.Join(2500); } catch { }
            _aoaScanThread = null;
        }
        if (_bluetoothScanThread != null)
        {
            try { _bluetoothScanThread.Join(4000); } catch { }
            _bluetoothScanThread = null;
        }
        _usbScanPausedForAoa = false;
    }

    /// <summary>收包线程：recv UDP → 解析 → 直接调用 session 上报，无队列。</summary>
    private void RecvLoop()
    {
        var socket = _udpClient!.Client;
        var buf = new byte[65536];
        EndPoint remoteEp = new IPEndPoint(IPAddress.Any, 0);
        while (!_stopped)
        {
            try
            {
                int count = socket.ReceiveFrom(buf, 0, buf.Length, SocketFlags.None, ref remoteEp);
                if (count <= 0 || remoteEp is not IPEndPoint remote) continue;

                var packet = buf.AsSpan(0, count);
                // Plain-text discovery broadcast from phone. Check the ASCII
                // prefix in place instead of decoding every binary packet.
                if (packet.StartsWith("GKME|"u8))
                {
                    HandleDiscovery(remote.Address, Encoding.UTF8.GetString(packet));
                    continue;
                }

                byte type = packet[0];
                if (type != TypeClientToServer && type != TypeGamepadInput) continue;
                var session = FindUdpSession(remote.Address);
                if (session == null) continue;

                var payload = packet[1..];
                switch (type)
                {
                    case TypeClientToServer:
                        RouteClientToServer(session, payload);
                        break;
                    case TypeGamepadInput:
                        RouteGamepadInput(session, payload);
                        break;
                }
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut
                || ex.SocketErrorCode == SocketError.WouldBlock)
            {
                // ReceiveTimeout fired — loop back and check _stopped
                continue;
            }
            catch (SocketException)
            {
                if (_stopped) break;
                Thread.Sleep(100);
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (OperationCanceledException) { break; }
            catch
            {
                if (_stopped) break;
                Thread.Sleep(100);
            }
        }
    }

    /// <summary>发包线程：从队列取包发 UDP，根据优先级动态调整 poll 频率。</summary>
    /// <para>Vibration/Audio 时 ~8ms (125Hz) poll；空闲时 ~100ms (10Hz) poll。</para>
    private void SendLoop()
    {
        var sw = new System.Diagnostics.Stopwatch();
        sw.Start();

        while (!_stopped)
        {
            int intervalMs;
            byte p;
            lock (_sendPriorityLock) p = _sendPriority;
            intervalMs = p > (byte)SendPriority.Idle ? 8 : 100;

            if (!_sendEvent.WaitOne(intervalMs, !_stopped))
            {
                // Timeout — drain whatever is queued.
                DrainQueue();
                continue;
            }

            // Signal fired — drain all queued items.
            DrainQueue();
        }

        // Final drain on shutdown.
        DrainQueue();
    }

    /// <summary>Bump send priority.</summary>
    private void SetSendPriority(SendPriority priority)
    {
        lock (_sendPriorityLock)
        {
            if (_sendPriority < (byte)priority) _sendPriority = (byte)priority;
        }
    }

    private void DrainQueue()
    {
        while (_sendQueue.TryDequeue(out var item))
        {
            try
            {
                var socket = _udpClient?.Client;
                if (socket != null)
                    socket.SendTo(item.Buffer, 0, item.Length, SocketFlags.None, item.Endpoint);
            }
            catch { }
            finally
            {
                ArrayPool<byte>.Shared.Return(item.Buffer);
            }
        }
    }

    /// <summary>Mark audio drain active — raises priority to Audio.</summary>
    private void OnAudioSendStart()
    {
        SetSendPriority(SendPriority.Audio);
        _sendEvent.Set();
    }

    private void HandleDiscovery(IPAddress address, string msg)
    {
        // Broadcast format: "GKME|<device name>|<MAC>"
        var parts = msg.Split('|', 3);
        var deviceName = parts.Length > 1 ? parts[1].Trim() : "";
        var mac = parts.Length > 2 ? parts[2].Trim() : "";

        var key = GetSessionKey(address);

        var device = _discovered.GetOrAdd(key, _ => new DiscoveredDevice
        {
            DeviceName = deviceName,
            MacAddress = mac,
            IpAddress = address,
            Port = Port,
        });
        device.DeviceName = deviceName;
        device.MacAddress = mac;
        device.LastSeen = DateTime.UtcNow;

        // Phone restarted its broadcast — send ServerHello so the phone can
        // resume the handshake even if it hasn't sent a Hello yet.
        if (FindUdpSession(address) != null)
        {
            EnqueueSend(new IPEndPoint(address, Port), TypeServerToClient, BuildServerHello());
        }

        OnDeviceDiscovered?.Invoke(device);
    }

    private void RouteClientToServer(GamepadSession session, ReadOnlySpan<byte> payload)
    {
        try
        {
            var cts = ClientToServer.Parser.ParseFrom(payload);
            session.HandleClientToServer(cts);
            // 无 session 时不自动创建虚拟手柄：PC 端只能通过用户手动点"连接"建立，
            // 否则手机 app 一打开、广播 Hello，就会在用户未选择的情况下冒出虚拟手柄。
        }
        catch { }
    }

    private void RouteGamepadInput(GamepadSession session, ReadOnlySpan<byte> payload)
    {
        try
        {
            var input = GamepadInput.Parser.ParseFrom(payload);
            // 直接上报，无队列
            session.ReportGamepadInput(input);
        }
        catch { }
    }

    /// <summary>Queue a send to the dedicated send thread. Non-blocking.</summary>
    private void EnqueueSend(IPEndPoint ep, byte type, IMessage msg)
    {
        if (_disposed) return;
        byte[] frame;
        int length;
        try { frame = ProtoFrame.RentDatagram(type, msg, out length); }
        catch { return; }
        _sendQueue.Enqueue(new SendItem { Endpoint = ep, Buffer = frame, Length = length });
        _sendEvent.Set();
    }

    public async Task<GamepadSession?> ConnectAsync(DiscoveredDevice device, int connectTimeoutMs = 5000)
    {
        if (device.IsAoa) return await ConnectAoaAsync(device);
        if (device.IsUsb) return await ConnectUsbAsync(device, connectTimeoutMs);
        if (device.IsBluetooth) return await ConnectBluetoothAsync(device);

        // The intake performs the reboot check, serialises connects, reuses a
        // live session, drains retired ones, registers and starts.
        var phoneEp = new IPEndPoint(device.IpAddress, Port);
        var transport = new UdpSessionTransport(
            msg => EnqueueSend(phoneEp, TypeServerToClient, msg));
        Log.Info($"connect (wifi) -> {device.Identity.EndpointLabel} '{device.DeviceName}'");
        var session = await _intake.ConnectAsync(device, transport);
        if (session != null)
            Log.Info($"connected -> {device.Identity.EndpointLabel}");
        else
            Log.Warn($"connect failed -> {device.Identity.EndpointLabel}");
        return session;
    }

    /// <summary>Creates a session for a browser client served by the embedded
    /// HTTP host. Mirrors the WiFi connect path, but the transport is a
    /// WebSocket bridge instead of UDP: <paramref name="sendToBrowser"/> is the
    /// session's downlink (ServerToClient messages), while the caller feeds the
    /// browser's Hello / GamepadInput into the returned session.
    ///
    /// <para>The browser is published as a discovered device (that is what puts
    /// a card on the desktop) and unpublished if the connect fails; both are
    /// consequences of this call rather than an API the caller has to drive.
    /// A browser has no broadcast that can expire, so a successful session is
    /// unpublished when it ends — see the constructor.</para></summary>
    public async Task<GamepadSession?> ConnectWebAsync(DiscoveredDevice device, Func<IMessage, Task> sendToBrowser)
    {
        OnDeviceDiscovered?.Invoke(device);
        Log.Info($"connect (web) -> '{device.DeviceName}'");
        var session = await _intake.ConnectAsync(device, new WebSessionTransport(sendToBrowser));
        if (session == null)
        {
            Log.Warn("connect (web) failed");
            OnDeviceLost?.Invoke(device);
        }
        return session;
    }

    /// <summary>Connects to a phone over USB/ADB. Sets up a `tcp:0 -> tcp:37284`
    /// forward and opens a TCP connection to the assigned loopback port; the
    /// phone accepts it in its USB TCP server. The session's device is the
    /// loopback endpoint, not the scan card.</summary>
    private async Task<GamepadSession?> ConnectUsbAsync(DiscoveredDevice device, int connectTimeoutMs)
    {
        if (string.IsNullOrEmpty(device.AdbSerial)) return null;

        var liveDevice = new DiscoveredDevice
        {
            DeviceName = device.DeviceName,
            MacAddress = device.MacAddress,
            IpAddress = IPAddress.Loopback,
            Port = AdbManager.DevicePort,
            IsUsb = true,
            AdbSerial = device.AdbSerial,
            AdbState = device.AdbState,
        };

        // The transport resolves its link lazily, so a re-attached USB link keeps
        // flowing through the same session without re-creating it.
        var transport = new UsbSessionTransport(liveDevice, _adb, connectTimeoutMs);
        Log.Info($"connect (usb) -> {device.AdbSerial}");
        var session = await _intake.ConnectAsync(liveDevice, transport);
        if (session == null)
            Log.Warn($"connect (usb) failed -> {device.AdbSerial}");
        return session;
    }

    /// <summary>
    /// Connects to a phone over BLE GATT. The phone must be running its
    /// Bluetooth → Connect GKME service advertising the GKME GATT service; no
    /// system pairing is required, and the GATT byte stream carries the same
    /// protobuf framing as USB/AOA.
    /// </summary>
    private async Task<GamepadSession?> ConnectBluetoothAsync(DiscoveredDevice device)
    {
        if (device.BluetoothAddress == 0) return null;
        var transport = new BluetoothSessionTransport(device);
        Log.Info($"connect (bluetooth) -> {device.Identity.EndpointLabel} '{device.DeviceName}'");
        var session = await _intake.ConnectAsync(device, transport).ConfigureAwait(false);
        if (session != null)
            Log.Info($"connected -> {device.Identity.EndpointLabel}");
        else
            Log.Warn($"connect (bluetooth) failed -> {device.Identity.EndpointLabel} " +
                     "(check that the phone started Bluetooth → Connect GKME and is still discoverable)");
        return session;
    }

    /// <summary>
    /// Re-attaches a dropped Bluetooth GATT link on the same session without
    /// recreating the virtual controller, once the phone's service is reachable
    /// again.
    /// </summary>
    private void TryReattachBluetoothSession(string key, DiscoveredDevice device)
    {
        _ = Task.Run(async () =>
        {
            using var reservation = _intake.TryReserve(key);
            if (reservation == null) return;

            if (!_intake.TryGet(key, out var session) || !session.IsConnected) return;
            if (_intake.GetTransport(session) is not BluetoothSessionTransport { IsLinkUp: false } transport) return;

            try
            {
                if (!await transport.AttachAsync(session).ConfigureAwait(false)) return;
                if (!_intake.IsCurrent(session))
                {
                    transport.Detach();
                    return;
                }
                await session.SendServerHelloAsync().ConfigureAwait(false);
            }
            catch { }
        });
    }

    /// <summary>
    /// Connects to a phone over AOA. The transport sends the AOA handshake on
    /// attach, waits for the phone to re-enumerate as an accessory, and opens
    /// the bulk pair. No adb and no USB debugging are involved.
    /// </summary>
    private async Task<GamepadSession?> ConnectAoaAsync(DiscoveredDevice device)
    {
        if (string.IsNullOrEmpty(device.AoaPortKey)) return null;

        var liveDevice = new DiscoveredDevice
        {
            DeviceName = device.DeviceName,
            MacAddress = device.MacAddress,
            IpAddress = IPAddress.Loopback,
            IsAoa = true,
            AoaPortKey = device.AoaPortKey,
            AoaIsAccessory = device.AoaIsAccessory,
            AoaProduct = device.AoaProduct,
            AoaHasAdbInterface = device.AoaHasAdbInterface,
        };

        var transport = new AoaSessionTransport(liveDevice, _aoa);
        Log.Info($"connect (aoa) -> {device.AoaPortKey} '{device.DeviceName}'");

        PrepareAoaUsbAccess(device);

        var session = await _intake.ConnectAsync(liveDevice, transport).ConfigureAwait(false);
        if (session == null)
        {
            Log.Warn($"connect (aoa) failed -> {device.AoaPortKey}");
            if (transport.DriverRequired is { } driver)
            {
                if (AoaDriverInstaller.IsSupported)
                    OnAoaDriverRequired?.Invoke(driver);
                else if (PlatformInfo.IsLinux)
                    Log.Warn("AOA: cannot access the phone over USB. Run GKME as root " +
                             "(the AppImage elevates through pkexec) and make sure adb or another " +
                             "MTP/desktop service is not holding the phone, then retry.");
                else
                    Log.Warn("AOA: the phone's USB driver must be rebound to WinUSB/libusb manually on this platform");
            }
            ReleaseAoaUsbAccessIfIdle();
        }
        return session;
    }

    /// <summary>
    /// A phone with USB debugging on exposes an ADB interface bound to WinUSB,
    /// and the adb server holds that interface. libusb_open then fails with
    /// LIBUSB_ERROR_ACCESS. Pause our ADB scan, stop the server, and let AOA
    /// claim the now-free WinUSB interface.
    /// </summary>
    private void PrepareAoaUsbAccess(DiscoveredDevice device)
    {
        if (!device.AoaHasAdbInterface) return;
        _usbScanPausedForAoa = true;
        _adb.StopServer();
    }

    private void ReleaseAoaUsbAccessIfIdle()
    {
        if (!_intake.ActiveSessions.Any(session => session.Device.IsAoa))
            _usbScanPausedForAoa = false;
    }

    /// <summary>Re-attaches a dropped AOA link on the same session without
    /// recreating the virtual controller.</summary>
    private void TryReattachAoaSession(string key, DiscoveredDevice device)
    {
        _ = Task.Run(async () =>
        {
            using var reservation = _intake.TryReserve(key);
            if (reservation == null) return;

            if (!_intake.TryGet(key, out var session) || !session.IsConnected) return;
            if (_intake.GetTransport(session) is not AoaSessionTransport { IsLinkUp: false } transport) return;

            PrepareAoaUsbAccess(device);
            try
            {
                if (!await transport.AttachAsync(session).ConfigureAwait(false))
                {
                    ReleaseAoaUsbAccessIfIdle();
                    return;
                }
                if (!_intake.IsCurrent(session)) transport.Detach();
            }
            catch
            {
                ReleaseAoaUsbAccessIfIdle();
            }
        });
    }

    /// <summary>Re-attaches the USB transport for a session whose link dropped,
    /// without destroying its emulated controller. Runs off the scan loop; the
    /// intake reservation makes it mutually exclusive with a manual connect and
    /// with a second re-attach.</summary>
    private void TryReattachUsbSession(string key, DiscoveredDevice device)
    {
        _ = Task.Run(async () =>
        {
            using var reservation = _intake.TryReserve(key);
            if (reservation == null) return;

            if (!_intake.TryGet(key, out var session) || !session.IsConnected) return;
            if (_intake.GetTransport(session) is not UsbSessionTransport { IsLinkUp: false } transport) return;

            try
            {
                if (!await transport.AttachAsync(session).ConfigureAwait(false)) return;

                // The session may have been disconnected while the link was being
                // opened (user pressed disconnect); don't leave an orphan link.
                if (!_intake.IsCurrent(session)) transport.Detach();
            }
            catch { }
        });
    }

    public Task SendToPhoneAsync(IPEndPoint ep, byte type, IMessage msg)
    {
        if (_disposed) return Task.CompletedTask;
        EnqueueSend(ep, type, msg);
        return Task.CompletedTask;
    }

    public async Task SendDisconnectAsync(DiscoveredDevice device)
    {
        if (!_intake.TryGet(device.Identity.EndpointId, out var session)) return;

        // Tell the phone first (the downlink still belongs to the transport),
        // then let the intake evict and retire the session. Releasing the link
        // is the transport's job and happens on disconnect.
        await session.SendAsync(new ServerToClient
        {
            Disconnect = new Disconnect { Reason = "User disconnected" }
        });
        session.Disconnect();
    }

    public Task DisconnectAllAsync() => _intake.DisconnectAllAsync();

    public void DisconnectAll() => _intake.DisconnectAll();

    public void Refresh()
    {
        StopDiscovery();
        DisconnectAll();
        _discovered.Clear();
        lock (_bluetoothLock) _bluetoothDiscovered.Clear();
        StartDiscovery();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopDiscovery();
        DisconnectAll();
        _virtualHid.Dispose();
        _adb.Dispose();
        _aoa.Dispose();
        _gkContext.Dispose();
    }
}