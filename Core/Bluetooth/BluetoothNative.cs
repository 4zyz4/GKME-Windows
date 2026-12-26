using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace GKME.Core.Bluetooth;

/// <summary>
/// Cross-platform Bluetooth helpers: radio presence, address formatting, and
/// the BLE advertising scan used to discover phones running Bluetooth → Connect
/// GKME (WinRT on Windows, BlueZ D-Bus on Linux). The data link itself is a BLE
/// GATT connection (BluetoothGattClient).
/// </summary>
public static class BluetoothNative
{
    [StructLayout(LayoutKind.Sequential)]
    private struct BluetoothFindRadioParams
    {
        public int DwSize;
    }

    [DllImport("bthprops.cpl", SetLastError = true)]
    private static extern IntPtr BluetoothFindFirstRadio(
        ref BluetoothFindRadioParams p, out IntPtr hRadio);

    [DllImport("bthprops.cpl")]
    private static extern bool BluetoothFindRadioClose(IntPtr hFind);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr hObject);

    public static string FormatAddress(ulong address) =>
        $"{((address >> 40) & 0xFF):X2}:{((address >> 32) & 0xFF):X2}:" +
        $"{((address >> 24) & 0xFF):X2}:{((address >> 16) & 0xFF):X2}:" +
        $"{((address >> 8) & 0xFF):X2}:{(address & 0xFF):X2}";

    /// <summary>True when a Bluetooth radio/BlueZ adapter is available.</summary>
    public static bool IsSupported()
    {
#if !GKMD_WINDOWS
        if (PlatformInfo.IsLinux) return BluetoothLinuxScanner.IsSupported();
#endif
        if (!PlatformInfo.IsWindows) return false;
        IntPtr find = IntPtr.Zero;
        IntPtr radio = IntPtr.Zero;
        try
        {
            var p = new BluetoothFindRadioParams { DwSize = Marshal.SizeOf<BluetoothFindRadioParams>() };
            find = BluetoothFindFirstRadio(ref p, out radio);
            return find != IntPtr.Zero;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (radio != IntPtr.Zero) CloseHandle(radio);
            if (find != IntPtr.Zero) BluetoothFindRadioClose(find);
        }
    }

    /// <summary>
    /// Scans BLE advertisements for the GKME service UUID. Only phones with
    /// the Bluetooth → Connect GKME service running advertise it, so no
    /// pairing or classic inquiry is needed. With <paramref name="issueInquiry"/>
    /// false the scan is skipped (used while a BLE GATT session is active to
    /// avoid sharing the radio with scanning).
    /// </summary>
    public static List<BluetoothDeviceInfo> Scan(bool issueInquiry)
    {
        var results = new List<BluetoothDeviceInfo>();
        if (!issueInquiry) return results;
#if !GKMD_WINDOWS
        if (PlatformInfo.IsLinux)
        {
            try
            {
                results.AddRange(BluetoothLinuxScanner.Scan());
            }
            catch (Exception ex)
            {
                Log.Warn($"bluez: BLE scan failed: {ex.Message}");
            }
            results.Sort((a, b) =>
                string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
            return results;
        }
#endif
        if (!PlatformInfo.IsWindows) return results;
        try
        {
            var beacons = BluetoothLeBeaconScanner.Scan(TimeSpan.FromMilliseconds(2000));
            var seen = new HashSet<ulong>();
            foreach (var beacon in beacons)
            {
                if (beacon.BleAddress == 0 || string.IsNullOrWhiteSpace(beacon.LocalName))
                    continue;
                if (!seen.Add(beacon.BleAddress)) continue;
                results.Add(new BluetoothDeviceInfo(
                    beacon.BleAddress,
                    beacon.LocalName.Trim(),
                    ClassOfDevice: 0,
                    IsAuthenticated: false,
                    IsRemembered: false,
                    IsConnected: false,
                    BluetoothAddressType: beacon.AddressType));
            }
        }
        catch
        {
        }
        results.Sort((a, b) =>
            string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
        return results;
    }
}
