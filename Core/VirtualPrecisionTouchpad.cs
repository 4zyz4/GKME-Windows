using GKMD;
using GamepadEmu.Protocol;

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

    private GKTouchContact[] _lastContacts = Array.Empty<GKTouchContact>();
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

    /// <summary>Push one full precision-touchpad frame. Contacts not listed are
    /// lifted. <paramref name="buttons"/> is the touchpad button mask (bit 0 =
    /// left); the descriptor only declares Button 1.</summary>
    public void Submit(PrecisionTouchpad frame)
    {
        lock (_lock)
        {
            if (_disposed) return;

            var contacts = new List<GKTouchContact>(MaxContacts);
            var seen = new HashSet<int>();
            foreach (var c in frame.Contacts)
            {
                if (contacts.Count == MaxContacts) break;
                int id = (int)(c.Id & 0xFF);
                if (!seen.Add(id)) continue;
                contacts.Add(new GKTouchContact
                {
                    Id = id,
                    X = Math.Clamp((int)c.X, 0, LogicalMax),
                    Y = Math.Clamp((int)c.Y, 0, LogicalMax),
                });
            }

            uint buttons = frame.Buttons & 0x1F;
            var packed = contacts.ToArray();
            if (_hasSubmitted && buttons == _lastButtons && ContactsEqual(packed, _lastContacts))
                return;

            try
            {
                _controller.SubmitTouch(packed, (GKMouseButtons)buttons);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch
            {
                return;
            }

            _lastContacts = packed;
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
                _lastContacts = Array.Empty<GKTouchContact>();
                _lastButtons = 0;
            }
        }
    }

    private static bool ContactsEqual(GKTouchContact[] a, GKTouchContact[] b)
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
