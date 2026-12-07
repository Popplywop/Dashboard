using System.Runtime.InteropServices;

namespace MinShell.Interop;

// P/Invokes and layouts used by the Shell area (tray host, taskbar hider, desktop window,
// startup apps). Everything here is prefixed "Sh" (or nested in Native.Sh) so it can never
// collide with declarations other subsystems add to the Native partial class.

internal static partial class Native
{
    /// <summary>Constants for the Shell area.</summary>
    internal static class Sh
    {
        // window messages
        public const uint WM_DESTROY = 0x0002, WM_WINDOWPOSCHANGING = 0x0046, WM_COPYDATA = 0x004A,
            WM_DISPLAYCHANGE = 0x007E, WM_SETTINGCHANGE = 0x001A, WM_CONTEXTMENU = 0x007B,
            WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202, WM_LBUTTONDBLCLK = 0x0203,
            WM_RBUTTONDOWN = 0x0204, WM_RBUTTONUP = 0x0205, WM_RBUTTONDBLCLK = 0x0206,
            WM_MBUTTONDOWN = 0x0207, WM_MBUTTONUP = 0x0208, WM_MBUTTONDBLCLK = 0x0209,
            NIN_SELECT = 0x0400, NIN_KEYSELECT = 0x0401;

        public static readonly IntPtr HWND_BROADCAST = new(0xFFFF);

        // appbar
        public const uint ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3, ABM_GETSTATE = 4,
            ABM_GETTASKBARPOS = 5, ABM_ACTIVATE = 6, ABM_GETAUTOHIDEBAR = 7, ABM_SETAUTOHIDEBAR = 8,
            ABM_WINDOWPOSCHANGED = 9, ABM_SETSTATE = 10;
        public const int ABS_AUTOHIDE = 0x1, ABS_ALWAYSONTOP = 0x2;

        // system metrics (virtual screen)
        public const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;

        public const uint SPI_SETDESKWALLPAPER = 0x0014;

        // token
        public const uint TOKEN_QUERY = 0x0008;
        public const int TokenStatistics = 10;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    public delegate IntPtr ShWndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct ShWndClassEx
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ShCopyData
    {
        public UIntPtr dwData;
        public uint cbData;
        public IntPtr lpData;
    }

    /// <summary>APPBARDATA as used by SHAppBarMessage (native-bitness layout).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ShAppBarData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ShWindowPos
    {
        public IntPtr hwnd, hwndInsertAfter;
        public int x, y, cx, cy;
        public uint flags;
    }

    // ---- window class / window ----
    [DllImport("user32.dll", EntryPoint = "RegisterClassExW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern ushort ShRegisterClassEx(ref ShWndClassEx wc);

    [DllImport("user32.dll", EntryPoint = "UnregisterClassW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool ShUnregisterClass(string className, IntPtr hInstance);

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr ShCreateWindowEx(uint exStyle, string className, string? title, uint style,
        int x, int y, int cx, int cy, IntPtr parent, IntPtr menu, IntPtr hInstance, IntPtr param);

    [DllImport("user32.dll", EntryPoint = "DestroyWindow", SetLastError = true)]
    public static extern bool ShDestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    public static extern IntPtr ShDefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)]
    public static extern IntPtr ShGetModuleHandle(string? name);

    [DllImport("user32.dll", EntryPoint = "SendNotifyMessageW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool ShSendNotifyMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "GetSystemMetrics")]
    public static extern int ShGetSystemMetrics(int index);

    // ---- icons ----
    [DllImport("user32.dll", EntryPoint = "CopyIcon", SetLastError = true)]
    public static extern IntPtr ShCopyIcon(IntPtr hIcon);

    [DllImport("user32.dll", EntryPoint = "DestroyIcon", SetLastError = true)]
    public static extern bool ShDestroyIcon(IntPtr hIcon);

    // ---- appbar ----
    [DllImport("shell32.dll", EntryPoint = "SHAppBarMessage")]
    public static extern UIntPtr ShAppBarMessage(uint message, ref ShAppBarData data);

    // shared-memory helpers used by the appbar protocol (exported by ordinal from shlwapi)
    [DllImport("shlwapi.dll", EntryPoint = "#8")]
    public static extern IntPtr ShLockShared(IntPtr hMem, uint pid);

    [DllImport("shlwapi.dll", EntryPoint = "#9")]
    public static extern bool ShUnlockShared(IntPtr pv);

    // ---- process token (logon session id) ----
    [DllImport("kernel32.dll", EntryPoint = "GetCurrentProcess")]
    public static extern IntPtr ShGetCurrentProcess();

    [DllImport("advapi32.dll", EntryPoint = "OpenProcessToken", SetLastError = true)]
    public static extern bool ShOpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", EntryPoint = "GetTokenInformation", SetLastError = true)]
    public static extern bool ShGetTokenInformation(IntPtr token, int infoClass, IntPtr info, int length, out int returned);

    [DllImport("kernel32.dll", EntryPoint = "CloseHandle")]
    public static extern bool ShCloseHandle(IntPtr handle);

    /// <summary>Enumerates top-level windows of a given class.</summary>
    public static List<IntPtr> ShFindTopLevelByClass(string className)
    {
        var result = new List<IntPtr>();
        EnumWindows((h, _) =>
        {
            if (GetWindowClass(h) == className) result.Add(h);
            return true;
        }, IntPtr.Zero);
        return result;
    }

    public static uint ShGetWindowPid(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        return pid;
    }
}
