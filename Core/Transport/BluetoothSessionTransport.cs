using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using GKME.Core.Bluetooth;
using GamepadEmu.Protocol;
using Google.Protobuf;

namespace GKME.Core.Transport;

/// <summary>
/// Bluetooth GKME transport: the PC is the BLE GATT central and connects to the
/// phone's GATT server registered with <see cref="BluetoothGkmeProtocol.ServiceUuid"/>.
/// The GATT byte stream uses the same protobuf framing as the USB/AOA transports,
/// so gamepad, keyboard/mouse, touchpad, microphone and feedback all work unchanged.
///
/// The GATT connection can be re-opened on the same session after the phone
/// restarts its service, matching the USB transport's re-attach behaviour.
/// </summary>
public sealed class BluetoothSessionTransport : ISessionTransport
{
    private readonly DiscoveredDevice _device;
    private readonly object _sync = new();
    private readonly object _compactLock = new();
    private FramedStreamConnection? _conn;
    private ServerToClient? _pendingCompact;
    private bool _compactPumpRunning;
    private long _lastCompactSentTicks;
    private long _lastAudioSendTicks;
    private int _audioInFlight;
    private int _detached;

    /// <summary>
    /// BLE uplink carries gamepad frames plus microphone frames. Downlink
    /// feedback must not flood the same connection: compact BLE audio frames
    /// arrive at 25 Hz (~250 bytes each, ~6 KB/s), so pacing only guards
    /// against bursts (33 frames/s max, one in flight); CompactFrame is a full
    /// state snapshot so only the latest pending copy is sent, at most every
    /// 50 ms. Without this, WinRT write-without-response calls complete
    /// immediately and queue tens of KB/s in the Windows BLE stack.
    /// </summary>
    private const int CompactFrameMinIntervalMs = 50;
    private const int AudioFrameMinIntervalMs = 30;

    public BluetoothSessionTransport(DiscoveredDevice device)
    {
        _device = device;
    }

    public bool IsLinkUp
    {
        get { lock (_sync) return _conn != null; }
    }

    public Task SendAsync(IMessage message)
    {
        FramedStreamConnection? conn;
        lock (_sync) conn = _conn;
        if (conn == null) return Task.CompletedTask;

        if (message is ServerToClient s2c)
        {
            switch (s2c.PayloadCase)
            {
                case ServerToClient.PayloadOneofCase.AudioFrame:
                    if (Interlocked.CompareExchange(ref _audioInFlight, 1, 0) != 0)
                        return Task.CompletedTask;
                    long now = Environment.TickCount64;
                    if (now - Volatile.Read(ref _lastAudioSendTicks) < AudioFrameMinIntervalMs)
                    {
                        Volatile.Write(ref _audioInFlight, 0);
                        return Task.CompletedTask;
                    }
                    Volatile.Write(ref _lastAudioSendTicks, now);
                    return SendAudioAsync(conn, message);
                case ServerToClient.PayloadOneofCase.CompactFrame:
                    QueueCompactFrame(s2c);
                    return Task.CompletedTask;
                default:
                    break;
            }
        }
        return conn.SendAsync(NetworkService.TypeServerToClient, message);
    }

    private async Task SendAudioAsync(FramedStreamConnection conn, IMessage message)
    {
        try
        {
            await conn.SendAsync(NetworkService.TypeServerToClient, message).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _audioInFlight, 0);
        }
    }

    private void QueueCompactFrame(ServerToClient message)
    {
        bool startPump;
        lock (_compactLock)
        {
            _pendingCompact = message;
            startPump = !_compactPumpRunning;
            if (startPump) _compactPumpRunning = true;
        }
        if (startPump) _ = Task.Run(CompactFramePumpAsync);
    }

    private async Task CompactFramePumpAsync()
    {
        try
        {
            while (true)
            {
                ServerToClient? message;
                long waitMs;
                lock (_compactLock)
                {
                    message = _pendingCompact;
                    _pendingCompact = null;
                    if (message == null)
                    {
                        _compactPumpRunning = false;
                        return;
                    }
                    waitMs = CompactFrameMinIntervalMs -
                        (Environment.TickCount64 - _lastCompactSentTicks);
                }
                if (waitMs > 0)
                    await Task.Delay((int)waitMs).ConfigureAwait(false);

                lock (_compactLock)
                {
                    // Prefer the freshest snapshot that arrived during the delay.
                    if (_pendingCompact != null)
                    {
                        message = _pendingCompact;
                        _pendingCompact = null;
                    }
                }

                FramedStreamConnection? conn;
                lock (_sync) conn = _conn;
                if (conn != null)
                {
                    await conn.SendAsync(NetworkService.TypeServerToClient, message)
                        .ConfigureAwait(false);
                    lock (_compactLock) _lastCompactSentTicks = Environment.TickCount64;
                }
            }
        }
        catch
        {
            lock (_compactLock) _compactPumpRunning = false;
        }
    }

    public async Task<bool> AttachAsync(GamepadSession session, CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _detached) != 0) return false;

        FramedStreamConnection? created = null;
        try
        {
            Log.Info($"bluetooth: opening BLE GATT to {BluetoothNative.FormatAddress(_device.BluetoothAddress)} " +
                     $"'{_device.DeviceName}'");
            var stream = await BluetoothGattClient.ConnectAsync(
                _device.BluetoothAddress,
                _device.BluetoothAddressType,
                BluetoothGkmeProtocol.ServiceUuid,
                BluetoothGkmeProtocol.TxUuid,
                BluetoothGkmeProtocol.RxUuid,
                TimeSpan.FromSeconds(20),
                cancellationToken).ConfigureAwait(false);

            created = new FramedStreamConnection(stream);
            var link = created;
            link.OnClientToServer += session.HandleClientToServer;
            link.OnGamepadInput += session.ReportGamepadInput;
            link.OnClosed += () => OnLinkClosed(link);

            lock (_sync)
            {
                if (Volatile.Read(ref _detached) == 0)
                    _conn = link;
                else
                    link.Dispose();
            }

            if (Volatile.Read(ref _detached) != 0)
            {
                created.Dispose();
                return false;
            }

            _ = link.StartReceiveLoopAsync();
            Log.Info($"bluetooth: BLE GATT link up to {BluetoothNative.FormatAddress(_device.BluetoothAddress)}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"bluetooth: attach failed on {BluetoothNative.FormatAddress(_device.BluetoothAddress)}: {ex.Message}");
            created?.Dispose();
            return false;
        }
    }

    public void Detach()
    {
        if (Interlocked.Exchange(ref _detached, 1) != 0) return;
        FramedStreamConnection? conn;
        lock (_sync)
        {
            conn = _conn;
            _conn = null;
        }
        conn?.Dispose();
    }

    private void OnLinkClosed(FramedStreamConnection conn)
    {
        FramedStreamConnection? toDispose = null;
        lock (_sync)
        {
            if (!ReferenceEquals(_conn, conn)) return;
            _conn = null;
            toDispose = conn;
        }
        toDispose?.Dispose();
    }
}
