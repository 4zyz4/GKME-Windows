using GamepadEmu.Protocol;
using GKME.Core.Usb.Aoa;
using Google.Protobuf;

namespace GKME.Core.Transport;

/// <summary>
/// AOA transport: the PC is the USB host, switches the phone into accessory
/// mode with the AOA handshake, then speaks the same protobuf framing as the
/// ADB transport over the accessory's bulk IN/OUT pair.
///
/// Like the ADB adapter this can be attached more than once: if the phone app
/// restarts, the accessory stays enumerated and a new link can be opened on the
/// same session.
/// </summary>
public sealed class AoaSessionTransport : ISessionTransport
{
    private readonly DiscoveredDevice _device;
    private readonly AoaManager _manager;
    private readonly object _sync = new();
    private AoaConnection? _conn;
    private int _detached;

    /// <summary>Set when the last attach failed because libusb could not open
    /// the phone's USB node (Windows: no WinUSB driver, offered by the UI;
    /// Linux: permissions or another process holding the device).</summary>
    public AoaDriverRequiredException? DriverRequired { get; private set; }

    public AoaSessionTransport(DiscoveredDevice device, AoaManager manager)
    {
        _device = device;
        _manager = manager;
    }

    public bool IsLinkUp
    {
        get { lock (_sync) return _conn != null; }
    }

    public Task SendAsync(IMessage message)
    {
        AoaConnection? conn;
        lock (_sync) conn = _conn;
        return conn == null
            ? Task.CompletedTask
            : conn.SendAsync(NetworkService.TypeServerToClient, message.ToByteArray());
    }

    public async Task<bool> AttachAsync(GamepadSession session, CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _detached) != 0) return false;
        var portKey = _device.AoaPortKey;
        if (string.IsNullOrEmpty(portKey)) return false;
        DriverRequired = null;

        // The phone may still be showing the accessory permission prompt while
        // the PC has already created the virtual controller. Give the first
        // inbound packet a longer grace period than the normal 3 s watchdog.
        session.InitialConnectionGraceMs = 20_000;
        session.ResetReceiveGrace();

        AoaConnection? created = null;
        try
        {
            var snapshot = new AoaDeviceSnapshot(
                portKey!,
                0,
                0,
                _device.AoaIsAccessory,
                _device.AoaProduct,
                null,
                null,
                false);

            created = await Task.Run(() => _manager.Open(snapshot, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            var link = created;
            var firstPacket = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            link.OnClientToServer += msg =>
            {
                firstPacket.TrySetResult(true);
                session.HandleClientToServer(msg);
            };
            link.OnGamepadInput += input =>
            {
                firstPacket.TrySetResult(true);
                session.ReportGamepadInput(input);
            };
            link.OnClosed += () =>
            {
                firstPacket.TrySetResult(false);
                OnLinkClosed(link);
            };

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

            link.Start();

            // GKME's AoaService announces itself as soon as it opens the
            // accessory. Waiting for that Hello before writing avoids writing
            // to an OUT endpoint that has no app behind it yet (which stalls
            // for seconds and used to fail the whole attach). The ServerHello
            // fallback covers a phone whose app already had the accessory open
            // from an earlier PC link, where no new attach callback fires.
            var early = await Task.WhenAny(firstPacket.Task, Task.Delay(1500, cancellationToken))
                .ConfigureAwait(false);
            if (early != firstPacket.Task)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Run(async () => await session.SendServerHelloAsync()).ConfigureAwait(false);
            }

            // The phone may still be showing the accessory permission dialog
            // or launching GKME. Do not declare the transport attached until
            // it actually sends something; otherwise the UI shows a connected
            // device with no stream behind it.
            var timeout = Task.Delay(TimeSpan.FromSeconds(25), cancellationToken);
            var completed = await Task.WhenAny(firstPacket.Task, timeout).ConfigureAwait(false);
            if (completed != firstPacket.Task || !firstPacket.Task.Result)
            {
                Log.Warn($"AOA: no data from the phone after opening the accessory ({portKey})");
                OnLinkClosed(link);
                return false;
            }
            return true;
        }
        catch (AoaDriverRequiredException ex)
        {
            DriverRequired = ex;
            Log.Warn($"AOA: cannot open USB device for {ex.Product ?? portKey} " +
                     $"(VID {ex.VendorId:X4} PID {ex.ProductId:X4} MI {ex.InterfaceNumber?.ToString() ?? "-"}): {ex.Message}");
            created?.Dispose();
            return false;
        }
        catch (OperationCanceledException)
        {
            created?.Dispose();
            return false;
        }
        catch (Exception ex)
        {
            Log.Warn($"AOA: attach failed on {portKey}: {ex.Message}");
            created?.Dispose();
            return false;
        }
    }

    public void Detach()
    {
        if (Interlocked.Exchange(ref _detached, 1) != 0) return;
        AoaConnection? conn;
        lock (_sync)
        {
            conn = _conn;
            _conn = null;
        }
        conn?.Dispose();
    }

    private void OnLinkClosed(AoaConnection conn)
    {
        AoaConnection? toDispose = null;
        lock (_sync)
        {
            if (!ReferenceEquals(_conn, conn)) return;
            _conn = null;
            toDispose = conn;
        }
        toDispose.Dispose();
    }
}
