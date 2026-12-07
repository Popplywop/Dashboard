using System.Runtime.InteropServices;
using System.Text;

namespace MinShell.Interop;

// P/Invokes for window tracking / workspaces / window commands.
// Everything here is prefixed "Wm" so it can never collide with declarations
// other areas add to the Native partial class in parallel.
internal static partial class Native
{
    public delegate void WmWinEventProc(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild,
        uint eventThread, uint eventTime);

    /// <summary>WinEvent constants used by the window tracker.</summary>
    public static class WmEvents
    {
        public const uint SYSTEM_FOREGROUND = 0x0003;
        public const uint SYSTEM_MINIMIZESTART = 0x0016;
        public const uint SYSTEM_MINIMIZEEND = 0x0017;
        public const uint OBJECT_DESTROY = 0x8001;
        public const uint OBJECT_SHOW = 0x8002;
        public const uint OBJECT_HIDE = 0x8003;
        public const uint OBJECT_NAMECHANGE = 0x800C;
        public const uint OBJECT_CLOAKED = 0x8017;
        public const uint OBJECT_UNCLOAKED = 0x8018;
        public const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        public const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
        public const int OBJID_WINDOW = 0;
    }

    public const uint WmGA_ROOT = 2;
    public const int WmMDT_EFFECTIVE_DPI = 0;
    public const uint WmPROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("user32.dll", EntryPoint = "SetWinEventHook", SetLastError = true)]
    public static extern IntPtr WmSetWinEventHook(uint min, uint max, IntPtr hmod, WmWinEventProc proc,
        uint pid, uint thread, uint flags);

    [DllImport("user32.dll", EntryPoint = "UnhookWinEvent", SetLastError = true)]
    public static extern bool WmUnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll", EntryPoint = "IsHungAppWindow")]
    public static extern bool WmIsHungAppWindow(IntPtr hwnd);

    [DllImport("kernel32.dll", EntryPoint = "OpenProcess", SetLastError = true)]
    public static extern IntPtr WmOpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll", EntryPoint = "CloseHandle")]
    public static extern bool WmCloseHandle(IntPtr h);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool WmQueryFullProcessImageName(IntPtr proc, uint flags, StringBuilder sb, ref int size);
}
