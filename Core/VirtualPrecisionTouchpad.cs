using GKMD;

namespace GKME.Core;

/// <summary>
/// The virtual Windows Precision Touchpad GKME presents through HIDMaestro's
/// USB/IP backend. It is backed by GKMD's built-in <c>precision-touchpad</c>
/// persona (Microsoft 045E:0B0D, five contacts, 110 x 70 mm), so Windows
/// recognises it as a real precision touchpad and handles cursor motion,
/// taps, scrolling and multi-finger gestures itself.
///
/// <para>The phone only sends raw contacts (logical 0..4095); this class
/// forwards full-state frames through <see cref="GKController.SubmitTouch"/>,
/// which packs them against the profile's own descriptor. Identical frames
/// are skipped so a high polling rate does not flood the device.</para>
/// </summary>
internal sealed class VirtualPrecisionTouchpad : IDisposable
{
    // Must match StaticProfileRegistry's profile id.
    private const string ProfileId = "precision-touchpad";
    private const int MaxContacts = 5;
    private const int LogicalMax = 4095;

    private readonly object _lock = new();
    private readonly GKController _controller;
    // Reused per-frame buffers: the merge/pack path runs on every input frame.
    private readonly GKTouchContact[] _contacts = new GKTouchContact[MaxContacts];
    private readonly GKTouchContact[] _lastContacts = new GKTouchContact[MaxContacts];

    private int _lastCount;
    private uint _lastButtons;
    private bool _hasSubmitted;
    private bool _disposed;

    public VirtualPrecisionTouchpad(GKContext context)
    {
        var profile = context.GetProfile(ProfileId)
            ?? throw new InvalidOperationException(
                $"GKMD profile '{ProfileId}' is not loaded.");
        _controller = context.CreateController(profile);
    }

    /// <summary>The live controller (for teardown bookkeeping).</summary>
    public GKController Controller => _controller;

    /// <summary>Push one merged precision-touchpad frame. Contacts not listed
    /// are lifted. <paramref name="buttonsRaw"/> is the touchpad button mask
    /// (bit 0 = left); the descriptor only declares Button 1.</summary>
    public void Submit(uint buttonsRaw, ReadOnlySpan<GKTouchContact> contacts)
    {
        lock (_lock)
        {
            if (_disposed) return;

            int count = 0;
            for (int i = 0; i < contacts.Length && count < MaxContacts; i++)
            {
                var c = contacts[i];
                int id = c.Id & 0xFF;
                bool duplicate = false;
                for (int j = 0; j < count; j++)
                {
                    if ((_contacts[j].Id & 0xFF) == id)
                    {
                        duplicate = true;
                        break;
                    }
                }
                if (duplicate) continue;
                _contacts[count++] = new GKTouchContact
                {
                    Id = id,
                    X = Math.Clamp(c.X, 0, LogicalMax),
                    Y = Math.Clamp(c.Y, 0, LogicalMax),
                };
            }

            uint buttons = buttonsRaw & 0x1F;
            if (_hasSubmitted && buttons == _lastButtons
                && ContactsEqual(_contacts.AsSpan(0, count), _lastContacts.AsSpan(0, _lastCount)))
                return;

            try
            {
                _controller.SubmitTouch(_contacts.AsSpan(0, count), (GKMouseButtons)buttons);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch
            {
                return;
            }

            _contacts.AsSpan(0, count).CopyTo(_lastContacts.AsSpan(0, count));
            _lastCount = count;
            _lastButtons = buttons;
            _hasSubmitted = true;
        }
    }

    /// <summary>Lift every contact and release the touchpad button.</summary>
    public void ReleaseAll()
    {
        lock (_lock)
        {
            if (_disposed) return;
            if (_hasSubmitted)
            {
                try { _controller.SubmitTouch(ReadOnlySpan<GKTouchContact>.Empty, GKMouseButtons.None); }
                catch { }
                _lastCount = 0;
                _lastButtons = 0;
            }
        }
    }

    private static bool ContactsEqual(ReadOnlySpan<GKTouchContact> a, ReadOnlySpan<GKTouchContact> b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i].Id != b[i].Id || a[i].X != b[i].X || a[i].Y != b[i].Y) return false;
        }
        return true;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
        }

        try { _controller.Dispose(); } catch { }
    }
}
