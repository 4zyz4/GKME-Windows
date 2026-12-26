using System.Runtime.InteropServices;
using GamepadEmu.Protocol;
using GKMD;
using GKMD.Internal.Usbip;

namespace GKME.Core;

/// <summary>
/// Owns the one virtual keyboard/mouse pair and the one virtual precision
/// touchpad every connected phone shares, and merges their input here on the
/// PC side.
///
/// <para>Previously each <see cref="GamepadSession"/> created its own keyboard,
/// mouse and touchpad, so connecting a second phone made Windows enumerate a
/// second set of HID devices. Now the devices belong to the process: sessions
/// register a <see cref="VirtualHidSource"/>, push their own state into it, and
/// the hub folds every source into a single HID report. The gamepads stay
/// per-session and are not affected.</para>
///
/// <para>Merging is full-state for anything that is a state (keyboard modifiers
/// and held keys, mouse buttons, touchpad contacts and buttons) and
/// pass-through for anything relative (mouse movement, wheel, pan):</para>
/// <list type="bullet">
/// <item>keyboard modifiers are OR-ed and held keys are unioned, so two phones
/// holding different keys produce one report with both held;</item>
/// <item>mouse buttons are OR-ed while each source's relative motion is
/// submitted as its own report, which the host accumulates;</item>
/// <item>touchpad contacts from each source are offset into a private Contact
/// Identifier range so two phones cannot collide on contact id 0.</item>
/// </list>
///
/// <para>The devices are reference counted by registered sources: the first
/// source brings them up (after any pending teardown), the last one tears them
/// down, matching the old per-session lifetime while still creating exactly one
/// set no matter how many phones are connected.</para>
/// </summary>
public sealed class VirtualHidHub : IDisposable
{
    // Each source owns a private block of Contact Identifiers. The touchpad
    // descriptor declares 8-bit ids (0..255), so 16 slots x 16 ids covers the
    // realistic number of simultaneous phones without ever wrapping.
    private const int ContactIdStride = 16;
    private const int MaxContactId = 255;
    private const int MaxSources = (MaxContactId + 1) / ContactIdStride;

    private readonly GKContext _gkContext;
    private readonly Func<bool> _isAvailable;
    private readonly object _lock = new();

    // Registration order is kept so merged touchpad frames are deterministic
    // and the device's own duplicate-frame check keeps working.
    private readonly List<VirtualHidSource> _sources = new();
    private readonly bool[] _contactSlots = new bool[MaxSources];
    // Reused by ApplyKeyboardLocked (which always runs under _lock) so the
    // per-frame merge does not allocate on the input hot path.
    private readonly List<uint> _mergeKeys = new();
    private readonly HashSet<uint> _mergeSeen = new();
    private readonly List<GKTouchContact> _mergedContacts = new();

    private VirtualKeyboardMouse? _kbMouse;
    private bool _kbMouseCreating;
    private bool _kbMouseFailed;
    private DateTime _kbMouseRetryAfterUtc;

    private VirtualPrecisionTouchpad? _touchpad;
    private bool _touchpadCreating;
    private bool _touchpadFailed;
    private DateTime _touchpadRetryAfterUtc;

    // The last-source teardown. A later creation awaits it so a new USB/IP
    // attach never races the old one's detach.
    private Task _teardown = Task.CompletedTask;
    private bool _disposed;

    public VirtualHidHub(GKContext gkContext, Func<bool>? isAvailable = null)
    {
        _gkContext = gkContext;
        _isAvailable = isAvailable ?? (() => true);
    }

    /// <summary>Raised when creating the shared devices needs a reboot before
    /// the USB/IP driver loads. The UI surfaces this as a reboot prompt.</summary>
    public event Action? RebootRequired;

    /// <summary>Raised when the USB/IP transport must be installed or upgraded
    /// before the shared devices can be created.</summary>
    public event Action? UsbipInstallRequired;

    /// <summary>Registers one phone as an input source. The first live source
    /// keeps the shared devices up; releasing the last one tears them down.</summary>
    public VirtualHidSource RegisterSource()
    {
        var source = new VirtualHidSource();
        lock (_lock)
        {
            if (_disposed) return source;

            int slot = -1;
            for (int i = 0; i < _contactSlots.Length; i++)
            {
                if (_contactSlots[i]) continue;
                _contactSlots[i] = true;
                slot = i;
                break;
            }
            // Running out of slots only costs touchpad contact namespacing, not
            // keyboard or mouse: such a source's contacts are simply not
            // reported rather than colliding with another phone's ids.
            source.ContactIdBase = slot >= 0 ? slot * ContactIdStride : -1;
            source.Hub = this;
            _sources.Add(source);
        }
        return source;
    }

    /// <summary>Brings the shared devices up ahead of the first input frame.
    /// Called when a session's handshake completes, exactly like the old
    /// per-session create.</summary>
    public void Prewarm()
    {
        EnsureKeyboardMouse();
        EnsurePrecisionTouchpad();
    }

    /// <summary>Drops the state a source contributed without unregistering it
    /// (used when a link times out but the session may still resume). The
    /// remaining phones' held keys, buttons and contacts stay in effect.</summary>
    public void ReleaseSource(VirtualHidSource? source)
    {
        if (source == null) return;
        lock (_lock)
        {
            if (_disposed || source.Released || !ReferenceEquals(source.Hub, this)) return;
            source.ClearState();
            ApplyKeyboardLocked();
            ApplyMouseButtonsLocked();
            ApplyTouchpadLocked();
        }
    }

    /// <summary>Removes a phone from the merge and releases everything it held.
    /// The last unregister tears the shared devices down.</summary>
    public void UnregisterSource(VirtualHidSource? source)
    {
        if (source == null) return;

        VirtualKeyboardMouse? kbMouse = null;
        VirtualPrecisionTouchpad? touchpad = null;
        lock (_lock)
        {
            if (_disposed || source.Released || !ReferenceEquals(source.Hub, this)) return;
            _sources.Remove(source);
            source.Hub = null;
            source.Released = true;
            source.ClearState();

            int slot = source.ContactIdBase >= 0 ? source.ContactIdBase / ContactIdStride : -1;
            if (slot >= 0 && slot < _contactSlots.Length) _contactSlots[slot] = false;

            if (_sources.Count > 0)
            {
                ApplyKeyboardLocked();
                ApplyMouseButtonsLocked();
                ApplyTouchpadLocked();
                return;
            }

            kbMouse = _kbMouse;
            touchpad = _touchpad;
            _kbMouse = null;
            _touchpad = null;
            // Any create still in flight sees the empty source list and
            // disposes what it built instead of publishing it.
            _teardown = ScheduleTeardownLocked(kbMouse, touchpad);
        }
    }

    public void SubmitKeyboard(VirtualHidSource source, uint modifiers, IReadOnlyList<uint> keys)
    {
        bool create = false;
        lock (_lock)
        {
            if (_disposed || source.Released || !ReferenceEquals(source.Hub, this)) return;

            // Most input frames repeat the same held-key set; skip rebuilding
            // the merged keyboard report unless this source's state changed.
            bool changed = source.KeyboardModifiers != modifiers
                || !KeyboardStateMatches(source.Keys, keys);

            if (!changed)
            {
                if (_kbMouse != null) return;
                create = true;
            }
            else
            {
                source.KeyboardModifiers = modifiers;
                source.Keys.Clear();
                if (keys != null)
                {
                    for (int i = 0; i < keys.Count; i++) source.Keys.Add(keys[i]);
                }
                if (_kbMouse != null) ApplyKeyboardLocked();
                else create = true;
            }
        }
        if (create) EnsureKeyboardMouse();
    }

    public void SubmitMouse(VirtualHidSource source, int dx, int dy, int wheel, int pan, uint buttons)
    {
        bool create = false;
        lock (_lock)
        {
            if (_disposed || source.Released || !ReferenceEquals(source.Hub, this)) return;
            source.MouseButtons = buttons;
            if (_kbMouse is { } kbMouse)
            {
                // Relative motion from this source, button state merged across
                // all sources so one phone cannot release another's button.
                kbMouse.SubmitMouse(dx, dy, wheel, pan, MergedMouseButtonsLocked());
            }
            else create = true;
        }
        if (create) EnsureKeyboardMouse();
    }

    public void SubmitTouchpad(VirtualHidSource source, PrecisionTouchpad frame)
    {
        if (frame == null) return;
        bool create = false;
        lock (_lock)
        {
            if (_disposed || source.Released || !ReferenceEquals(source.Hub, this)) return;
            source.TouchpadFrame = frame;
            if (_touchpad != null) ApplyTouchpadLocked();
            else create = true;
        }
        if (create) EnsurePrecisionTouchpad();
    }

    /// <summary>Exact set equality between the held-key set and one frame's key
    /// list. Handles a repeated key in the list without allocating; the lists
    /// are tiny (at most six keys on a boot keyboard).</summary>
    private static bool KeyboardStateMatches(HashSet<uint> held, IReadOnlyList<uint>? keys)
    {
        int count = keys?.Count ?? 0;
        if (held.Count != count) return false;
        if (keys == null) return true;

        for (int i = 0; i < count; i++)
        {
            uint key = keys[i];
            if (!held.Contains(key)) return false;
            for (int j = 0; j < i; j++)
            {
                if (keys[j] == key) return false;
            }
        }
        return true;
    }

    private void ApplyKeyboardLocked()
    {
        var kbMouse = _kbMouse;
        if (kbMouse == null) return;

        uint modifiers = 0;
        _mergeKeys.Clear();
        _mergeSeen.Clear();
        foreach (var source in _sources)
        {
            modifiers |= source.KeyboardModifiers;
            foreach (var key in source.Keys)
                if (_mergeSeen.Add(key)) _mergeKeys.Add(key);
        }
        kbMouse.SubmitKeyboard(modifiers, _mergeKeys);
    }

    private uint MergedMouseButtonsLocked()
    {
        uint buttons = 0;
        foreach (var source in _sources) buttons |= source.MouseButtons;
        return buttons;
    }

    private void ApplyMouseButtonsLocked()
    {
        var kbMouse = _kbMouse;
        if (kbMouse == null) return;
        kbMouse.SubmitMouse(0, 0, 0, 0, MergedMouseButtonsLocked());
    }

    private void ApplyTouchpadLocked()
    {
        var touchpad = _touchpad;
        if (touchpad == null) return;

        _mergedContacts.Clear();
        uint buttons = 0;
        foreach (var source in _sources)
        {
            var frame = source.TouchpadFrame;
            if (frame == null) continue;
            buttons |= frame.Buttons;
            int baseId = source.ContactIdBase;
            if (baseId < 0) continue;
            var contacts = frame.Contacts;
            for (int i = 0; i < contacts.Count; i++)
            {
                var contact = contacts[i];
                int local = (int)(contact.Id & (ContactIdStride - 1));
                _mergedContacts.Add(new GKTouchContact
                {
                    Id = baseId + local,
                    X = (int)contact.X,
                    Y = (int)contact.Y,
                });
            }
        }
        touchpad.Submit(buttons, CollectionsMarshal.AsSpan(_mergedContacts));
    }

    private Task ScheduleTeardownLocked(VirtualKeyboardMouse? kbMouse, VirtualPrecisionTouchpad? touchpad)
    {
        var prior = _teardown;
        return _teardown = Task.Run(async () =>
        {
            try { await prior.ConfigureAwait(false); } catch { }
            try { kbMouse?.Dispose(); } catch { }
            try { touchpad?.Dispose(); } catch { }
        });
    }

    private void EnsureKeyboardMouse()
    {
        Task teardown;
        lock (_lock)
        {
            if (_disposed || !_isAvailable()) return;
            if (_kbMouse != null || _kbMouseCreating) return;
            if (_sources.Count == 0) return;
            if (_kbMouseFailed)
            {
                // A transient USB/IP attach failure must not disable the
                // devices for the rest of the run; retry after a pause.
                if (DateTime.UtcNow < _kbMouseRetryAfterUtc) return;
                _kbMouseFailed = false;
            }
            _kbMouseCreating = true;
            teardown = _teardown;
        }

        Log.Info("creating shared virtual keyboard/mouse");

        _ = Task.Run(async () =>
        {
            try { await teardown.ConfigureAwait(false); } catch { }

            VirtualKeyboardMouse created;
            try
            {
                created = new VirtualKeyboardMouse(_gkContext);
            }
            catch (UsbipRebootRequiredException ex)
            {
                Log.Warn($"create shared virtual keyboard/mouse needs a reboot: {ex.Message}");
                MarkKeyboardMouseFailed();
                NotifyRebootRequired();
                return;
            }
            catch (UsbipInstallRequiredException ex)
            {
                Log.Warn($"create shared virtual keyboard/mouse skipped: USB/IP transport not ready: {ex.Message}");
                MarkKeyboardMouseFailed();
                NotifyUsbipInstallRequired();
                return;
            }
            catch (Exception ex)
            {
                Log.Error("create shared virtual keyboard/mouse failed", ex);
                MarkKeyboardMouseFailed();
                return;
            }

            bool orphaned;
            lock (_lock)
            {
                orphaned = _disposed || _sources.Count == 0 || _kbMouse != null;
                if (!orphaned) _kbMouse = created;
                _kbMouseCreating = false;
            }
            if (orphaned)
            {
                try { created.Dispose(); } catch { }
                return;
            }

            Log.Info("shared virtual keyboard/mouse attached (HID keyboard + mouse)");

            // Flush whatever the phones already sent while the attach ran, so
            // a held key or button is live as soon as the device exists.
            lock (_lock)
            {
                ApplyKeyboardLocked();
                ApplyMouseButtonsLocked();
            }
        });
    }

    private void MarkKeyboardMouseFailed()
    {
        lock (_lock)
        {
            _kbMouseCreating = false;
            _kbMouseFailed = true;
            _kbMouseRetryAfterUtc = DateTime.UtcNow.AddSeconds(10);
        }
    }

    private void EnsurePrecisionTouchpad()
    {
        Task teardown;
        lock (_lock)
        {
            if (_disposed || !_isAvailable()) return;
            if (_touchpad != null || _touchpadCreating) return;
            if (_sources.Count == 0) return;
            if (_touchpadFailed)
            {
                if (DateTime.UtcNow < _touchpadRetryAfterUtc) return;
                _touchpadFailed = false;
            }
            _touchpadCreating = true;
            teardown = _teardown;
        }

        Log.Info("creating shared virtual precision touchpad");

        _ = Task.Run(async () =>
        {
            try { await teardown.ConfigureAwait(false); } catch { }

            VirtualPrecisionTouchpad created;
            try
            {
                created = new VirtualPrecisionTouchpad(_gkContext);
            }
            catch (UsbipRebootRequiredException ex)
            {
                Log.Warn($"create shared virtual precision touchpad needs a reboot: {ex.Message}");
                MarkPrecisionTouchpadFailed();
                NotifyRebootRequired();
                return;
            }
            catch (UsbipInstallRequiredException ex)
            {
                Log.Warn($"create shared virtual precision touchpad skipped: USB/IP transport not ready: {ex.Message}");
                MarkPrecisionTouchpadFailed();
                NotifyUsbipInstallRequired();
                return;
            }
            catch (Exception ex)
            {
                Log.Error("create shared virtual precision touchpad failed", ex);
                MarkPrecisionTouchpadFailed();
                return;
            }

            bool orphaned;
            lock (_lock)
            {
                orphaned = _disposed || _sources.Count == 0 || _touchpad != null;
                if (!orphaned) _touchpad = created;
                _touchpadCreating = false;
            }
            if (orphaned)
            {
                try { created.Dispose(); } catch { }
                return;
            }

            Log.Info("shared virtual precision touchpad attached");
            lock (_lock) ApplyTouchpadLocked();
        });
    }

    private void MarkPrecisionTouchpadFailed()
    {
        lock (_lock)
        {
            _touchpadCreating = false;
            _touchpadFailed = true;
            _touchpadRetryAfterUtc = DateTime.UtcNow.AddSeconds(10);
        }
    }

    private void NotifyRebootRequired()
    {
        try { RebootRequired?.Invoke(); } catch { }
    }

    private void NotifyUsbipInstallRequired()
    {
        try { UsbipInstallRequired?.Invoke(); } catch { }
    }

    public void Dispose()
    {
        VirtualKeyboardMouse? kbMouse;
        VirtualPrecisionTouchpad? touchpad;
        Task teardown;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var source in _sources)
            {
                source.Released = true;
                source.Hub = null;
                source.ClearState();
            }
            _sources.Clear();
            kbMouse = _kbMouse;
            touchpad = _touchpad;
            _kbMouse = null;
            _touchpad = null;
            teardown = _teardown;
        }

        _ = Task.Run(async () =>
        {
            try { await teardown.ConfigureAwait(false); } catch { }
            try { kbMouse?.Dispose(); } catch { }
            try { touchpad?.Dispose(); } catch { }
        });
    }
}

/// <summary>
/// One phone's registration in a <see cref="VirtualHidHub"/>. The session
/// writes its latest keyboard, mouse-button and touchpad state into this and
/// the hub merges all registrations into the shared devices. Not thread-safe
/// on its own: the hub guards every field with its own lock.
/// </summary>
public sealed class VirtualHidSource
{
    internal VirtualHidSource() { }

    internal readonly HashSet<uint> Keys = new();
    internal uint KeyboardModifiers;
    internal uint MouseButtons;
    internal PrecisionTouchpad? TouchpadFrame;
    internal int ContactIdBase;
    internal bool Released;
    internal VirtualHidHub? Hub;

    internal void ClearState()
    {
        KeyboardModifiers = 0;
        Keys.Clear();
        MouseButtons = 0;
        TouchpadFrame = null;
    }
}
