#if GKMD_WINDOWS
#pragma warning disable CA1416 // guarded by PlatformInfo.IsWindows and only compiled for Windows
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Security.Cryptography;
using Windows.Storage.Streams;

namespace GKME.Core.Bluetooth;

/// <summary>
/// Stream over a BLE GATT connection to the Android GKME GATT server.
/// Incoming bytes arrive as notifications on the TX characteristic; outgoing
/// bytes are chunked to the negotiated ATT MTU and written to RX with Write
/// Without Response. Writes are buffered until Flush so one protocol frame is
/// sent back-to-back without an extra ATT round-trip for the 5-byte header.
/// </summary>
internal sealed class BluetoothGattStream : Stream
{
    private const int MinChunkSize = 20;
    // GATT attribute values are capped at 512 bytes even when the ATT MTU
    // allows a 514-byte payload (MTU 517).
    private const int MaxAttributeValueSize = 512;

    private readonly BluetoothLEDevice _device;
    private readonly GattSession? _session;
    private readonly GattDeviceService _service;
    private readonly GattCharacteristic _tx;
    private readonly GattCharacteristic _rx;
    private readonly bool _writeWithoutResponse;

    private readonly ConcurrentQueue<byte[]> _rxChunks = new();
    private readonly SemaphoreSlim _rxAvailable = new(0, int.MaxValue);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly object _pendingLock = new();
    private readonly List<byte> _pending = new();
    private byte[] _current = Array.Empty<byte>();
    private int _currentOffset;
    private int _disposed;

    public BluetoothGattStream(
        BluetoothLEDevice device,
        GattSession? session,
        GattDeviceService service,
        GattCharacteristic tx,
        GattCharacteristic rx)
    {
        _device = device;
        _session = session;
        _service = service;
        _tx = tx;
        _rx = rx;
        _writeWithoutResponse =
            (rx.CharacteristicProperties & GattCharacteristicProperties.WriteWithoutResponse) != 0;

        _tx.ValueChanged += OnTxValueChanged;
        _device.ConnectionStatusChanged += OnConnectionStatusChanged;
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

    private int CurrentChunkSize()
    {
        int pdu = 23;
        try
        {
            if (_session != null) pdu = _session.MaxPduSize;
        }
        catch
        {
        }
        return Math.Min(MaxAttributeValueSize, Math.Max(MinChunkSize, pdu - 3));
    }

    private void OnTxValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        try
        {
            var buffer = args.CharacteristicValue;
            if (buffer.Length == 0) return;
            using var reader = DataReader.FromBuffer(buffer);
            var bytes = new byte[reader.UnconsumedBufferLength];
            reader.ReadBytes(bytes);
            if (bytes.Length == 0) return;
            if (Volatile.Read(ref _disposed) != 0) return;
            _rxChunks.Enqueue(bytes);
            _rxAvailable.Release();
        }
        catch
        {
        }
    }

    private void OnConnectionStatusChanged(BluetoothLEDevice sender, object args)
    {
        try
        {
            if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected)
                CloseFromRemote();
        }
        catch
        {
        }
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
        lock (_pendingLock)
        {
            _pending.AddRange(buffer.ToArray());
        }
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
            throw new ObjectDisposedException(nameof(BluetoothGattStream));
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            int offset = 0;
            while (offset < data.Length)
            {
                if (Volatile.Read(ref _disposed) != 0)
                    throw new ObjectDisposedException(nameof(BluetoothGattStream));
                int n = Math.Min(CurrentChunkSize(), data.Length - offset);
                var slice = new byte[n];
                Array.Copy(data, offset, slice, 0, n);
                var buffer = CryptographicBuffer.CreateFromByteArray(slice);
                GattCommunicationStatus status;
                if (_writeWithoutResponse)
                {
                    var result = await _rx
                        .WriteValueWithResultAsync(buffer, GattWriteOption.WriteWithoutResponse)
                        .AsTask(cancellationToken)
                        .ConfigureAwait(false);
                    status = result.Status;
                }
                else
                {
                    status = await _rx
                        .WriteValueAsync(buffer, GattWriteOption.WriteWithResponse)
                        .AsTask(cancellationToken)
                        .ConfigureAwait(false);
                }
                if (status != GattCommunicationStatus.Success)
                    throw new IOException($"BLE GATT write failed ({status})");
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
        try { _tx.ValueChanged -= OnTxValueChanged; } catch { }
        try { _device.ConnectionStatusChanged -= OnConnectionStatusChanged; } catch { }
        try { _rxAvailable.Release(); } catch { }
        lock (_pendingLock) _pending.Clear();
        if (disposing)
        {
            try { _service.Dispose(); } catch { }
            try { _session?.Dispose(); } catch { }
            try { _device.Dispose(); } catch { }
            try { _rxAvailable.Dispose(); } catch { }
            try { _writeLock.Dispose(); } catch { }
        }
        base.Dispose(disposing);
    }
}
#endif
