using System.Runtime.InteropServices;

namespace MinShell.Interop;

internal static partial class Native
{
    /// <summary>Delivers HSHELL_* notifications (the "SHELLHOOK" message) to a top-level window.</summary>
    [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterShellHookWindow(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool DeregisterShellHookWindow(IntPtr hwnd);
}
