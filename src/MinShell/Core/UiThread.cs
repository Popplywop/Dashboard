namespace MinShell.Core;

/// <summary>
/// The shell's UI thread (the WinForms message-loop thread). Replaces WPF's Dispatcher:
/// hooks, WinEvents and every window live on this thread, and events raised elsewhere are marshalled here.
/// Exceptions thrown by posted actions surface through Application.ThreadException (logged, swallowed).
/// </summary>
public static class UiThread
{
    private static SynchronizationContext? _context;
    private static int _threadId;

    /// <summary>Call once on the UI thread after a WindowsFormsSynchronizationContext is installed.</summary>
    public static void Initialize()
    {
        _context = SynchronizationContext.Current
            ?? throw new InvalidOperationException("UiThread.Initialize needs a SynchronizationContext (call it on the WinForms thread)");
        _threadId = Environment.CurrentManagedThreadId;
    }

    public static bool IsInitialized => _context != null;

    /// <summary>True on the UI thread (and before initialization, where everything runs inline).</summary>
    public static bool CheckAccess() => _context == null || Environment.CurrentManagedThreadId == _threadId;

    /// <summary>Queues an action on the UI thread; runs it inline before initialization.</summary>
    public static void Post(Action action)
    {
        if (_context == null) { action(); return; }
        _context.Post(static state => ((Action)state!)(), action);
    }

    /// <summary>Runs inline on the UI thread, otherwise queues it.</summary>
    public static void Run(Action action)
    {
        if (CheckAccess()) action(); else Post(action);
    }

    /// <summary>Runs on the UI thread and waits for it.</summary>
    public static void Invoke(Action action)
    {
        if (CheckAccess()) { action(); return; }
        _context!.Send(static state => ((Action)state!)(), action);
    }

    /// <summary>A UI-thread timer. Interval in milliseconds; not started.</summary>
    public static System.Windows.Forms.Timer CreateTimer(int intervalMs, Action tick, string area, string what)
    {
        var timer = new System.Windows.Forms.Timer { Interval = intervalMs };
        timer.Tick += (_, _) => Log.Guard(area, what, tick);
        return timer;
    }
}
