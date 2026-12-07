namespace MinShell.Workspaces;

/// <summary>
/// Which workspaces have a window asking for attention (flashing, or trying to take the foreground while hidden).
/// Tracked per window so a workspace stays flagged until the last such window is dealt with. UI thread only.
/// </summary>
public sealed class AttentionTracker
{
    private readonly Dictionary<IntPtr, int> _byWindow = new();

    public IReadOnlyCollection<int> FlaggedWorkspaces => _byWindow.Values.Distinct().Order().ToArray();

    public bool IsFlagged(int workspace) => _byWindow.ContainsValue(workspace);

    /// <summary>Returns true when the set of flagged workspaces changed.</summary>
    public bool Mark(IntPtr hwnd, int workspace)
    {
        if (_byWindow.TryGetValue(hwnd, out var old))
        {
            if (old == workspace) return false;
            _byWindow[hwnd] = workspace;
            return true; // the flag moved: the old workspace may have lost it, the new one gained it
        }
        var wasFlagged = IsFlagged(workspace);
        _byWindow[hwnd] = workspace;
        return !wasFlagged;
    }

    public bool ClearWindow(IntPtr hwnd)
    {
        if (!_byWindow.Remove(hwnd, out var ws)) return false;
        return !IsFlagged(ws);
    }

    public bool ClearWorkspace(int workspace)
    {
        var windows = _byWindow.Where(kv => kv.Value == workspace).Select(kv => kv.Key).ToList();
        foreach (var w in windows) _byWindow.Remove(w);
        return windows.Count > 0;
    }

    public void Clear() => _byWindow.Clear();
}
