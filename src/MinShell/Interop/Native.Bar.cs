using System.Runtime.InteropServices;

namespace MinShell.Interop;

// P/Invokes used by the status bar (AppBar registration, work area, system stats).
// Struct names are prefixed with "Bar" and the functions live in the nested BarApi class
// so they can never collide with other agents' Native.*.cs files.

[StructLayout(LayoutKind.Sequential)]
internal struct BarAppBarData
{
    public int cbSize;
    public IntPtr hWnd;
    public uint uCallbackMessage;
    public uint uEdge;
    public RECT rc;
    public IntPtr lParam;

    public static BarAppBarData Create(IntPtr hwnd) =>
        new() { cbSize = Marshal.SizeOf<BarAppBarData>(), hWnd = hwnd };
}

[StructLayout(LayoutKind.Sequential)]
internal struct BarFileTime
{
    public uint Low, High;
    public readonly ulong Value => ((ulong)High << 32) | Low;
}

[StructLayout(LayoutKind.Sequential)]
internal struct BarMemoryStatusEx
{
    public uint dwLength, dwMemoryLoad;
    public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile,
        ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
}

[StructLayout(LayoutKind.Sequential)]
internal struct BarSystemPowerStatus
{
    public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
    public uint BatteryLifeTime, BatteryFullLifeTime;
}

internal static partial class Native
{
    internal static class BarApi
    {
        // AppBar messages / edges / notifications
        public const uint ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3;
        public const uint ABE_LEFT = 0, ABE_TOP = 1, ABE_RIGHT = 2, ABE_BOTTOM = 3;
        public const int ABN_STATECHANGE = 0, ABN_POSCHANGED = 1, ABN_FULLSCREENAPP = 2, ABN_WINDOWARRANGE = 3;

        public const uint SPI_SETWORKAREA = 0x002F;
        public const uint SPIF_SENDCHANGE = 0x0002;

        public const int WM_DPICHANGED = 0x02E0;

        [DllImport("shell32.dll")]
        public static extern UIntPtr SHAppBarMessage(uint message, ref BarAppBarData data);

        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
        public static extern bool SystemParametersInfoRect(uint action, uint param, ref RECT rect, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetSystemTimes(out BarFileTime idle, out BarFileTime kernel, out BarFileTime user);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GlobalMemoryStatusEx(ref BarMemoryStatusEx status);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetSystemPowerStatus(out BarSystemPowerStatus status);
    }
}
