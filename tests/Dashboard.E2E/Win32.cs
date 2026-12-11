using System.Runtime.InteropServices;
using System.Text;

namespace Dashboard.E2E;

public readonly record struct Rect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public int CenterX => (Left + Right) / 2;
    public int CenterY => (Top + Bottom) / 2;
    public override string ToString() => $"{Left},{Top},{Right},{Bottom}";
}

public static class Win32
{
    public const int SW_HIDE = 0, SW_SHOWNORMAL = 1, SW_SHOWNOACTIVATE = 4, SW_SHOW = 5;

    private const uint INPUT_KEYBOARD = 1, KEYEVENTF_EXTENDEDKEY = 1, KEYEVENTF_KEYUP = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }

    // Size 40 and the union at offset 8 are the x64 layout of INPUT; SendInput rejects any other cbSize.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public KEYBDINPUT ki; }

    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO { public uint cbSize; public IntPtr hwnd; public uint dwFlags; public uint uCount; public uint dwTimeout; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int L, T, R, B; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public uint cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] private static extern bool FlashWindowEx(ref FLASHWINFO f);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetWindowText(IntPtr h, string s);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int index);

    // ---- keyboard

    private static readonly Dictionary<string, ushort> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["win"] = 0x5B, ["alt"] = 0x12, ["ctrl"] = 0x11, ["shift"] = 0x10, ["tab"] = 0x09, ["enter"] = 0x0D,
        ["space"] = 0x20, ["esc"] = 0x1B, ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28, ["f4"] = 0x73,
    };

    public static ushort Vk(string name)
    {
        if (Names.TryGetValue(name, out var vk)) return vk;
        if (name.Length == 1 && char.IsAsciiLetterOrDigit(name[0])) return char.ToUpperInvariant(name[0]); // VK equals the ASCII code for A-Z and 0-9
        throw new ArgumentException($"unknown key '{name}'");
    }

    public static void Key(ushort vk, bool up)
    {
        var flags = up ? KEYEVENTF_KEYUP : 0u;
        if (vk is >= 0x25 and <= 0x28 or 0x5B) flags |= KEYEVENTF_EXTENDEDKEY;
        var input = new INPUT { type = INPUT_KEYBOARD };
        input.ki.wVk = vk;
        input.ki.dwFlags = flags;
        if (SendInput(1, [input], Marshal.SizeOf<INPUT>()) != 1)
            throw new InvalidOperationException($"SendInput failed (vk 0x{vk:X}, error {Marshal.GetLastWin32Error()})");
    }

    public static void KeyDown(string name) => Key(Vk(name), false);
    public static void KeyUp(string name) => Key(Vk(name), true);

    /// <summary>Presses "win+alt+shift+left": modifiers down in order, hold, release in reverse order.</summary>
    public static void Combo(string combo, int holdMs = 60)
    {
        var parts = combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var pressed = new List<string>();
        try
        {
            foreach (var p in parts)
            {
                KeyDown(p);
                pressed.Add(p);
                Thread.Sleep(20);
            }
            Thread.Sleep(holdMs);
        }
        finally
        {
            // Never leave a modifier stuck down on the user's desktop, even if a key name was wrong.
            for (var i = pressed.Count - 1; i >= 0; i--)
            {
                KeyUp(pressed[i]);
                Thread.Sleep(20);
            }
        }
    }

    /// <summary>A bare Shift tap. Windows then lets this process call SetForegroundWindow.</summary>
    public static void TapShift()
    {
        Key(0x10, false);
        Key(0x10, true);
    }

    // ---- windows

    public static bool IsVisible(IntPtr h) => IsWindowVisible(h);
    public static bool Zoomed(IntPtr h) => IsZoomed(h);
    public static IntPtr Foreground() => GetForegroundWindow();
    public static bool SetForeground(IntPtr h) => SetForegroundWindow(h);
    public static bool Show(IntPtr h, int cmd) => ShowWindow(h, cmd);
    public static bool SetTitle(IntPtr h, string title) => SetWindowText(h, title);

    public static Rect WindowRect(IntPtr h)
    {
        GetWindowRect(h, out var r);
        return new Rect(r.L, r.T, r.R, r.B);
    }

    public static string Title(IntPtr h)
    {
        var sb = new StringBuilder(512);
        GetWindowText(h, sb, sb.Capacity);
        return sb.ToString();
    }

    public static string ClassName(IntPtr h)
    {
        var sb = new StringBuilder(256);
        GetClassName(h, sb, sb.Capacity);
        return sb.ToString();
    }

    public static uint ProcessId(IntPtr h)
    {
        GetWindowThreadProcessId(h, out var pid);
        return pid;
    }

    /// <summary>WM_CLOSE. Unlike Process.CloseMainWindow this also reaches windows the shell has hidden.</summary>
    public static void PostClose(IntPtr h) => PostMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero);

    public static string ProcessNameOf(IntPtr h)
    {
        try { return System.Diagnostics.Process.GetProcessById((int)ProcessId(h)).ProcessName; }
        catch (ArgumentException) { return ""; }
    }

    /// <summary>WS_EX_TOPMOST in GWL_EXSTYLE: the window is always on top.</summary>
    public static bool IsTopMost(IntPtr h) => (GetWindowLongPtr(h, -20).ToInt64() & 0x8) != 0;

    public static List<IntPtr> TopLevelWindows()
    {
        var list = new List<IntPtr>();
        EnumWindows((h, _) => { list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }

    /// <summary>FLASHW_ALL | FLASHW_TIMERNOFG: flash caption and taskbar button until the window comes to the foreground.</summary>
    public static void Flash(IntPtr h, uint count = 5)
    {
        var f = new FLASHWINFO { hwnd = h, dwFlags = 3 | 0xC, uCount = count };
        f.cbSize = (uint)Marshal.SizeOf<FLASHWINFO>();
        FlashWindowEx(ref f);
    }

    /// <summary>Work area of the monitor the window is on (MONITOR_DEFAULTTONEAREST).</summary>
    public static Rect WorkArea(IntPtr h)
    {
        var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(MonitorFromWindow(h, 2), ref mi);
        return new Rect(mi.rcWork.L, mi.rcWork.T, mi.rcWork.R, mi.rcWork.B);
    }
}
