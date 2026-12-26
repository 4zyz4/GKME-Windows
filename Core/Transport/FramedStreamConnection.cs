using System;
using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using GamepadEmu.Protocol;
using Google.Protobuf;

namespace GKME.Core.Transport;

/// <summary>
/// One byte-stream link carrying the existing protobuf protocol, framed as
/// <c>[4-byte big-endian length][1-byte type][protobuf payload]</c> where the
/// length counts the type byte plus the payload. This mirrors the phone's
/// <c>FramedStreamConnection</c> (USB/AOA/Bluetooth) exactly, so TCP sockets,
/// USB bulk streams and Bluetooth BLE GATT streams all share the same framing.
/// </summary>
public sealed class FramedStreamConnection : IDisposable
{
    private const int MaxFrameBytes = 16 * 1024 * 1024;

    private readonly Stream _stream;
    private readonly IDisposable? _owner;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private readonly byte[] _sendHeader = new byte[5];
    private readonly byte[] _recvHeader = new byte[4];
    private byte[] _recvFrame = Array.Empty<byte>();
    private int _closed;

    public event Action<ClientToServer>? OnClientToServer;
    public event Action<GamepadInput>? OnGamepadInput;
    public event Action? OnClosed;

    public FramedStreamConnection(Stream stream, IDisposable? owner = null)
    {
        _stream = stream;
        _owner = owner;
    }

    public Task StartReceiveLoopAsync() => Task.Run(ReceiveLoopAsync);

    public async Task SendAsync(byte type, byte[] payload)
    {
        if (payload.Length + 1 > MaxFrameBytes) return;
        try
        {
            await _sendLock.WaitAsync(_cts.Token).ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref _closed) != 0) return;
                int length = 1 + payload.Length;
                var header = _sendHeader;
                header[0] = (byte)(length >> 24);
                header[1] = (byte)(length >> 16);
                header[2] = (byte)(length >> 8);
                header[3] = (byte)length;
                header[4] = type;
                await _stream.WriteAsync(header, _cts.Token).ConfigureAwait(false);
                await _stream.WriteAsync(payload, _cts.Token).ConfigureAwait(false);
                await _stream.FlushAsync(_cts.Token).ConfigureAwait(false);
            }
            finally
            {
                _sendLock.Release();
            }
        }
        catch
        {
            // Broken pipe — the receive loop / watchdog will notice and tear down.
        }
    }

    /// <summary>Serialises <paramref name="message"/> directly into one pooled
    /// framed buffer, avoiding the payload allocation and copy of the byte[]
    /// overload on the 1 kHz downlink path.</summary>
    public Task SendAsync(byte type, IMessage message)
    {
        if (Volatile.Read(ref _closed) != 0) return Task.CompletedTask;
        if (message.CalculateSize() + 1 > MaxFrameBytes) return Task.CompletedTask;

        byte[] frame;
        int length;
        try { frame = ProtoFrame.RentStream(type, message, out length); }
        catch { return Task.CompletedTask; }
        return SendFrameAsync(frame, length);
    }

    private async Task SendFrameAsync(byte[] frame, int length)
    {
        try
        {
            await _sendLock.WaitAsync(_cts.Token).ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref _closed) != 0) return;
                await _stream.WriteAsync(frame.AsMemory(0, length), _cts.Token).ConfigureAwait(false);
                await _stream.FlushAsync(_cts.Token).ConfigureAwait(false);
            }
            finally
            {
                _sendLock.Release();
            }
        }
        catch
        {
            // Broken pipe — the receive loop / watchdog will notice and tear down.
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(frame);
        }
    }

    private async Task ReceiveLoopAsync()
    {
        var header = _recvHeader;
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                await ReadExactAsync(header, 0, 4, _cts.Token).ConfigureAwait(false);
                int length = (header[0] << 24) | (header[1] << 16) | (header[2] << 8) | header[3];
                if (length <= 0 || length > MaxFrameBytes) break;

                // Reuse one growable receive buffer: frames are parsed and
                // dispatched synchronously before the next read overwrites it.
                if (_recvFrame.Length < length) _recvFrame = new byte[length];
                var frame = _recvFrame;
                await ReadExactAsync(frame, 0, length, _cts.Token).ConfigureAwait(false);

                byte type = frame[0];
                if (length <= 1) continue;
                try
                {
                    if (type == NetworkService.TypeClientToServer)
                    {
                        var msg = ClientToServer.Parser.ParseFrom(frame, 1, length - 1);
                        OnClientToServer?.Invoke(msg);
                    }
                    else if (type == NetworkService.TypeGamepadInput)
                    {
                        var input = GamepadInput.Parser.ParseFrom(frame, 1, length - 1);
                        OnGamepadInput?.Invoke(input);
                    }
                }
                catch { }
            }
        }
        catch { }
        finally
        {
            if (Interlocked.Exchange(ref _closed, 1) == 0)
            {
                try { OnClosed?.Invoke(); } catch { }
            }
        }
    }

    private async Task ReadExactAsync(byte[] buffer, int offset, int count, CancellationToken ct)
    {
        int read = 0;
        while (read < count)
        {
            int n = await _stream.ReadAsync(buffer.AsMemory(offset + read, count - read), ct).ConfigureAwait(false);
            if (n <= 0) throw new EndOfStreamException();
            read += n;
        }
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        try { _stream.Dispose(); } catch { }
        try { _owner?.Dispose(); } catch { }
        try { _sendLock.Dispose(); } catch { }
        try { _cts.Dispose(); } catch { }
    }
}
