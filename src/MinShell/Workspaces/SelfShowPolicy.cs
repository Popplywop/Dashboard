namespace MinShell.Workspaces;

public enum SelfShowAction
{
    /// <summary>Nothing to do.</summary>
    Ignore,
    /// <summary>Window is on a workspace where it belongs: just record that it is visible.</summary>
    Track,
    /// <summary>Hide it again and badge its workspace.</summary>
    HideWithAttention,
    /// <summary>Hide it again without a badge.</summary>
    HideQuietly,
    /// <summary>Stop fighting it, but still badge its workspace.</summary>
    LeaveVisibleWithAttention,
    /// <summary>Stop fighting it, no badge.</summary>
    LeaveVisible,
}

/// <summary>What to do when a managed window shows itself (a SHOW event we did not cause directly).</summary>
public static class SelfShowPolicy
{
    public static SelfShowAction Decide(bool onActiveOrSticky, bool recentlyOwn, bool isVisible, bool reshowedTooOften)
    {
        // Visible where it belongs is fine. Within the own-action window it is most likely the echo of our own show
        // (WinEvents arrive asynchronously), so there is nothing to record.
        if (onActiveOrSticky) return recentlyOwn ? SelfShowAction.Ignore : SelfShowAction.Track;

        // The event is late: the window is hidden again by now (we hid it, or the app did), so nothing is wrong.
        if (!isVisible) return SelfShowAction.Ignore;

        // An app that re-shows itself in a loop would burn CPU and flicker if we kept hiding it; the next switch hides
        // it. This also has to cover the quiet path, or an app that re-shows itself right after every hide would loop.
        if (reshowedTooOften) return recentlyOwn ? SelfShowAction.LeaveVisible : SelfShowAction.LeaveVisibleWithAttention;

        // Visible on an inactive workspace right after our own action: either an app reacting to being hidden, or the
        // late echo of our own show during a fast switch. We cannot tell which, so hide it again, but a badge would be
        // wrong in the second case.
        if (recentlyOwn) return SelfShowAction.HideQuietly;

        return SelfShowAction.HideWithAttention;
    }
}
