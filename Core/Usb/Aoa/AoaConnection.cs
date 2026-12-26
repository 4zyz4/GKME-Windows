using System.Buffers;
using System.Runtime.InteropServices;
using GamepadEmu.Protocol;
using Google.Protobuf;

namespace GKME.Core.Usb.Aoa;

/// <summary>
/// One AOA bulk link. Frames are byte-identical to the ADB transport:
/// <c>[4-byte big-endian length][1-byte type][protobuf payload]</c>, length
/// counting the type byte plus the payload. Bulk transfers are a byte stream,
/// not packets, so received data is reassembled before each protobuf is parsed.
/// </summary>
public sealed class AoaConnection : IDisposable
{
    private const int MaxFrameBytes = 16 * 1024 * 1024;
    private const int ReadBufferBytes = 64 * 1024;

    private readonly IntPtr _handle;
    private readonly int _interfaceNumber;
    private readonly byte _bulkIn;
    private readonly byte _bulkOut;
    private readonly Action _releaseInterface;
    private readonly object _sendLock = new();
    private readonly object _rxLock = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly byte[] _readBuffer = new byte[ReadBufferBytes];
    private byte[] _accumulator = new byte[ReadBufferBytes];
    private GCHandle _readPin;
    private Thread? _readThread;
    private int _accumulatorCount;
    private int _closed;
    private int _disposed;
    private bool _receivedAny;

    public event Action<ClientToServer>? OnClientToServer;
    public event Action<GamepadInput>? OnGamepadInput;
    public event Action? OnClosed;

    public AoaConnection(IntPtr handle, int interfaceNumber, byte bulkIn, byte bulkOut, Action releaseInterface)
    {
        _handle = handle;
        _interfaceNumber = interfaceNumber;
        _bulkIn = bulkIn;
        _bulkOut = bulkOut;
        _releaseInterface = releaseInterface;
    }

    public int InterfaceNumber => _interfaceNumber;
    public byte BulkIn => _bulkIn;
    public byte BulkOut => _bulkOut;

    public void Start()
    {
        _readPin = GCHandle.Alloc(_readBuffer, GCHandleType.Pinned);
        _readThread = new Thread(ReadLoop)
        {
            IsBackground = true,
            Name = "GkmeAoaRx",
            Priority = ThreadPriority.AboveNormal,
        };
        _readThread.Start();
    }

    public Task SendAsync(byte type, byte[] payload)
    {
        if (Volatile.Read(ref _closed) != 0) return Task.CompletedTask;
        if (payload.Length + 1 > MaxFrameBytes) return Task.CompletedTask;

        int length = 5 + payload.Length;
        byte[] frame = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            int bodyLength = 1 + payload.Length;
            frame[0] = (byte)(bodyLength >> 24);
            frame[1] = (byte)(bodyLength >> 16);
            frame[2] = (byte)(bodyLength >> 8);
            frame[3] = (byte)bodyLength;
            frame[4] = type;
            Buffer.BlockCopy(payload, 0, frame, 5, payload.Length);

            lock (_sendLock)
            {
                if (Volatile.Read(ref _closed) == 0) SendFrame(frame, length);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(frame);
        }
        return Task.CompletedTask;
    }

    /// <summary>Serialises <paramref name="message"/> directly into one pooled
    /// stream frame, without the intermediate payload array.</summary>
    public Task SendAsync(byte type, IMessage message)
    {
        if (Volatile.Read(ref _closed) != 0) return Task.CompletedTask;
        if (message.CalculateSize() + 1 > MaxFrameBytes) return Task.CompletedTask;

        byte[] frame;
        int length;
        try { frame = ProtoFrame.RentStream(type, message, out length); }
        catch { return Task.CompletedTask; }

        try
        {
            lock (_sendLock)
            {
                if (Volatile.Read(ref _closed) == 0) SendFrame(frame, length);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(frame);
        }
        return Task.CompletedTask;
    }

    private unsafe void SendFrame(byte[] frame, int length)
    {
        fixed (byte* p = frame)
        {
            int sent = 0;
            int stallRetries = 0;
            while (sent < length)
            {
                var result = LibUsb.libusb_bulk_transfer(
                    _handle, _bulkOut, (IntPtr)(p + sent), length - sent, out var transferred, 1500);
                if (result != LibUsb.Success)
                {
                    if (result == LibUsb.ErrorPipe && stallRetries++ < 50)
                    {
                        // The phone's app has not opened the accessory yet
                        // (permission prompt / cold start). Wait instead of
                        // busy-spinning the endpoint.
                        LibUsb.libusb_clear_halt(_handle, _bulkOut);
                        Thread.Sleep(200);
                        continue;
                    }
                    Log.Warn($"AOA: bulk OUT failed: {LibUsb.ErrorName(result)}");
                    break;
                }
                if (transferred <= 0) break;
                sent += transferred;
            }
        }
    }

    private void ReadLoop()
    {
        var pin = _readPin.AddrOfPinnedObject();
        int pipeRetries = 0;
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var result = LibUsb.libusb_bulk_transfer(
                    _handle, _bulkIn, pin, _readBuffer.Length, out var transferred, 500);

                if (result == LibUsb.Success && transferred > 0)
                {
                    pipeRetries = 0;
                    Append(_readBuffer, transferred);
                    continue;
                }
                if (result == LibUsb.Success || result == LibUsb.ErrorTimeout)
                    continue;

                if (result == LibUsb.ErrorPipe)
                {
                    // The phone's app has not opened the accessory yet (the
                    // permission prompt is still on screen), or it restarted
                    // the stream. Wait it out for a while.
                    if (!_receivedAny && pipeRetries++ < 60)
                    {
                        if (_cts.IsCancellationRequested) break;
                        LibUsb.libusb_clear_halt(_handle, _bulkIn);
                        Thread.Sleep(200);
                        continue;
                    }
                    Log.Warn($"AOA: bulk IN stalled ({LibUsb.ErrorName(result)})");
                    break;
                }
                if (result == LibUsb.ErrorNoDevice ||
                    result == LibUsb.ErrorIo ||
                    result == LibUsb.ErrorNotFound ||
                    result == LibUsb.ErrorAccess)
                {
                    Log.Info($"AOA: device gone ({LibUsb.ErrorName(result)})");
                    break;
                }
                Log.Warn($"AOA: bulk IN failed: {LibUsb.ErrorName(result)}");
                break;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"AOA: receive loop stopped: {ex.Message}");
        }
        finally
        {
            // The pinned read buffer belongs to this thread; free it here so a
            // concurrent Dispose can never free memory libusb is still writing.
            if (_readPin.IsAllocated)
            {
                try { _readPin.Free(); } catch { }
            }
            if (Interlocked.Exchange(ref _closed, 1) == 0)
            {
                try { OnClosed?.Invoke(); } catch { }
            }
        }
    }

    private void Append(byte[] data, int count)
    {
        lock (_rxLock)
        {
            if (_accumulatorCount + count > _accumulator.Length)
            {
                var wanted = _accumulatorCount + count + 4096;
                if (wanted > MaxFrameBytes) wanted = MaxFrameBytes;
                if (wanted <= _accumulator.Length) return;
                Array.Resize(ref _accumulator, wanted);
            }
            Buffer.BlockCopy(data, 0, _accumulator, _accumulatorCount, count);
            _accumulatorCount += count;

            int offset = 0;
            while (_accumulatorCount - offset >= 4)
            {
                int length = (_accumulator[offset] << 24) | (_accumulator[offset + 1] << 16) |
                             (_accumulator[offset + 2] << 8) | _accumulator[offset + 3];
                if (length <= 0 || length > MaxFrameBytes - 4)
                {
                    Log.Warn($"AOA: invalid frame length {length}");
                    _accumulatorCount = 0;
                    return;
                }
                if (_accumulatorCount - offset < 4 + length) break;

                byte type = _accumulator[offset + 4];
                if (length > 1)
                {
                    try
                    {
                        if (type == NetworkService.TypeClientToServer)
                        {
                            var msg = ClientToServer.Parser.ParseFrom(_accumulator, offset + 5, length - 1);
                            _receivedAny = true;
                            OnClientToServer?.Invoke(msg);
                        }
                        else if (type == NetworkService.TypeGamepadInput)
                        {
                            var input = GamepadInput.Parser.ParseFrom(_accumulator, offset + 5, length - 1);
                            _receivedAny = true;
                            OnGamepadInput?.Invoke(input);
                        }
                    }
                    catch { }
                }
                offset += 4 + length;
            }

            if (offset > 0)
            {
                int remaining = _accumulatorCount - offset;
                if (remaining > 0) Buffer.BlockCopy(_accumulator, offset, _accumulator, 0, remaining);
                _accumulatorCount = remaining;
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        // Suppress OnClosed for an explicit teardown; the transport initiated
        // it and does not need (or want) a re-entrant callback.
        Interlocked.Exchange(ref _closed, 1);
        try { _cts.Cancel(); } catch { }

        // Stop the reader before closing the handle: libusb forbids freeing a
        // device that still has a transfer in flight. The read timeout is
        // 500 ms, so a short join is enough in practice.
        if (_readThread != null && _readThread != Thread.CurrentThread)
        {
            try { _readThread.Join(2000); } catch { }
        }

        try { _releaseInterface(); } catch { }
        try { LibUsb.libusb_close(_handle); } catch { }
        if (_readThread == null && _readPin.IsAllocated)
        {
            // Start() was never called, so no read worker owns the pin.
            try { _readPin.Free(); } catch { }
        }
        try { _cts.Dispose(); } catch { }
    }
}
