using System.Net;

namespace GKME.Core;

public class DiscoveredDevice
{
    public string DeviceName { get; set; } = "";
    public string MacAddress { get; set; } = "";
    public required IPAddress IpAddress { get; init; }
    public int Port { get; init; } = 37284;
    public DateTime LastSeen { get; set; } = DateTime.UtcNow;

    /// <summary>True when this device is reached over USB/ADB instead of the
    /// WiFi UDP transport. <see cref="IpAddress"/> is loopback and
    /// <see cref="Port"/> holds the adb-assigned local forward port.</summary>
    public bool IsUsb { get; init; }

    /// <summary>True when this device is a web browser client served by the
    /// embedded GKME-Web server. Its input arrives over the WebSocket bridge
    /// instead of UDP/USB; <see cref="MacAddress"/> holds the browser's stable
    /// client id.</summary>
    public bool IsWeb { get; init; }

    /// <summary>True when this device is discovered over BLE and reached through
    /// the GKME GATT service (same protobuf framing as USB).</summary>
    public bool IsBluetooth { get; init; }

    /// <summary>BLE device address for <see cref="IsBluetooth"/> devices.</summary>
    public ulong BluetoothAddress { get; init; }

    /// <summary>BLE address type (0 = public, 1 = random) used to open the GATT connection.</summary>
    public int BluetoothAddressType { get; init; }

    /// <summary>adb device serial; stable identity for a USB device.</summary>
    public string? AdbSerial { get; init; }

    /// <summary>Raw adb state (device / unauthorized / offline).</summary>
    public string? AdbState { get; set; }

    /// <summary>True when this device is reached over Android Open Accessory
    /// instead of adb. Both USB transports can be offered for the same cable:
    /// ADB needs USB debugging, AOA does not.</summary>
    public bool IsAoa { get; init; }

    /// <summary>Stable physical USB port path (bus + hub port numbers). It is
    /// preserved when the phone re-enumerates from MTP into AOA mode, which is
    /// what keeps the card and the session keyed to the same device.</summary>
    public string? AoaPortKey { get; init; }

    /// <summary>Whether the discovered AOA node is already an accessory.</summary>
    public bool AoaIsAccessory { get; set; }

    /// <summary>Product string of the phone in MTP mode (kept across the AOA
    /// switch, where the accessory advertises our own model name instead).</summary>
    public string? AoaProduct { get; set; }

    /// <summary>True when the AOA candidate also exposes an ADB interface.
    /// Such a node is normally held by the adb server and must be released
    /// before libusb can send the AOA handshake.</summary>
    public bool AoaHasAdbInterface { get; set; }

    /// <summary>Endpoint and device identity of this device, plus its display
    /// forms. Computed on demand because the Hello handshake can fill in the MAC
    /// (and so change <see cref="DeviceIdentity.DeviceId"/>) after discovery.</summary>
    public DeviceIdentity Identity => DeviceIdentity.Of(this);
}
