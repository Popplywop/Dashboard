using System.Runtime.InteropServices;
using MinShell.Core;
using MinShell.Interop;

namespace MinShell.Workspaces;

/// <summary>
/// Receives the shell hook notification we care about: a window flashing (HSHELL_FLASH). It is a hidden top-level window, not a message-only one: message-only windows do not
/// reliably get shell hook messages. Create and Stop on the UI thread; events are raised on it too.
/// </summary>
internal sealed class ShellHookWindow : NativeWindow
{
    private const string Area = "Workspaces";
    private const int HshellRedraw = 6;
    private const int HshellFlash = 0x8006; // HSHELL_REDRAW | HSHELL_HIGHBIT
    private const int WsPopup = unchecked((int)0x80000000), WsExToolWindow = 0x80;

    private uint _message;
    private bool _registered;

    public event Action<IntPtr>? Flash;
    public event Action<IntPtr>? Redraw;

    public void Start()
    {
        _message = Native.RegisterWindowMessage("SHELLHOOK");
        CreateHandle(new CreateParams { Caption = "MinShell ShellHook", Style = WsPopup, ExStyle = WsExToolWindow });
        _registered = Native.RegisterShellHookWindow(Handle);
        if (!_registered)
            Log.Warn(Area, $"RegisterShellHookWindow failed, Win32 error {Marshal.GetLastWin32Error()}; flashing windows will not be badged");
        else
            Log.Info(Area, "Shell hook window registered (flash notifications)");
    }

    public void Stop()
    {
        if (Handle == IntPtr.Zero) return;
        if (_registered && !Native.DeregisterShellHookWindow(Handle))
            Log.Warn(Area, $"DeregisterShellHookWindow failed, Win32 error {Marshal.GetLastWin32Error()}");
        _registered = false;
        DestroyHandle();
    }

    protected override void WndProc(ref Message m)
    {
        if (_message != 0 && (uint)m.Msg == _message)
        {
            var code = (int)m.WParam;
            var hwnd = m.LParam;
            try
            {
                if (code == HshellFlash) Flash?.Invoke(hwnd);
                else if (code == HshellRedraw) Redraw?.Invoke(hwnd);
            }
            catch (Exception ex) { Log.Error(Area, "Shell hook handler failed", ex); }
            return;
        }
        base.WndProc(ref m);
    }
}
