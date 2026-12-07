using System.Diagnostics;
using System.Runtime.InteropServices;
using MinShell.Core;
using MinShell.Interop;

namespace MinShell.Hotkeys;

/// <summary>
/// Global keybinds via a WH_KEYBOARD_LL hook installed on a DEDICATED thread with its own message loop.
/// A low-level hook runs inside the input path of the whole session: if its thread stalls, every keystroke on the
/// machine stalls (and after LowLevelHooksTimeout Windows silently drops the hook). Keeping it off the UI thread
/// means a busy UI (e.g. ShowWindow waiting on a slow app during a workspace switch) can never freeze typing.
/// The callback does table lookups only (no I/O); matched binds are dispatched to the UI thread
/// where they are logged and executed.
/// </summary>
public sealed class HotkeyService : IHotkeyService
{
    private const string Area = "Hotkeys";
    // Marks our own injected dummy keys so the hook ignores only those (other injected input may trigger binds).
    private static readonly UIntPtr Marker = new(0x4D534B31); // "MSK1"
    private const int DummyVk = 0xE8; // unassigned VK, used to cancel Win/Alt "lone press" actions

    // modifier bit positions in _down
    private const int LCtrl = 1, RCtrl = 2, LAlt = 4, RAlt = 8, LShift = 16, RShift = 32, LWin = 64, RWin = 128;
    private const int CtrlMask = LCtrl | RCtrl, AltMask = LAlt | RAlt, ShiftMask = LShift | RShift, WinMask = LWin | RWin;

    private sealed class Bind
    {
        public string Keys = "", Command = "";
        public Action Run = () => { };
    }

    private readonly CommandRegistry _commands;
    private readonly Native.Hk.LowLevelKeyboardProc _proc; // kept alive for the lifetime of the hook
    private readonly System.Windows.Forms.Timer _health;
    private Thread? _thread;
    private uint _threadId;
    private readonly ManualResetEventSlim _ready = new(false);
    private const uint WmReinstall = Native.Hk.WM_APP + 1;
    private IntPtr _hook;
    private volatile Dictionary<int, Bind> _binds = new();
    private int _down;
    private readonly bool[] _swallowed = new bool[256];
    private bool _winUsed, _winMasked, _altUsed, _started;
    private long _maxTicks;      // slowest callback since last health check
    private long _callbacks, _matches; // written on the hook thread, read on the UI thread (Interlocked)

    public HotkeyService(CommandRegistry commands)
    {
        _commands = commands;
        _proc = HookProc;
        _health = UiThread.CreateTimer(30_000, HealthCheck, Area, "health check");
    }

    public void Apply(IEnumerable<KeybindConfig> keybinds)
    {
        var table = new Dictionary<int, Bind>();
        foreach (var kb in keybinds)
        {
            if (!KeyParser.TryParse(kb.Keys, out var mods, out var vk, out var err))
            {
                Log.Warn(Area, $"Invalid bind '{kb.Keys}' -> '{kb.Command}': {err}; skipped");
                continue;
            }
            if (KeyParser.IsReserved(mods, vk))
            {
                Log.Warn(Area, $"Bind '{kb.Keys}' -> '{kb.Command}': win+l is the OS lock screen and cannot be bound; skipped");
                continue;
            }
            if (string.IsNullOrWhiteSpace(kb.Command))
            {
                Log.Warn(Area, $"Bind '{kb.Keys}' has no command; skipped");
                continue;
            }
            var key = ((int)mods << 8) | vk;
            var bind = new Bind { Keys = kb.Keys, Command = kb.Command };
            bind.Run = () =>
            {
                Log.Info(Area, $"Bind '{bind.Keys}' -> {bind.Command}");
                _commands.Execute(bind.Command, "hotkey");
            };
            if (table.TryGetValue(key, out var prev))
                Log.Warn(Area, $"Duplicate bind '{kb.Keys}' (was '{prev.Command}', now '{kb.Command}'); last wins");
            table[key] = bind;
            Log.Debug(Area, $"Bind {mods}+0x{vk:X2} ({kb.Keys}) -> {kb.Command}");
        }
        _binds = table; // atomic swap; the hook reads the reference once per event
        Log.Info(Area, $"Applied {table.Count} active binds");
    }

    public void Start()
    {
        if (_started) return;
        _started = true;
        _ready.Reset();
        _thread = new Thread(HookThreadMain) { IsBackground = true, Name = "MinShell.KeyboardHook" };
        _thread.Start();
        if (!_ready.Wait(3000)) Log.Error(Area, "Keyboard hook thread did not become ready within 3 s; hotkeys may be inactive");
        _health.Start();
    }

    public void Stop()
    {
        if (!_started) return;
        _started = false;
        _health.Stop();
        var t = _thread;
        _thread = null;
        if (t != null && _threadId != 0)
        {
            if (!Native.Hk.PostThreadMessage(_threadId, Native.Hk.WM_QUIT, UIntPtr.Zero, IntPtr.Zero))
                Log.Warn(Area, $"PostThreadMessage(WM_QUIT) failed, Win32 error {Marshal.GetLastWin32Error()}");
            if (!t.Join(2000)) Log.Warn(Area, "Keyboard hook thread did not stop within 2 s");
        }
        Log.Info(Area, "Keyboard hook removed");
    }

    /// <summary>Hook thread: installs the hook, then pumps messages (required for LL hooks to be called) until WM_QUIT.</summary>
    private void HookThreadMain()
    {
        try
        {
            _threadId = Native.Hk.GetCurrentThreadId();
            Native.Hk.PeekMessage(out _, IntPtr.Zero, 0, 0, Native.Hk.PM_NOREMOVE); // force creation of this thread's message queue
            Install();
            _ready.Set();
            if (_hook == IntPtr.Zero) return;
            while (Native.Hk.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message == WmReinstall)
                {
                    // Reset possibly stale state in case a key-up was missed while the hook was down.
                    Array.Clear(_swallowed);
                    Install();
                }
            }
        }
        catch (Exception ex) { Log.Error(Area, "Keyboard hook thread crashed", ex); }
        finally
        {
            _ready.Set();
            Uninstall(_hook);
            _hook = IntPtr.Zero;
            Log.Debug(Area, "Keyboard hook thread exiting");
        }
    }

    private void Install()
    {
        var old = _hook;
        var h = Native.Hk.SetWindowsHookEx(Native.Hk.WH_KEYBOARD_LL, _proc, Native.Hk.GetModuleHandle(null), 0);
        if (h == IntPtr.Zero)
        {
            Log.Error(Area, $"SetWindowsHookEx failed, Win32 error {Marshal.GetLastWin32Error()}; hotkeys {(old == IntPtr.Zero ? "inactive" : "keep using the previous hook")}");
            return;
        }
        _hook = h;
        Log.Info(Area, $"Keyboard hook installed (0x{h.ToInt64():X}) on thread {Environment.CurrentManagedThreadId}");
        if (old != IntPtr.Zero) Uninstall(old);
    }

    private static void Uninstall(IntPtr h)
    {
        if (h != IntPtr.Zero && !Native.Hk.UnhookWindowsHookEx(h))
            Log.Warn(Area, $"UnhookWindowsHookEx failed, Win32 error {Marshal.GetLastWin32Error()}");
    }

    /// <summary>
    /// Windows silently drops LL hooks whose callback timed out. There is no notification, so re-install
    /// periodically (new hook first, then remove the old one) and report callback statistics.
    /// </summary>
    private void HealthCheck()
    {
        var maxMs = Interlocked.Exchange(ref _maxTicks, 0) * 1000.0 / Stopwatch.Frequency;
        Log.Debug(Area, $"Health: {Interlocked.Read(ref _callbacks)} callbacks, {Interlocked.Read(ref _matches)} matches, slowest {maxMs:F2} ms this period; re-installing hook");
        if (maxMs > 100) Log.Warn(Area, $"A hook callback took {maxMs:F0} ms (LowLevelHooksTimeout risk)");
        if (_threadId != 0 && !Native.Hk.PostThreadMessage(_threadId, WmReinstall, UIntPtr.Zero, IntPtr.Zero))
            Log.Warn(Area, $"Could not ask the hook thread to re-install (Win32 error {Marshal.GetLastWin32Error()})");
    }

    private unsafe IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0) return Native.Hk.CallNextHookEx(_hook, nCode, wParam, lParam);
        var t0 = Stopwatch.GetTimestamp();
        try
        {
            if (Process(wParam, (Native.Hk.KBDLLHOOKSTRUCT*)lParam)) return (IntPtr)1;
        }
        catch (Exception ex)
        {
            // Logging here is acceptable: it is the failure path, not the hot path.
            Log.Error(Area, "Hook callback threw", ex);
        }
        finally
        {
            Interlocked.Increment(ref _callbacks);
            var dt = Stopwatch.GetTimestamp() - t0;
            if (dt > Interlocked.Read(ref _maxTicks)) Interlocked.Exchange(ref _maxTicks, dt);
        }
        return Native.Hk.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    /// <summary>Returns true when the event must be swallowed.</summary>
    private unsafe bool Process(IntPtr wParam, Native.Hk.KBDLLHOOKSTRUCT* k)
    {
        if (k->dwExtraInfo == Marker) return false; // our own dummy key
        var msg = (int)wParam;
        var down = msg == Native.Hk.WM_KEYDOWN || msg == Native.Hk.WM_SYSKEYDOWN;
        var up = msg == Native.Hk.WM_KEYUP || msg == Native.Hk.WM_SYSKEYUP;
        if (!down && !up) return false;
        var vk = (int)k->vkCode;
        if (vk > 255) return false;

        var bit = ModBit(vk);
        if (bit != 0)
        {
            if (down) _down |= bit;
            else
            {
                _down &= ~bit;
                // Releasing Win/Alt after a swallowed combo would open Start / activate a menu bar:
                // inject a dummy key first so the OS sees "another key was pressed in between".
                if ((bit & WinMask) != 0 && (_down & WinMask) == 0)
                {
                    if (_winUsed && !_winMasked) InjectDummy();
                    _winUsed = false; _winMasked = false;
                }
                if ((bit & AltMask) != 0 && _altUsed && (_down & AltMask) == 0) { _altUsed = false; InjectDummy(); }
            }
            return false;
        }

        if (down)
        {
            if (_swallowed[vk]) return true; // auto-repeat of a swallowed key
            var mods = CurrentMods();
            if (_binds.TryGetValue(((int)mods << 8) | vk, out var bind))
            {
                _swallowed[vk] = true;
                if ((mods & KeyMods.Win) != 0)
                {
                    // Inject the masking key now, while Win is still held: Start opens only when Win goes up with
                    // nothing else typed in between, and doing it here does not depend on key-up ordering
                    // (e.g. the bound key released after Win). Once per Win press is enough, so the release
                    // path only injects when no swallowed combo has masked this press yet.
                    if (!_winMasked) { _winMasked = true; InjectDummy(); }
                    _winUsed = true;
                }
                if ((mods & KeyMods.Alt) != 0) _altUsed = true;
                Interlocked.Increment(ref _matches);
                UiThread.Post(bind.Run);
                return true;
            }
        }
        else if (_swallowed[vk])
        {
            _swallowed[vk] = false;
            return true;
        }
        return false;
    }

    private static int ModBit(int vk) => vk switch
    {
        0xA2 or 0x11 => LCtrl, 0xA3 => RCtrl,
        0xA4 or 0x12 => LAlt, 0xA5 => RAlt,
        0xA0 or 0x10 => LShift, 0xA1 => RShift,
        0x5B => LWin, 0x5C => RWin,
        _ => 0,
    };

    /// <summary>Hook-tracked modifier state, reconciled with GetAsyncKeyState in case an event was missed.</summary>
    private KeyMods CurrentMods()
    {
        Sync(0x11, CtrlMask, LCtrl);
        Sync(0x12, AltMask, LAlt);
        Sync(0x10, ShiftMask, LShift);
        var winAsync = (Native.Hk.GetAsyncKeyState(0x5B) & 0x8000) != 0 || (Native.Hk.GetAsyncKeyState(0x5C) & 0x8000) != 0;
        if (winAsync) { if ((_down & WinMask) == 0) _down |= LWin; }
        else { _down &= ~WinMask; _winMasked = false; } // a missed Win key-up must not suppress the next press's masking

        var m = KeyMods.None;
        if ((_down & CtrlMask) != 0) m |= KeyMods.Ctrl;
        if ((_down & AltMask) != 0) m |= KeyMods.Alt;
        if ((_down & ShiftMask) != 0) m |= KeyMods.Shift;
        if ((_down & WinMask) != 0) m |= KeyMods.Win;
        return m;
    }

    private void Sync(int vk, int mask, int defaultBit)
    {
        var async = (Native.Hk.GetAsyncKeyState(vk) & 0x8000) != 0;
        if (async && (_down & mask) == 0) _down |= defaultBit;
        else if (!async && (_down & mask) != 0) _down &= ~mask;
    }

    private static void InjectDummy()
    {
        var inputs = new Native.Hk.INPUT[2];
        for (var i = 0; i < 2; i++)
        {
            inputs[i].type = Native.Hk.INPUT_KEYBOARD;
            inputs[i].u.ki = new Native.Hk.KEYBDINPUT
            {
                wVk = DummyVk,
                dwFlags = i == 0 ? 0u : Native.Hk.KEYEVENTF_KEYUP,
                dwExtraInfo = Marker,
            };
        }
        Native.Hk.SendInput(2, inputs, Marshal.SizeOf<Native.Hk.INPUT>());
    }
}
