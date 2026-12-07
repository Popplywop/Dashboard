namespace MinShell.Workspaces;

/// <summary>
/// The attention policy in one testable place: which events flag a workspace and which clear it. Every method returns
/// true when the set of flagged workspaces changed. UI thread only.
/// </summary>
public sealed class AttentionState
{
    private readonly AttentionTracker _tracker = new();

    public bool IsFlagged(int ws) => _tracker.IsFlagged(ws);
    public IReadOnlyCollection<int> FlaggedWorkspaces => _tracker.FlaggedWorkspaces;

    public bool OnFlash(IntPtr hwnd, int? workspace, int active, bool sticky) => Flag(hwnd, workspace, active, sticky);
    public bool OnForegroundAttempt(IntPtr hwnd, int? workspace, int active, bool sticky) => Flag(hwnd, workspace, active, sticky);
    public bool OnShownItself(IntPtr hwnd, int? workspace, int active, bool sticky) => Flag(hwnd, workspace, active, sticky);

    /// <summary>
    /// Never clears. HSHELL_REDRAW is the only "stopped flashing" signal, but Windows also sends it for title changes,
    /// and chat apps change their title (unread counts) exactly when they are asking for attention.
    /// </summary>
    public bool OnRedraw(IntPtr hwnd) => false;

    /// <summary>Never clears, for the same reason as <see cref="OnRedraw"/>.</summary>
    public bool OnTitleChanged(IntPtr hwnd) => false;

    /// <summary>Visiting a workspace is the acknowledgement.</summary>
    public bool OnVisited(int ws) => _tracker.ClearWorkspace(ws);
    public bool OnRemoved(IntPtr hwnd) => _tracker.ClearWindow(hwnd);
    public bool OnMoved(IntPtr hwnd) => _tracker.ClearWindow(hwnd);
    public bool OnMadeSticky(IntPtr hwnd) => _tracker.ClearWindow(hwnd);

    public bool OnRestoreAll()
    {
        var any = _tracker.FlaggedWorkspaces.Count > 0;
        _tracker.Clear();
        return any;
    }

    public bool OnWorkspaceCountChanged(int count)
    {
        var changed = false;
        foreach (var ws in _tracker.FlaggedWorkspaces.Where(w => w >= count).ToList())
            changed |= _tracker.ClearWorkspace(ws);
        return changed;
    }

    private bool Flag(IntPtr hwnd, int? workspace, int active, bool sticky) =>
        workspace is { } ws && ws != active && !sticky && _tracker.Mark(hwnd, ws);
}
