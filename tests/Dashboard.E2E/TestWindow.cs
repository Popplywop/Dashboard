using System.Diagnostics;

namespace Dashboard.E2E;

/// <summary>One DashboardTestWindow.exe process and its top-level window.</summary>
public sealed class TestWindow
{
    public TestWindow(Process process, IntPtr hwnd, string title)
    {
        Process = process;
        Hwnd = hwnd;
        Title = title;
    }

    public Process Process { get; }
    public IntPtr Hwnd { get; internal set; }
    /// <summary>The title the test last set; the window may have been renamed by <see cref="SetTitle"/>.</summary>
    public string Title { get; private set; }

    public bool IsVisible => Win32.IsVisible(Hwnd);
    public Rect Rect => Win32.WindowRect(Hwnd);
    public bool IsZoomed => Win32.Zoomed(Hwnd);
    public bool IsForeground => Win32.Foreground() == Hwnd;

    public void SetTitle(string title)
    {
        Win32.SetTitle(Hwnd, title);
        Title = title;
    }

    public void Flash(uint count = 5) => Win32.Flash(Hwnd, count);

    public void Show(int cmd = Win32.SW_SHOW) => Win32.Show(Hwnd, cmd);
    public void ShowNoActivate() => Win32.Show(Hwnd, Win32.SW_SHOWNOACTIVATE);

    /// <summary>
    /// Brings the window to the foreground (Shift tap first so Windows allows it) and waits until it is and stays
    /// there for a moment, so a late self-activation of another window cannot take it away. Retries up to 3 times.
    /// </summary>
    public void Focus(TimeSpan? timeout = null)
    {
        const int attempts = 3;
        for (var i = 1; ; i++)
        {
            try
            {
                Win32.TapShift();
                Win32.SetForeground(Hwnd);
                Wait.Until(() => IsForeground, timeout ?? TimeSpan.FromSeconds(3), $"'{Title}' becomes the foreground window");
                Wait.Stays(() => IsForeground, TimeSpan.FromMilliseconds(200), $"'{Title}' stays the foreground window");
                return;
            }
            catch (Exception ex) when (i < attempts && ex is TimeoutException or InvalidOperationException) { }
        }
    }

    public override string ToString() => $"{Title} (0x{Hwnd.ToInt64():X})";
}
