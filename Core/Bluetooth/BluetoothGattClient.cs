#if GKMD_WINDOWS
#pragma warning disable CA1416 // guarded by PlatformInfo.IsWindows and only compiled for Windows
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace GKME.Core.Bluetooth;

/// <summary>
/// Opens a BLE GATT connection to the Android GKME GATT server and returns a
/// byte stream carrying the shared protobuf framing. No pairing or classic
/// Bluetooth connection is involved.
/// </summary>
public static class BluetoothGattClient
{
    public static async Task<Stream> ConnectAsync(
        ulong address,
        int addressType,
        Guid serviceUuid,
        Guid txUuid,
        Guid rxUuid,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (!PlatformInfo.IsWindows)
            throw new PlatformNotSupportedException("Bluetooth GKME is only supported on Windows.");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        var ct = timeoutCts.Token;

        BluetoothLEDevice? device = null;
        GattSession? session = null;
        GattDeviceService? service = null;
        BluetoothGattStream? stream = null;
        try
        {
            var deviceOp = BluetoothLEDevice.FromBluetoothAddressAsync(
                address, (BluetoothAddressType)addressType);
            device = await deviceOp.AsTask(ct).ConfigureAwait(false);
            if (device == null)
                throw new IOException($"BLE device {BluetoothNative.FormatAddress(address)} not found");

            session = await GattSession
                .FromDeviceIdAsync(device.BluetoothDeviceId)
                .AsTask(ct)
                .ConfigureAwait(false);
            if (session != null) session.MaintainConnection = true;

            var services = await device
                .GetGattServicesForUuidAsync(serviceUuid, BluetoothCacheMode.Uncached)
                .AsTask(ct)
                .ConfigureAwait(false);
            if (services.Status != GattCommunicationStatus.Success || services.Services.Count == 0)
            {
                throw new IOException(
                    $"BLE GATT service {serviceUuid} not found (status={services.Status})");
            }
            service = services.Services[0];

            var txResult = await service
                .GetCharacteristicsForUuidAsync(txUuid, BluetoothCacheMode.Uncached)
                .AsTask(ct)
                .ConfigureAwait(false);
            if (txResult.Status != GattCommunicationStatus.Success || txResult.Characteristics.Count == 0)
                throw new IOException($"BLE GATT TX characteristic not found (status={txResult.Status})");
            var tx = txResult.Characteristics[0];

            var rxResult = await service
                .GetCharacteristicsForUuidAsync(rxUuid, BluetoothCacheMode.Uncached)
                .AsTask(ct)
                .ConfigureAwait(false);
            if (rxResult.Status != GattCommunicationStatus.Success || rxResult.Characteristics.Count == 0)
                throw new IOException($"BLE GATT RX characteristic not found (status={rxResult.Status})");
            var rx = rxResult.Characteristics[0];

            stream = new BluetoothGattStream(device, session, service, tx, rx);
            int maxPdu = 23;
            try { if (session != null) maxPdu = session.MaxPduSize; } catch { }

            var notifyStatus = await tx
                .WriteClientCharacteristicConfigurationDescriptorAsync(
                    GattClientCharacteristicConfigurationDescriptorValue.Notify)
                .AsTask(ct)
                .ConfigureAwait(false);
            if (notifyStatus != GattCommunicationStatus.Success)
                throw new IOException($"BLE GATT notify subscription failed (status={notifyStatus})");

            Log.Info($"bluetooth: BLE GATT connected to {BluetoothNative.FormatAddress(address)}, " +
                     $"maxPdu={maxPdu}, chunk={Math.Max(20, maxPdu - 3)}");
            device = null;
            session = null;
            service = null;
            return stream;
        }
        catch
        {
            stream?.Dispose();
            try { service?.Dispose(); } catch { }
            try { session?.Dispose(); } catch { }
            try { device?.Dispose(); } catch { }
            throw;
        }
    }
}
#else
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace GKME.Core.Bluetooth;

public static class BluetoothGattClient
{
    public static Task<Stream> ConnectAsync(
        ulong address,
        int addressType,
        Guid serviceUuid,
        Guid txUuid,
        Guid rxUuid,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
        => BluetoothLinuxGatt.ConnectAsync(
            address, addressType, serviceUuid, txUuid, rxUuid, timeout, cancellationToken);
}
#endif
