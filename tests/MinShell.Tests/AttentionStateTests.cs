using MinShell.Workspaces;

namespace MinShell.Tests;

public class AttentionStateTests
{
    private static readonly IntPtr W1 = new(1), W2 = new(2), W3 = new(3);

    private static AttentionState Flagged(int workspace = 2, int active = 0)
    {
        var s = new AttentionState();
        Assert.True(s.OnFlash(W1, workspace, active, false));
        return s;
    }

    [Fact]
    public void Flash_OnHiddenWorkspace_Flags()
    {
        var s = new AttentionState();

        Assert.True(s.OnFlash(W1, 2, 0, false));

        Assert.True(s.IsFlagged(2));
        Assert.Equal([2], s.FlaggedWorkspaces);
    }

    [Fact]
    public void ForegroundAttempt_AndShownItself_OnHiddenWorkspace_Flag()
    {
        var s = new AttentionState();

        Assert.True(s.OnForegroundAttempt(W1, 2, 0, false));
        Assert.True(s.OnShownItself(W2, 3, 0, false));

        Assert.Equal([2, 3], s.FlaggedWorkspaces.OrderBy(i => i));
    }

    [Fact]
    public void Flash_SecondWindowOnFlaggedWorkspace_ReportsNoChange()
    {
        var s = Flagged(2);

        Assert.False(s.OnFlash(W2, 2, 0, false));
    }

    [Fact]
    public void NoFlag_OnActiveWorkspace()
    {
        var s = new AttentionState();

        Assert.False(s.OnFlash(W1, 0, 0, false));
        Assert.False(s.OnForegroundAttempt(W1, 0, 0, false));
        Assert.False(s.OnShownItself(W1, 0, 0, false));
        Assert.Empty(s.FlaggedWorkspaces);
    }

    [Fact]
    public void NoFlag_ForStickyWindow()
    {
        var s = new AttentionState();

        Assert.False(s.OnFlash(W1, 2, 0, true));
        Assert.False(s.OnForegroundAttempt(W1, 2, 0, true));
        Assert.False(s.OnShownItself(W1, 2, 0, true));
        Assert.Empty(s.FlaggedWorkspaces);
    }

    [Fact]
    public void NoFlag_ForUnassignedWindow()
    {
        var s = new AttentionState();

        Assert.False(s.OnFlash(W1, null, 0, false));
        Assert.False(s.OnForegroundAttempt(W1, null, 0, false));
        Assert.False(s.OnShownItself(W1, null, 0, false));
        Assert.Empty(s.FlaggedWorkspaces);
    }

    [Fact]
    public void Badge_PersistsThroughRedrawAndTitleChanges()
    {
        var s = Flagged(2);

        for (var i = 0; i < 5; i++)
        {
            Assert.False(s.OnRedraw(W1));
            Assert.False(s.OnTitleChanged(W1));
        }

        Assert.True(s.IsFlagged(2));
    }

    [Fact]
    public void Badge_PersistsThroughForegroundAttemptOfAnotherWindowOnActiveWorkspace()
    {
        var s = Flagged(2, active: 0);

        Assert.False(s.OnForegroundAttempt(W2, 0, 0, false));

        Assert.True(s.IsFlagged(2));
    }

    [Fact]
    public void Badge_PersistsThroughVisitingADifferentWorkspace()
    {
        var s = Flagged(2);

        Assert.False(s.OnVisited(5));

        Assert.True(s.IsFlagged(2));
    }

    [Fact]
    public void Visit_ClearsThatWorkspaceOnly()
    {
        var s = Flagged(2);
        s.OnFlash(W2, 4, 0, false);

        Assert.True(s.OnVisited(2));

        Assert.False(s.IsFlagged(2));
        Assert.True(s.IsFlagged(4));
        Assert.False(s.OnVisited(2));
    }

    [Fact]
    public void Visit_ClearsAllWindowsFlaggingTheWorkspace()
    {
        var s = Flagged(2);
        s.OnFlash(W2, 2, 0, false);

        s.OnVisited(2);

        Assert.False(s.OnRemoved(W1));
        Assert.False(s.OnRemoved(W2));
        Assert.Empty(s.FlaggedWorkspaces);
    }

    [Fact]
    public void Removed_ClearsWindowFlag()
    {
        var s = Flagged(2);

        Assert.True(s.OnRemoved(W1));

        Assert.False(s.IsFlagged(2));
    }

    [Fact]
    public void Moved_ClearsWindowFlag()
    {
        var s = Flagged(2);

        Assert.True(s.OnMoved(W1));

        Assert.False(s.IsFlagged(2));
    }

    [Fact]
    public void MadeSticky_ClearsWindowFlag()
    {
        var s = Flagged(2);

        Assert.True(s.OnMadeSticky(W1));

        Assert.False(s.IsFlagged(2));
    }

    [Fact]
    public void WindowEvents_KeepWorkspaceFlagged_WhileAnotherWindowStillFlagsIt()
    {
        var s = Flagged(2);
        s.OnFlash(W2, 2, 0, false);

        Assert.False(s.OnRemoved(W1));
        Assert.True(s.IsFlagged(2));
        Assert.True(s.OnMoved(W2));
        Assert.False(s.IsFlagged(2));
    }

    [Fact]
    public void UnknownWindowEvents_AreNoChange()
    {
        var s = Flagged(2);

        Assert.False(s.OnRemoved(W3));
        Assert.False(s.OnMoved(W3));
        Assert.False(s.OnMadeSticky(W3));
        Assert.True(s.IsFlagged(2));
    }

    [Fact]
    public void RestoreAll_ClearsEverything()
    {
        var s = Flagged(2);
        s.OnFlash(W2, 4, 0, false);

        Assert.True(s.OnRestoreAll());

        Assert.Empty(s.FlaggedWorkspaces);
        Assert.False(s.OnRestoreAll());
    }

    [Fact]
    public void WorkspaceCountChanged_ClearsFlagsAtOrAboveNewCount()
    {
        var s = Flagged(1);
        s.OnFlash(W2, 3, 0, false);
        s.OnFlash(W3, 6, 0, false);

        Assert.True(s.OnWorkspaceCountChanged(3));

        Assert.True(s.IsFlagged(1));
        Assert.False(s.IsFlagged(3));
        Assert.False(s.IsFlagged(6));
        Assert.False(s.OnWorkspaceCountChanged(3));
    }

    [Fact]
    public void WorkspaceCountChanged_Growing_ChangesNothing()
    {
        var s = Flagged(2);

        Assert.False(s.OnWorkspaceCountChanged(20));
        Assert.True(s.IsFlagged(2));
    }

    [Fact]
    public void FlaggedWorkspaces_IsASnapshot()
    {
        var s = Flagged(2);
        var snapshot = s.FlaggedWorkspaces;

        s.OnVisited(2);

        Assert.Equal([2], snapshot);
    }
}
