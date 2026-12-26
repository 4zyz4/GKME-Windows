#if !GKMD_WINDOWS
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tmds.DBus.Protocol;

namespace GKME.Core.Bluetooth;

/// <summary>
/// Linux Bluetooth GKME support over BlueZ D-Bus: BLE advertisement scanning
/// for discovery and a GATT client byte stream (TX notify / RX write) for the
/// data link. No classic Bluetooth, pairing or external tools are required.
/// </summary>
internal static class BlueZ
{
    public const string BusName = "org.bluez";
    public const string ObjectManagerInterface = "org.freedesktop.DBus.ObjectManager";
    public const string AdapterInterface = "org.bluez.Adapter1";
    public const string DeviceInterface = "org.bluez.Device1";
    public const string ServiceInterface = "org.bluez.GattService1";
    public const string CharacteristicInterface = "org.bluez.GattCharacteristic1";
    public const string PropertiesInterface = "org.freedesktop.DBus.Properties";

    public static async Task<DBusConnection> ConnectAsync(CancellationToken ct = default)
    {
        var address = DBusAddress.System;
        if (string.IsNullOrEmpty(address))
            throw new IOException("D-Bus system bus address is not available");
        var connection = new DBusConnection(address);
        try
        {
            await connection.ConnectAsync().AsTask().WaitAsync(ct).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public static async Task CallAsync(
        DBusConnection connection,
        string path,
        string @interface,
        string member,
        string signature = "",
        CancellationToken ct = default)
    {
        MessageBuffer message;
        using (var writer = connection.GetMessageWriter())
        {
            writer.WriteMethodCallHeader(
                destination: BusName,
                path: path,
                @interface: @interface,
                signature: signature,
                member: member);
            message = writer.CreateMessage();
        }
        await connection.CallMethodAsync(message).WaitAsync(ct).ConfigureAwait(false);
    }

    public static async Task<T> CallAsync<T>(
        DBusConnection connection,
        string path,
        string @interface,
        string member,
        string signature,
        MessageValueReader<T> reader,
        CancellationToken ct = default)
    {
        MessageBuffer message;
        using (var writer = connection.GetMessageWriter())
        {
            writer.WriteMethodCallHeader(
                destination: BusName,
                path: path,
                @interface: @interface,
                signature: signature,
                member: member);
            message = writer.CreateMessage();
        }
        return await connection.CallMethodAsync(message, reader, null)
            .WaitAsync(ct).ConfigureAwait(false);
    }

    public sealed class ManagedObjects
    {
        public Dictionary<string, Dictionary<string, Dictionary<string, VariantValue>>> Paths { get; } =
            new(StringComparer.Ordinal);
    }

    public static Task<ManagedObjects> GetManagedObjectsAsync(
        DBusConnection connection, CancellationToken ct = default)
        => CallAsync(
            connection,
            "/",
            ObjectManagerInterface,
            "GetManagedObjects",
            "",
            ReadManagedObjects,
            ct);

    private static ManagedObjects ReadManagedObjects(Message message, object? state)
    {
        var result = new ManagedObjects();
        var reader = message.GetBodyReader();
        var end = reader.ReadDictionaryStart();
        while (reader.HasNext(end))
        {
            string path = reader.ReadObjectPathAsString();
            var interfaces = new Dictionary<string, Dictionary<string, VariantValue>>(StringComparer.Ordinal);
            var ifaceEnd = reader.ReadDictionaryStart();
            while (reader.HasNext(ifaceEnd))
            {
                string iface = reader.ReadString();
                interfaces[iface] = reader.ReadDictionaryOfStringToVariantValue();
            }
            result.Paths[path] = interfaces;
        }
        return result;
    }

    public static string? FindAdapter(ManagedObjects objects)
    {
        foreach (var pair in objects.Paths)
        {
            if (pair.Value.ContainsKey(AdapterInterface)) return pair.Key;
        }
        return null;
    }

    public static string? GetString(
        IReadOnlyDictionary<string, VariantValue> properties, string key)
    {
        if (properties.TryGetValue(key, out var value) && value.Type == VariantValueType.String)
            return value.GetString();
        return null;
    }

    public static string? GetObjectPath(
        IReadOnlyDictionary<string, VariantValue> properties, string key)
    {
        if (properties.TryGetValue(key, out var value) &&
            value.Type == VariantValueType.ObjectPath)
            return value.GetObjectPathAsString();
        return null;
    }

    public static bool GetBool(
        IReadOnlyDictionary<string, VariantValue> properties, string key, bool fallback = false)
    {
        if (properties.TryGetValue(key, out var value) && value.Type == VariantValueType.Bool)
            return value.GetBool();
        return fallback;
    }

    public static ushort GetUInt16(
        IReadOnlyDictionary<string, VariantValue> properties, string key, ushort fallback)
    {
        if (properties.TryGetValue(key, out var value) && value.Type == VariantValueType.UInt16)
            return value.GetUInt16();
        return fallback;
    }

    public static string[] GetStringArray(
        IReadOnlyDictionary<string, VariantValue> properties, string key)
    {
        if (properties.TryGetValue(key, out var value) &&
            value.Type == VariantValueType.Array &&
            value.ItemType == VariantValueType.String)
        {
            return value.GetArray<string>();
        }
        return Array.Empty<string>();
    }

    public static bool TryParseAddress(string text, out ulong address)
    {
        address = 0;
        var parts = text.Split(':', '-');
        if (parts.Length != 6) return false;
        foreach (var part in parts)
        {
            if (part.Length == 0 || part.Length > 2) return false;
            if (!byte.TryParse(part, System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out byte value))
                return false;
            address = (address << 8) | value;
        }
        return true;
    }
}

internal static class BluetoothLinuxScanner
{
    public static bool IsSupported()
    {
        try
        {
            var objects = Task.Run(async () =>
            {
                using var connection = await BlueZ.ConnectAsync().ConfigureAwait(false);
                return await BlueZ.GetManagedObjectsAsync(connection).ConfigureAwait(false);
            }).WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
            return BlueZ.FindAdapter(objects) != null;
        }
        catch
        {
            return false;
        }
    }

    public static List<BluetoothDeviceInfo> Scan()
    {
        try
        {
            return Task.Run(ScanAsync)
                .WaitAsync(TimeSpan.FromSeconds(8))
                .GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Log.Warn($"bluez: BLE scan failed: {ex.Message}");
            return new List<BluetoothDeviceInfo>();
        }
    }

    private static int _startDiscoveryErrorLogged;

    private static async Task<List<BluetoothDeviceInfo>> ScanAsync()
    {
        using var connection = await BlueZ.ConnectAsync().ConfigureAwait(false);
        var initial = await BlueZ.GetManagedObjectsAsync(connection).ConfigureAwait(false);
        string? adapter = BlueZ.FindAdapter(initial);
        if (adapter == null) return new List<BluetoothDeviceInfo>();

        bool started = false;
        try
        {
            try
            {
                MessageBuffer filterMessage;
                using (var writer = connection.GetMessageWriter())
                {
                    writer.WriteMethodCallHeader(
                        destination: BlueZ.BusName,
                        path: adapter,
                        @interface: BlueZ.AdapterInterface,
                        signature: "a{sv}",
                        member: "SetDiscoveryFilter");
                    writer.WriteDictionary(new Dictionary<string, VariantValue>
                    {
                        ["Transport"] = "le",
                        ["DuplicateData"] = true,
                    });
                    filterMessage = writer.CreateMessage();
                }
                await connection.CallMethodAsync(filterMessage).ConfigureAwait(false);
            }
            catch
            {
                // Older BlueZ: still try plain StartDiscovery below.
            }

            try
            {
                await BlueZ.CallAsync(
                    connection, adapter, BlueZ.AdapterInterface, "StartDiscovery")
                    .ConfigureAwait(false);
                started = true;
                await Task.Delay(2000).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (Interlocked.Exchange(ref _startDiscoveryErrorLogged, 1) == 0)
                    Log.Warn($"bluez: StartDiscovery failed: {ex.Message}");
            }

            var objects = await BlueZ.GetManagedObjectsAsync(connection).ConfigureAwait(false);
            var results = new List<BluetoothDeviceInfo>();
            string serviceUuid = BluetoothGkmeProtocol.ServiceUuid.ToString();
            foreach (var pair in objects.Paths)
            {
                if (!pair.Value.TryGetValue(BlueZ.DeviceInterface, out var props)) continue;
                var uuids = BlueZ.GetStringArray(props, "UUIDs");
                if (!uuids.Any(u => string.Equals(u, serviceUuid, StringComparison.OrdinalIgnoreCase)))
                    continue;
                var addressText = BlueZ.GetString(props, "Address");
                if (string.IsNullOrWhiteSpace(addressText) ||
                    !BlueZ.TryParseAddress(addressText!, out ulong address))
                    continue;
                string name = BlueZ.GetString(props, "Name")
                              ?? BlueZ.GetString(props, "Alias")
                              ?? addressText!;
                string addressTypeText = BlueZ.GetString(props, "AddressType") ?? "public";
                int addressType = string.Equals(addressTypeText, "random", StringComparison.OrdinalIgnoreCase)
                    ? 1
                    : 0;
                results.Add(new BluetoothDeviceInfo(
                    address,
                    name.Trim(),
                    ClassOfDevice: 0,
                    IsAuthenticated: false,
                    IsRemembered: false,
                    IsConnected: BlueZ.GetBool(props, "Connected"),
                    BluetoothAddressType: addressType));
            }
            results.Sort((a, b) =>
                string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
            return results;
        }
        finally
        {
            if (started)
            {
                try
                {
                    await BlueZ.CallAsync(
                        connection, adapter, BlueZ.AdapterInterface, "StopDiscovery")
                        .WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                }
                catch
                {
                }
            }
        }
    }
}

internal static class BluetoothLinuxGatt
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
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        var ct = timeoutCts.Token;

        DBusConnection? connection = null;
        LinuxBluetoothGattStream? stream = null;
        string? devicePath = null;
        bool connected = false;
        try
        {
            connection = await BlueZ.ConnectAsync(ct).ConfigureAwait(false);
            var addressText = BluetoothNative.FormatAddress(address);

            var objects = await BlueZ.GetManagedObjectsAsync(connection, ct).ConfigureAwait(false);
            bool alreadyConnected = false;
            foreach (var pair in objects.Paths)
            {
                if (!pair.Value.TryGetValue(BlueZ.DeviceInterface, out var props)) continue;
                if (!string.Equals(BlueZ.GetString(props, "Address"), addressText,
                        StringComparison.OrdinalIgnoreCase))
                    continue;
                devicePath = pair.Key;
                alreadyConnected = BlueZ.GetBool(props, "Connected");
                break;
            }
            if (devicePath == null)
                throw new IOException($"BlueZ device {addressText} not found; scan again first");

            if (!alreadyConnected)
            {
                await BlueZ.CallAsync(connection, devicePath, BlueZ.DeviceInterface, "Connect", "", ct)
                    .ConfigureAwait(false);
                connected = true;
            }

            string serviceUuidText = serviceUuid.ToString();
            string txUuidText = txUuid.ToString();
            string rxUuidText = rxUuid.ToString();
            string? txPath = null;
            string? rxPath = null;

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                objects = await BlueZ.GetManagedObjectsAsync(connection, ct).ConfigureAwait(false);
                string? servicePath = null;
                foreach (var pair in objects.Paths)
                {
                    if (!pair.Value.TryGetValue(BlueZ.ServiceInterface, out var serviceProps)) continue;
                    if (string.Equals(BlueZ.GetString(serviceProps, "UUID"), serviceUuidText,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        servicePath = pair.Key;
                        break;
                    }
                }
                if (servicePath != null)
                {
                    foreach (var pair in objects.Paths)
                    {
                        if (!pair.Value.TryGetValue(BlueZ.CharacteristicInterface, out var props)) continue;
                        if (!string.Equals(BlueZ.GetObjectPath(props, "Service"), servicePath,
                                StringComparison.Ordinal))
                            continue;
                        var uuid = BlueZ.GetString(props, "UUID");
                        if (string.Equals(uuid, txUuidText, StringComparison.OrdinalIgnoreCase))
                            txPath = pair.Key;
                        else if (string.Equals(uuid, rxUuidText, StringComparison.OrdinalIgnoreCase))
                            rxPath = pair.Key;
                    }
                }
                if (txPath != null && rxPath != null) break;
                await Task.Delay(200, ct).ConfigureAwait(false);
            }

            // Re-read properties now that GATT discovery is complete so the
            // negotiated MTU and characteristic flags are available.
            objects = await BlueZ.GetManagedObjectsAsync(connection, ct).ConfigureAwait(false);
            ushort rxMtu = 23;
            ushort txMtu = 23;
            bool writeWithoutResponse = true;
            if (objects.Paths.TryGetValue(rxPath, out var rxIfaces) &&
                rxIfaces.TryGetValue(BlueZ.CharacteristicInterface, out var rxProps))
            {
                rxMtu = BlueZ.GetUInt16(rxProps, "MTU", 23);
                var flags = BlueZ.GetStringArray(rxProps, "Flags");
                writeWithoutResponse = flags.Any(f =>
                    string.Equals(f, "write-without-response", StringComparison.OrdinalIgnoreCase));
            }
            if (objects.Paths.TryGetValue(txPath, out var txIfaces) &&
                txIfaces.TryGetValue(BlueZ.CharacteristicInterface, out var txProps))
            {
                txMtu = BlueZ.GetUInt16(txProps, "MTU", 23);
            }

            stream = new LinuxBluetoothGattStream(
                connection, devicePath, txPath, rxPath, txMtu, rxMtu, writeWithoutResponse,
                disconnectOnDispose: connected);
            connection = null; // owned by the stream
            await stream.StartNotifyAsync(ct).ConfigureAwait(false);
            Log.Info($"bluetooth: BlueZ BLE GATT connected to {addressText}, " +
                     $"mtu tx={txMtu} rx={rxMtu}");
            return stream;
        }
        catch
        {
            if (stream != null)
            {
                stream.Dispose();
            }
            else if (connection != null)
            {
                if (connected && devicePath != null)
                {
                    try
                    {
                        await BlueZ.CallAsync(
                            connection, devicePath, BlueZ.DeviceInterface, "Disconnect")
                            .WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                    }
                    catch
                    {
                    }
                }
                try { connection.Dispose(); } catch { }
            }
            throw;
        }
    }
}

internal sealed class LinuxBluetoothGattStream : Stream
{
    private readonly DBusConnection _connection;
    private readonly string _devicePath;
    private readonly string _txPath;
    private readonly string _rxPath;
    private readonly int _writeChunkSize;
    private readonly int _notifyChunkSize;
    private readonly bool _writeWithoutResponse;
    private readonly bool _disconnectOnDispose;

    private readonly ConcurrentQueue<byte[]> _rxChunks = new();
    private readonly SemaphoreSlim _rxAvailable = new(0, int.MaxValue);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly object _pendingLock = new();
    private readonly List<byte> _pending = new();
    private byte[] _current = Array.Empty<byte>();
    private int _currentOffset;
    private int _disposed;
    private IDisposable? _txWatcher;
    private IDisposable? _deviceWatcher;

    public LinuxBluetoothGattStream(
        DBusConnection connection,
        string devicePath,
        string txPath,
        string rxPath,
        int txMtu,
        int rxMtu,
        bool writeWithoutResponse,
        bool disconnectOnDispose)
    {
        _connection = connection;
        _devicePath = devicePath;
        _txPath = txPath;
        _rxPath = rxPath;
        // GATT attribute values are capped at 512 bytes even with MTU 517.
        _writeChunkSize = Math.Min(512, Math.Max(20, rxMtu - 3));
        _notifyChunkSize = Math.Min(512, Math.Max(20, txMtu - 3));
        _writeWithoutResponse = writeWithoutResponse;
        _disconnectOnDispose = disconnectOnDispose;
    }

    public override bool CanRead => Volatile.Read(ref _disposed) == 0;
    public override bool CanWrite => Volatile.Read(ref _disposed) == 0;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public async Task StartNotifyAsync(CancellationToken ct = default)
    {
        _txWatcher = await _connection.WatchSignalAsync(
            sender: null!,
            path: _txPath,
            @interface: BlueZ.PropertiesInterface,
            signal: "PropertiesChanged",
            reader: ReadValueProperty,
            handler: OnTxNotification,
            flags: ObserverFlags.None,
            emitOnCapturedContext: false,
            state: null).ConfigureAwait(false);

        _deviceWatcher = await _connection.WatchSignalAsync(
            sender: null!,
            path: _devicePath,
            @interface: BlueZ.PropertiesInterface,
            signal: "PropertiesChanged",
            reader: ReadConnectedProperty,
            handler: OnDevicePropertiesChanged,
            flags: ObserverFlags.None,
            emitOnCapturedContext: false,
            state: null).ConfigureAwait(false);

        await BlueZ.CallAsync(
            _connection,
            _txPath,
            BlueZ.CharacteristicInterface,
            "StartNotify",
            "",
            ct).ConfigureAwait(false);
    }

    private static byte[]? ReadValueProperty(Message message, object? state)
    {
        try
        {
            var reader = message.GetBodyReader();
            string iface = reader.ReadString();
            if (!string.Equals(iface, BlueZ.CharacteristicInterface, StringComparison.Ordinal))
                return null;
            var properties = reader.ReadDictionaryOfStringToVariantValue();
            if (properties.TryGetValue("Value", out var value) &&
                value.Type == VariantValueType.Array &&
                value.ItemType == VariantValueType.Byte)
            {
                // GetArray may return a view into the D-Bus message buffer; the
                // message is disposed when this callback returns, so copy it
                // before queueing for the reader loop.
                var bytes = value.GetArray<byte>();
                return bytes.Length == 0 ? Array.Empty<byte>() : (byte[])bytes.Clone();
            }
        }
        catch
        {
        }
        return null;
    }

    private static bool? ReadConnectedProperty(Message message, object? state)
    {
        try
        {
            var reader = message.GetBodyReader();
            string iface = reader.ReadString();
            if (!string.Equals(iface, BlueZ.DeviceInterface, StringComparison.Ordinal))
                return null;
            var properties = reader.ReadDictionaryOfStringToVariantValue();
            if (properties.TryGetValue("Connected", out var value) &&
                value.Type == VariantValueType.Bool)
            {
                return value.GetBool();
            }
        }
        catch
        {
        }
        return null;
    }

    private ValueTask OnTxNotification(Notification<byte[]?> notification)
    {
        if (notification.HasValue && notification.Value is { Length: > 0 } bytes &&
            Volatile.Read(ref _disposed) == 0)
        {
            _rxChunks.Enqueue(bytes);
            try { _rxAvailable.Release(); } catch { }
        }
        return default;
    }

    private ValueTask OnDevicePropertiesChanged(Notification<bool?> notification)
    {
        if (notification.HasValue && notification.Value == false)
            CloseFromRemote();
        return default;
    }

    private void CloseFromRemote()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _rxAvailable.Release(); } catch { }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (offset < 0 || count < 0 || offset + count > buffer.Length)
            throw new ArgumentOutOfRangeException();
        return Read(buffer.AsSpan(offset, count));
    }

    public override int Read(Span<byte> buffer)
    {
        if (buffer.IsEmpty) return 0;
        while (_currentOffset >= _current.Length)
        {
            if (!TryDequeueChunk())
            {
                if (Volatile.Read(ref _disposed) != 0) return 0;
                _rxAvailable.Wait();
            }
        }
        int n = Math.Min(buffer.Length, _current.Length - _currentOffset);
        _current.AsSpan(_currentOffset, n).CopyTo(buffer);
        _currentOffset += n;
        return n;
    }

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.IsEmpty) return 0;
        while (_currentOffset >= _current.Length)
        {
            if (!TryDequeueChunk())
            {
                if (Volatile.Read(ref _disposed) != 0) return 0;
                await _rxAvailable.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        int n = Math.Min(buffer.Length, _current.Length - _currentOffset);
        _current.AsSpan(_currentOffset, n).CopyTo(buffer.Span);
        _currentOffset += n;
        return n;
    }

    private bool TryDequeueChunk()
    {
        while (_rxChunks.TryDequeue(out var chunk))
        {
            if (chunk.Length == 0) continue;
            _current = chunk;
            _currentOffset = 0;
            return true;
        }
        return false;
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (offset < 0 || count < 0 || offset + count > buffer.Length)
            throw new ArgumentOutOfRangeException();
        if (count == 0) return;
        lock (_pendingLock)
        {
            for (int i = 0; i < count; i++) _pending.Add(buffer[offset + i]);
        }
    }

    public override ValueTask WriteAsync(
        ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.IsEmpty) return ValueTask.CompletedTask;
        cancellationToken.ThrowIfCancellationRequested();
        lock (_pendingLock) _pending.AddRange(buffer.ToArray());
        return ValueTask.CompletedTask;
    }

    public override void Flush()
    {
        FlushAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    public override async Task FlushAsync(CancellationToken cancellationToken)
    {
        byte[] data;
        lock (_pendingLock)
        {
            if (_pending.Count == 0) return;
            data = _pending.ToArray();
            _pending.Clear();
        }
        await WriteAllAsync(data, cancellationToken).ConfigureAwait(false);
    }

    private async Task WriteAllAsync(byte[] data, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) != 0)
            throw new ObjectDisposedException(nameof(LinuxBluetoothGattStream));
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            int offset = 0;
            while (offset < data.Length)
            {
                if (Volatile.Read(ref _disposed) != 0)
                    throw new ObjectDisposedException(nameof(LinuxBluetoothGattStream));
                int n = Math.Min(_writeChunkSize, data.Length - offset);
                var chunk = new byte[n];
                Array.Copy(data, offset, chunk, 0, n);
                MessageBuffer writeMessage;
                using (var writer = _connection.GetMessageWriter())
                {
                    writer.WriteMethodCallHeader(
                        destination: BlueZ.BusName,
                        path: _rxPath,
                        @interface: BlueZ.CharacteristicInterface,
                        signature: "aya{sv}",
                        member: "WriteValue");
                    writer.WriteArray(chunk);
                    writer.WriteDictionary(new Dictionary<string, VariantValue>
                    {
                        ["type"] = _writeWithoutResponse ? "command" : "request",
                    });
                    writeMessage = writer.CreateMessage();
                }
                await _connection.CallMethodAsync(writeMessage)
                    .WaitAsync(cancellationToken).ConfigureAwait(false);
                offset += n;
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            base.Dispose(disposing);
            return;
        }
        try { _txWatcher?.Dispose(); } catch { }
        try { _deviceWatcher?.Dispose(); } catch { }
        _txWatcher = null;
        _deviceWatcher = null;
        try { _rxAvailable.Release(); } catch { }
        lock (_pendingLock) _pending.Clear();
        if (disposing)
        {
            if (_disconnectOnDispose)
            {
                try
                {
                    using var writer = _connection.GetMessageWriter();
                    writer.WriteMethodCallHeader(
                        destination: BlueZ.BusName,
                        path: _devicePath,
                        @interface: BlueZ.DeviceInterface,
                        signature: "",
                        member: "Disconnect");
                    _connection.CallMethodAsync(writer.CreateMessage()).Wait(TimeSpan.FromSeconds(1));
                }
                catch
                {
                }
            }
            try { _connection.Dispose(); } catch { }
            try { _rxAvailable.Dispose(); } catch { }
            try { _writeLock.Dispose(); } catch { }
        }
        base.Dispose(disposing);
    }
}
#endif
