using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

#if GKMD_WINDOWS
#pragma warning disable CA1416 // guarded by PlatformInfo.IsWindows and only compiled for Windows
using Windows.Devices.Bluetooth.Advertisement;
#endif

namespace GKME.Core.Bluetooth;

/// <summary>
/// A connectable BLE advertisement carrying the GKME GATT service UUID. The
/// Android app advertises it while its Bluetooth → Connect GKME service is
/// running, so the controlled device can discover a GKME phone without pairing
/// or classic Bluetooth and then open the GATT data link to it.
/// </summary>
public sealed record BluetoothLeBeacon(
    string LocalName,
    ulong BleAddress,
    short Rssi,
    DateTime LastSeen,
    int AddressType = 0);

/// <summary>
/// Collects BLE advertisements carrying the GKME service UUID. Only used on
/// Windows; other platforms return an empty list.
/// </summary>
public static class BluetoothLeBeaconScanner
{
    private static readonly Guid ServiceUuid = BluetoothGkmeProtocol.ServiceUuid;

    public static IReadOnlyList<BluetoothLeBeacon> Scan(TimeSpan duration)
    {
        if (!PlatformInfo.IsWindows || duration <= TimeSpan.Zero)
            return Array.Empty<BluetoothLeBeacon>();
#if GKMD_WINDOWS
        try
        {
            return ScanWindows(duration);
        }
        catch
        {
            return Array.Empty<BluetoothLeBeacon>();
        }
#else
        return Array.Empty<BluetoothLeBeacon>();
#endif
    }

#if GKMD_WINDOWS
    private sealed class BeaconState
    {
        public string? LocalName;
        public bool IsGkme;
        public short Rssi;
        public DateTime LastSeen;
        public int AddressType;
    }

    private static IReadOnlyList<BluetoothLeBeacon> ScanWindows(TimeSpan duration)
    {
        var states = new ConcurrentDictionary<ulong, BeaconState>();
        var watcher = new BluetoothLEAdvertisementWatcher
        {
            ScanningMode = BluetoothLEScanningMode.Active,
        };

        void OnReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
        {
            try
            {
                var advertisement = args.Advertisement;
                var state = states.GetOrAdd(args.BluetoothAddress, _ => new BeaconState());
                lock (state)
                {
                    state.AddressType = (int)args.BluetoothAddressType;
                    if (!string.IsNullOrWhiteSpace(advertisement.LocalName))
                        state.LocalName = advertisement.LocalName.Trim();
                    bool isGkme = false;
                    foreach (var uuid in advertisement.ServiceUuids)
                    {
                        if (uuid == ServiceUuid)
                        {
                            isGkme = true;
                            break;
                        }
                    }
                    if (isGkme)
                    {
                        state.IsGkme = true;
                        state.Rssi = args.RawSignalStrengthInDBm;
                        state.LastSeen = DateTime.UtcNow;
                    }
                }
            }
            catch
            {
            }
        }

        watcher.Received += OnReceived;
        try
        {
            watcher.Start();
            Thread.Sleep(duration);
            watcher.Stop();
        }
        finally
        {
            watcher.Received -= OnReceived;
        }

        var result = new List<BluetoothLeBeacon>();
        foreach (var pair in states)
        {
            lock (pair.Value)
            {
                if (!pair.Value.IsGkme || string.IsNullOrWhiteSpace(pair.Value.LocalName))
                    continue;
                result.Add(new BluetoothLeBeacon(
                    pair.Value.LocalName!,
                    pair.Key,
                    pair.Value.Rssi,
                    pair.Value.LastSeen,
                    pair.Value.AddressType));
            }
        }
        return result;
    }
#endif
}

#if GKMD_WINDOWS
#pragma warning restore CA1416
#endif
