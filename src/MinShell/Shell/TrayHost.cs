using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using MinShell.Core;
using MinShell.Interop;

namespace MinShell.Shell;

/// <summary>
/// Notification-area host used when MinShell is the shell (no explorer.exe).
/// Creates a hidden "Shell_TrayWnd" window; apps find it with FindWindow and deliver
/// Shell_NotifyIcon requests as WM_COPYDATA (dwData == 1). Appbar requests (dwData == 3,
/// SHAppBarMessage) and icon-position queries (dwData == 2) get minimal answers.
///
/// Wire layout of the tray payload (SHELLTRAYDATA, offsets in bytes). The embedded
/// NOTIFYICONDATA uses 32-bit HWND/HICON even for 64-bit senders:
///   0 dwSignature(0x34753423)  4 dwMessage
///   8 cbSize 12 hWnd32 16 uID 20 uFlags 24 uCallbackMessage 28 hIcon32
///   32 szTip[128 wchar] 288 dwState 292 dwStateMask 296 szInfo[256 wchar]
///   808 uVersion/uTimeout 812 szInfoTitle[64 wchar] 940 dwInfoFlags 944 guidItem 960 hBalloonIcon32
/// </summary>
public sealed class TrayHost : ITrayHost
{
    private const string TrayClass = "Shell_TrayWnd";
    private const string NotifyClass = "TrayNotifyWnd";
    private const uint TrayDataSignature = 0x34753423;

    // Shell_NotifyIcon messages
    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETFOCUS = 3, NIM_SETVERSION = 4;
    // NOTIFYICONDATA flags
    private const uint NIF_MESSAGE = 0x01, NIF_ICON = 0x02, NIF_TIP = 0x04, NIF_STATE = 0x08, NIF_INFO = 0x10,
        NIF_GUID = 0x20, NIF_SHOWTIP = 0x80;
    private const uint NIS_HIDDEN = 0x1;

    // Offsets inside the SHELLTRAYDATA blob
    private const int OffMessage = 4, OffCbSize = 8, OffHwnd = 12, OffId = 16, OffFlags = 20, OffCallback = 24,
        OffHIcon = 28, OffTip = 32, OffState = 288, OffStateMask = 292, OffInfo = 296, OffVersion = 808,
        OffInfoTitle = 812, OffGuid = 944;
    private const int MinPayload = OffCallback + 4; // header + through uCallbackMessage

    private readonly List<TrayIcon> _icons = new();
    private readonly object _lock = new();
    private readonly Native.ShWndProc _wndProc; // kept alive for the lifetime of the window class
    private IntPtr _hwnd, _notifyHwnd, _hInstance;
    private bool _classRegistered, _notifyClassRegistered;
    private System.Windows.Forms.Timer? _cleanupTimer;
    private bool _changePending;
    private RECT _barRect;

    public TrayHost() => _wndProc = WndProc;

    public bool IsActive => _hwnd != IntPtr.Zero;

    public IReadOnlyList<TrayIcon> Icons
    {
        get { lock (_lock) return _icons.ToArray(); }
    }

    public event Action? IconsChanged;

    /// <summary>
    /// Rectangle reported to apps asking for the taskbar position (ABM_GETTASKBARPOS).
    /// The bar may set this to its real bounds; defaults to a 30px strip at the top of the primary monitor.
    /// </summary>
    public RECT BarRect
    {
        get => _barRect.Width > 0 ? _barRect : DefaultBarRect();
        set => _barRect = value;
    }

    // ------------------------------------------------------------------ lifecycle

    public void Start()
    {
        if (IsActive) return;
        try
        {
            var existing = Native.FindWindow(TrayClass, null);
            if (existing != IntPtr.Zero)
            {
                Log.Info("Tray", $"A {TrayClass} window already exists ({Native.Describe(existing)}, pid {Native.ShGetWindowPid(existing)}); " +
                                 "tray host NOT started (IsActive=false)");
                return;
            }

            _hInstance = Native.ShGetModuleHandle(null);

            _classRegistered = RegisterClass(TrayClass);
            if (!_classRegistered) return;

            var r = BarRect;
            _hwnd = Native.ShCreateWindowEx((uint)(Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST), TrayClass, "",
                (uint)Native.WS_POPUP, r.Left, r.Top, r.Width, r.Height, IntPtr.Zero, IntPtr.Zero, _hInstance, IntPtr.Zero);
            if (_hwnd == IntPtr.Zero)
            {
                Log.Error("Tray", $"CreateWindowEx({TrayClass}) failed, Win32 error {Marshal.GetLastWin32Error()}");
                Cleanup();
                return;
            }
            Log.Info("Tray", $"Created {TrayClass} window 0x{_hwnd.ToInt64():X} at {r}");

            // Optional child; some apps look it up to position their popups.
            _notifyClassRegistered = RegisterClass(NotifyClass);
            if (_notifyClassRegistered)
            {
                _notifyHwnd = Native.ShCreateWindowEx(0, NotifyClass, "", (uint)Native.WS_CHILD,
                    0, 0, r.Width, r.Height, _hwnd, IntPtr.Zero, _hInstance, IntPtr.Zero);
                if (_notifyHwnd == IntPtr.Zero)
                    Log.Warn("Tray", $"CreateWindowEx({NotifyClass}) failed, Win32 error {Marshal.GetLastWin32Error()} (ignored)");
                else
                    Log.Debug("Tray", $"Created {NotifyClass} child 0x{_notifyHwnd.ToInt64():X}");
            }

            // Tell running apps to re-add their icons. Async broadcast so we don't deadlock on our own pump.
            var msg = Native.RegisterWindowMessage("TaskbarCreated");
            if (msg == 0)
                Log.Warn("Tray", $"RegisterWindowMessage(TaskbarCreated) failed, Win32 error {Marshal.GetLastWin32Error()}");
            else if (!Native.ShSendNotifyMessage(Native.Sh.HWND_BROADCAST, msg, IntPtr.Zero, IntPtr.Zero))
                Log.Warn("Tray", $"Broadcast of TaskbarCreated (0x{msg:X}) failed, Win32 error {Marshal.GetLastWin32Error()}");
            else
                Log.Info("Tray", $"Broadcast TaskbarCreated (message 0x{msg:X}); apps should re-register their icons");

            _cleanupTimer = UiThread.CreateTimer(5000, RemoveDeadIcons, "Tray", "dead-icon cleanup");
            _cleanupTimer.Start();
        }
        catch (Exception ex)
        {
            Log.Error("Tray", "Start failed", ex);
            Cleanup();
        }
    }

    public void Stop()
    {
        if (!IsActive && !_classRegistered) return;
        Log.Info("Tray", $"Stopping tray host ({_icons.Count} icons tracked)");
        Cleanup();
        lock (_lock) _icons.Clear();
        RaiseIconsChanged();
    }

    private bool RegisterClass(string name)
    {
        var wc = new Native.ShWndClassEx
        {
            cbSize = (uint)Marshal.SizeOf<Native.ShWndClassEx>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = _hInstance,
            lpszClassName = name,
        };
        if (Native.ShRegisterClassEx(ref wc) == 0)
        {
            Log.Error("Tray", $"RegisterClassEx({name}) failed, Win32 error {Marshal.GetLastWin32Error()}");
            return false;
        }
        return true;
    }

    private void Cleanup()
    {
        Log.Guard("Tray", "cleanup", () =>
        {
            _cleanupTimer?.Dispose();
            _cleanupTimer = null;
            if (_hwnd != IntPtr.Zero)
            {
                // Destroying the parent destroys the child as well.
                if (!Native.ShDestroyWindow(_hwnd))
                    Log.Warn("Tray", $"DestroyWindow failed, Win32 error {Marshal.GetLastWin32Error()}");
                _hwnd = IntPtr.Zero;
                _notifyHwnd = IntPtr.Zero;
            }
            if (_notifyClassRegistered) { Native.ShUnregisterClass(NotifyClass, _hInstance); _notifyClassRegistered = false; }
            if (_classRegistered) { Native.ShUnregisterClass(TrayClass, _hInstance); _classRegistered = false; }
        });
    }

    // ------------------------------------------------------------------ window proc

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            switch (msg)
            {
                case Native.Sh.WM_COPYDATA:
                    return HandleCopyData(lParam);
                case Native.Sh.WM_DESTROY:
                    Log.Debug("Tray", $"WM_DESTROY for 0x{hwnd.ToInt64():X}");
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Tray", $"WndProc message 0x{msg:X} threw", ex);
            return IntPtr.Zero;
        }
        return Native.ShDefWindowProc(hwnd, msg, wParam, lParam);
    }

    private IntPtr HandleCopyData(IntPtr lParam)
    {
        if (lParam == IntPtr.Zero) return IntPtr.Zero;
        var cds = Marshal.PtrToStructure<Native.ShCopyData>(lParam);
        var kind = (long)cds.dwData;
        switch (kind)
        {
            case 1: // Shell_NotifyIcon
            {
                var buf = CopyPayload(cds);
                return buf != null && HandleTrayData(buf) ? (IntPtr)1 : IntPtr.Zero;
            }
            case 2: // icon position query (Shell_NotifyIconGetRect)
                Log.Debug("Tray", "WM_COPYDATA icon-position query -> 0");
                return IntPtr.Zero;
            case 3: // SHAppBarMessage from another app
            {
                var buf = CopyPayload(cds);
                return buf != null ? HandleAppBar(buf) : IntPtr.Zero;
            }
            default:
                Log.Debug("Tray", $"WM_COPYDATA with unknown dwData {kind}, cb {cds.cbData} ignored");
                return IntPtr.Zero;
        }
    }

    private static byte[]? CopyPayload(Native.ShCopyData cds)
    {
        if (cds.lpData == IntPtr.Zero || cds.cbData == 0 || cds.cbData > 64 * 1024) return null;
        var buf = new byte[cds.cbData];
        Marshal.Copy(cds.lpData, buf, 0, buf.Length);
        return buf;
    }

    // ------------------------------------------------------------------ Shell_NotifyIcon

    private static int I32(byte[] b, int off) => off + 4 <= b.Length ? BitConverter.ToInt32(b, off) : 0;
    private static uint U32(byte[] b, int off) => off + 4 <= b.Length ? BitConverter.ToUInt32(b, off) : 0;

    private static string Str(byte[] b, int off, int maxChars)
    {
        if (off >= b.Length) return "";
        var bytes = Math.Min(maxChars * 2, b.Length - off) & ~1;
        var s = Encoding.Unicode.GetString(b, off, bytes);
        var nul = s.IndexOf('\0');
        return nul >= 0 ? s[..nul] : s;
    }

    /// <summary>Handles one Shell_NotifyIcon request. Returns the TRUE/FALSE result for the caller.</summary>
    private bool HandleTrayData(byte[] b)
    {
        if (b.Length < MinPayload) { Log.Warn("Tray", $"Tray payload too short ({b.Length} bytes)"); return false; }
        if (U32(b, 0) != TrayDataSignature) { Log.Warn("Tray", $"Tray payload bad signature 0x{U32(b, 0):X}"); return false; }

        var op = U32(b, OffMessage);
        var owner = new IntPtr(I32(b, OffHwnd)); // 32-bit handle, sign-extended
        var id = U32(b, OffId);
        var flags = U32(b, OffFlags);
        Guid? guid = null;
        if ((flags & NIF_GUID) != 0 && b.Length >= OffGuid + 16)
        {
            var g = new Guid(b.AsSpan(OffGuid, 16));
            if (g != Guid.Empty) guid = g;
        }

        TrayIcon? icon;
        lock (_lock) icon = FindIcon(owner, id, guid);
        var pname = icon?.ProcessName ?? GetProcessName(owner);

        switch (op)
        {
            case NIM_ADD:
            {
                if (icon != null)
                {
                    Log.Debug("Tray", $"NIM_ADD for existing icon {icon.Key} ({pname}) -> FALSE");
                    return false;
                }
                icon = new TrayIcon { OwnerHwnd = owner, Id = id, Guid = guid, ProcessName = pname };
                ApplyFields(icon, b, flags, isAdd: true);
                lock (_lock) _icons.Add(icon);
                Log.Info("Tray", $"Icon added: {pname} (hwnd 0x{owner.ToInt64():X}, id {id}, guid {guid?.ToString() ?? "-"}, " +
                                 $"callback 0x{icon.CallbackMessage:X}, tip '{icon.Tooltip}', hidden {icon.Hidden})");
                RaiseIconsChanged();
                return true;
            }
            case NIM_MODIFY:
            {
                if (icon == null)
                {
                    Log.Debug("Tray", $"NIM_MODIFY for unknown icon 0x{owner.ToInt64():X}:{id} ({pname}) -> FALSE");
                    return false;
                }
                ApplyFields(icon, b, flags, isAdd: false);
                Log.Debug("Tray", $"Icon modified: {pname} {icon.Key} flags 0x{flags:X} tip '{icon.Tooltip}' hidden {icon.Hidden}");
                RaiseIconsChanged();
                return true;
            }
            case NIM_DELETE:
            {
                if (icon == null)
                {
                    Log.Debug("Tray", $"NIM_DELETE for unknown icon 0x{owner.ToInt64():X}:{id} ({pname}) -> FALSE");
                    return false;
                }
                lock (_lock) _icons.Remove(icon);
                Log.Info("Tray", $"Icon deleted: {pname} {icon.Key}");
                RaiseIconsChanged();
                return true;
            }
            case NIM_SETFOCUS:
                Log.Debug("Tray", $"NIM_SETFOCUS {pname} -> {(icon != null ? "TRUE" : "FALSE")}");
                return icon != null;
            case NIM_SETVERSION:
            {
                if (icon == null) { Log.Debug("Tray", $"NIM_SETVERSION for unknown icon ({pname}) -> FALSE"); return false; }
                var ver = U32(b, OffVersion);
                if (ver > 4) { Log.Warn("Tray", $"NIM_SETVERSION {ver} from {pname} unsupported -> FALSE"); return false; }
                icon.Version = ver;
                Log.Debug("Tray", $"Icon {pname} {icon.Key} version set to {ver}");
                return true;
            }
            default:
                Log.Warn("Tray", $"Unknown Shell_NotifyIcon message {op} from {pname}");
                return false;
        }
    }

    private void ApplyFields(TrayIcon icon, byte[] b, uint flags, bool isAdd)
    {
        if ((flags & NIF_MESSAGE) != 0) icon.CallbackMessage = U32(b, OffCallback);

        if ((flags & NIF_ICON) != 0)
        {
            var hIcon = new IntPtr(I32(b, OffHIcon));
            var png = ConvertIcon(hIcon, icon.ProcessName);
            if (png != null) { icon.IconPng = png; icon.IconRevision++; }
            else if (hIcon == IntPtr.Zero) { icon.IconPng = null; icon.IconRevision++; } // app explicitly cleared the icon
        }

        if ((flags & NIF_TIP) != 0)
            icon.Tooltip = Str(b, OffTip, 128);

        if ((flags & NIF_STATE) != 0)
        {
            var mask = U32(b, OffStateMask);
            var state = U32(b, OffState);
            if ((mask & NIS_HIDDEN) != 0) icon.Hidden = (state & NIS_HIDDEN) != 0;
        }

        if ((flags & NIF_INFO) != 0)
        {
            var text = Str(b, OffInfo, 256);
            if (text.Length > 0)
                Log.Debug("Tray", $"Balloon from {icon.ProcessName}: '{Str(b, OffInfoTitle, 64)}' / '{text}' (balloons are not displayed)");
        }
        if (isAdd && (flags & NIF_SHOWTIP) != 0)
            Log.Debug("Tray", $"{icon.ProcessName} requested NIF_SHOWTIP");
    }

    private static TrayIcon? FindIconIn(List<TrayIcon> list, IntPtr owner, uint id, Guid? guid)
    {
        if (guid != null)
        {
            var byGuid = list.FirstOrDefault(i => i.Guid == guid);
            if (byGuid != null) return byGuid;
        }
        return list.FirstOrDefault(i => i.OwnerHwnd == owner && i.Id == id);
    }

    private TrayIcon? FindIcon(IntPtr owner, uint id, Guid? guid) => FindIconIn(_icons, owner, id, guid);

    /// <summary>The HICON belongs to another process: copy, convert to PNG bytes, destroy the copy.</summary>
    private static byte[]? ConvertIcon(IntPtr hIcon, string process)
    {
        if (hIcon == IntPtr.Zero) return null;
        var copy = Native.ShCopyIcon(hIcon);
        if (copy == IntPtr.Zero)
        {
            Log.Warn("Tray", $"CopyIcon(0x{hIcon.ToInt64():X}) failed for {process}, Win32 error {Marshal.GetLastWin32Error()}");
            return null;
        }
        try
        {
            return IconPng.FromHIcon(copy);
        }
        catch (Exception ex)
        {
            Log.Warn("Tray", $"Converting icon from {process} failed", ex);
            return null;
        }
        finally
        {
            if (!Native.ShDestroyIcon(copy))
                Log.Debug("Tray", $"DestroyIcon(copy) failed, Win32 error {Marshal.GetLastWin32Error()}");
        }
    }

    private static string GetProcessName(IntPtr hwnd)
    {
        try
        {
            var pid = Native.ShGetWindowPid(hwnd);
            if (pid == 0) return "?";
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        catch { return "?"; }
    }

    // ------------------------------------------------------------------ appbar (dwData == 3)

    private IntPtr HandleAppBar(byte[] b)
    {
        // APPBARMSGDATA: abd(cbSize@0 hWnd@4 cb@8 edge@12 rc@16 lParam@32 [8 bytes]) dwMessage@40 hSharedMem@44 pid@48
        if (b.Length < 52) { Log.Debug("Tray", $"AppBar payload too short ({b.Length})"); return IntPtr.Zero; }
        var message = U32(b, 40);
        var hShared = new IntPtr(I32(b, 44));
        var pid = U32(b, 48);
        Log.Debug("Tray", $"AppBar message {message} from pid {pid}");

        switch (message)
        {
            case Native.Sh.ABM_GETTASKBARPOS:
                var r = BarRect;
                if (hShared != IntPtr.Zero)
                {
                    var p = Native.ShLockShared(hShared, pid);
                    if (p == IntPtr.Zero)
                    {
                        Log.Debug("Tray", $"SHLockShared failed for pid {pid}, Win32 error {Marshal.GetLastWin32Error()}");
                        return IntPtr.Zero;
                    }
                    try
                    {
                        Marshal.WriteInt32(p, 16, r.Left); Marshal.WriteInt32(p, 20, r.Top);
                        Marshal.WriteInt32(p, 24, r.Right); Marshal.WriteInt32(p, 28, r.Bottom);
                        Marshal.WriteInt32(p, 12, r.Top <= 0 ? 1 /*ABE_TOP*/ : 3 /*ABE_BOTTOM*/);
                    }
                    finally { Native.ShUnlockShared(p); }
                }
                return (IntPtr)1;
            case Native.Sh.ABM_GETSTATE:
            case Native.Sh.ABM_GETAUTOHIDEBAR:
                return IntPtr.Zero;
            case Native.Sh.ABM_NEW:
            case Native.Sh.ABM_REMOVE:
            case Native.Sh.ABM_QUERYPOS:
            case Native.Sh.ABM_SETPOS:
            case Native.Sh.ABM_ACTIVATE:
            case Native.Sh.ABM_SETAUTOHIDEBAR:
            case Native.Sh.ABM_WINDOWPOSCHANGED:
            case Native.Sh.ABM_SETSTATE:
                return (IntPtr)1;
            default:
                return IntPtr.Zero;
        }
    }

    private static RECT DefaultBarRect()
    {
        var mi = MONITORINFOEX.Create();
        var mon = Native.MonitorFromPoint(new POINT(0, 0), Native.MONITOR_DEFAULTTOPRIMARY);
        if (mon != IntPtr.Zero && Native.GetMonitorInfo(mon, ref mi))
            return new RECT(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Top + 30);
        return new RECT(0, 0, 1920, 30);
    }

    // ------------------------------------------------------------------ clicks

    public void SendClick(TrayIcon icon, TrayMouseButton button, bool doubleClick, int screenX, int screenY)
    {
        try
        {
            var owner = icon.OwnerHwnd;
            if (!Native.IsWindow(owner))
            {
                Log.Warn("Tray", $"SendClick: owner window of {icon.ProcessName} {icon.Key} no longer exists");
                return;
            }
            if (icon.CallbackMessage == 0)
            {
                Log.Warn("Tray", $"SendClick: {icon.ProcessName} {icon.Key} has no callback message");
                return;
            }

            // The app usually wants to show a window/menu: let it take the foreground.
            var pid = Native.ShGetWindowPid(owner);
            if (pid != 0 && !Native.AllowSetForegroundWindow((int)pid))
                Log.Debug("Tray", $"AllowSetForegroundWindow({pid}) failed, Win32 error {Marshal.GetLastWin32Error()}");

            uint down, up, dbl;
            switch (button)
            {
                case TrayMouseButton.Right: down = Native.Sh.WM_RBUTTONDOWN; up = Native.Sh.WM_RBUTTONUP; dbl = Native.Sh.WM_RBUTTONDBLCLK; break;
                case TrayMouseButton.Middle: down = Native.Sh.WM_MBUTTONDOWN; up = Native.Sh.WM_MBUTTONUP; dbl = Native.Sh.WM_MBUTTONDBLCLK; break;
                default: down = Native.Sh.WM_LBUTTONDOWN; up = Native.Sh.WM_LBUTTONUP; dbl = Native.Sh.WM_LBUTTONDBLCLK; break;
            }

            var v4 = icon.Version >= 4;
            // v4: wParam = MAKEWPARAM(x, y), lParam = MAKELPARAM(event, uID). Legacy: wParam = uID, lParam = event.
            IntPtr wp = v4 ? new IntPtr((int)(((uint)(ushort)screenX) | ((uint)(ushort)screenY << 16))) : new IntPtr(icon.Id);
            IntPtr LP(uint ev) => v4 ? new IntPtr((int)((ev & 0xFFFF) | ((icon.Id & 0xFFFF) << 16))) : new IntPtr(ev);
            bool Post(uint ev)
            {
                if (Native.PostMessage(owner, icon.CallbackMessage, wp, LP(ev))) return true;
                Log.Warn("Tray", $"PostMessage(0x{ev:X}) to {icon.ProcessName} failed, Win32 error {Marshal.GetLastWin32Error()}");
                return false;
            }

            if (doubleClick)
            {
                Post(dbl); Post(up);
            }
            else
            {
                Post(down); Post(up);
                if (v4)
                {
                    if (button == TrayMouseButton.Left) Post(Native.Sh.NIN_SELECT);
                    else if (button == TrayMouseButton.Right) Post(Native.Sh.WM_CONTEXTMENU);
                }
            }
            Log.Info("Tray", $"Click {button}{(doubleClick ? " (double)" : "")} -> {icon.ProcessName} {icon.Key} at ({screenX},{screenY}), version {icon.Version}");
        }
        catch (Exception ex)
        {
            Log.Error("Tray", "SendClick failed", ex);
        }
    }

    // ------------------------------------------------------------------ housekeeping

    private void RemoveDeadIcons()
    {
        List<TrayIcon> dead;
        lock (_lock) dead = _icons.Where(i => !Native.IsWindow(i.OwnerHwnd)).ToList();
        if (dead.Count == 0) return;
        lock (_lock) foreach (var d in dead) _icons.Remove(d);
        foreach (var d in dead)
            Log.Info("Tray", $"Icon removed (owner window gone): {d.ProcessName} {d.Key}");
        RaiseIconsChanged();
    }

    /// <summary>Raises IconsChanged on the UI thread, coalescing bursts (apps often add several icons at once).</summary>
    private void RaiseIconsChanged()
    {
        if (_changePending) return;
        _changePending = true;
        UiThread.Post(() =>
        {
            _changePending = false;
            Log.Guard("Tray", "IconsChanged handlers", () => IconsChanged?.Invoke());
        });
    }
}
