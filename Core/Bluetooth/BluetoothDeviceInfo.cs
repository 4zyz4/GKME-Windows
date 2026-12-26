namespace GKME.Core.Bluetooth;

/// <summary>One BLE device returned by the platform discovery API.</summary>
public sealed record BluetoothDeviceInfo(
    ulong Address,
    string Name,
    uint ClassOfDevice,
    bool IsAuthenticated,
    bool IsRemembered,
    bool IsConnected,
    int BluetoothAddressType = 0)
{
    public string AddressText => BluetoothNative.FormatAddress(Address);
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? AddressText : Name;
}
