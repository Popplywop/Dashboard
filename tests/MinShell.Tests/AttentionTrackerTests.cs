using MinShell.Workspaces;

namespace MinShell.Tests;

public class AttentionTrackerTests
{
    private static readonly IntPtr W1 = new(1), W2 = new(2), W3 = new(3);

    [Fact]
    public void NewTracker_HasNothingFlagged()
    {
        var t = new AttentionTracker();

        Assert.Empty(t.FlaggedWorkspaces);
        Assert.False(t.IsFlagged(0));
    }

    [Fact]
    public void Mark_FlagsWorkspace_AndReportsChange()
    {
        var t = new AttentionTracker();

        Assert.True(t.Mark(W1, 2));

        Assert.True(t.IsFlagged(2));
        Assert.False(t.IsFlagged(1));
        Assert.Equal([2], t.FlaggedWorkspaces);
    }

    [Fact]
    public void Mark_SameWindowAgain_IsNoChange()
    {
        var t = new AttentionTracker();
        t.Mark(W1, 2);

        Assert.False(t.Mark(W1, 2));
    }

    [Fact]
    public void Mark_SecondWindowOnFlaggedWorkspace_IsNoChange()
    {
        var t = new AttentionTracker();
        t.Mark(W1, 2);

        Assert.False(t.Mark(W2, 2));
        Assert.Equal([2], t.FlaggedWorkspaces);
    }

    [Fact]
    public void Mark_SameWindowOnOtherWorkspace_MovesTheFlag()
    {
        var t = new AttentionTracker();
        t.Mark(W1, 2);

        Assert.True(t.Mark(W1, 4));

        Assert.False(t.IsFlagged(2));
        Assert.True(t.IsFlagged(4));
    }

    [Fact]
    public void ClearWindow_UnknownHandle_IsNoChange()
    {
        var t = new AttentionTracker();
        t.Mark(W1, 0);

        Assert.False(t.ClearWindow(W3));
        Assert.True(t.IsFlagged(0));
    }

    [Fact]
    public void ClearWindow_LastWindow_UnflagsWorkspace()
    {
        var t = new AttentionTracker();
        t.Mark(W1, 1);

        Assert.True(t.ClearWindow(W1));

        Assert.False(t.IsFlagged(1));
        Assert.Empty(t.FlaggedWorkspaces);
    }

    [Fact]
    public void ClearWindow_WhenAnotherWindowStillFlagsWorkspace_StaysFlagged()
    {
        var t = new AttentionTracker();
        t.Mark(W1, 1);
        t.Mark(W2, 1);

        Assert.False(t.ClearWindow(W1));
        Assert.True(t.IsFlagged(1));

        Assert.True(t.ClearWindow(W2));
        Assert.False(t.IsFlagged(1));
    }

    [Fact]
    public void ClearWorkspace_DropsAllItsWindows()
    {
        var t = new AttentionTracker();
        t.Mark(W1, 1);
        t.Mark(W2, 1);
        t.Mark(W3, 5);

        Assert.True(t.ClearWorkspace(1));

        Assert.False(t.IsFlagged(1));
        Assert.True(t.IsFlagged(5));
        Assert.False(t.ClearWindow(W1)); // already forgotten
        Assert.False(t.ClearWindow(W2));
    }

    [Fact]
    public void ClearWorkspace_NotFlagged_IsNoChange()
        => Assert.False(new AttentionTracker().ClearWorkspace(3));

    [Fact]
    public void FlaggedWorkspaces_IsASnapshot()
    {
        var t = new AttentionTracker();
        t.Mark(W1, 1);
        var snapshot = t.FlaggedWorkspaces;

        t.Mark(W2, 2);
        t.ClearWorkspace(1);

        Assert.Equal([1], snapshot);
        Assert.Equal([2], t.FlaggedWorkspaces);
    }

    [Fact]
    public void Clear_RemovesEverything()
    {
        var t = new AttentionTracker();
        t.Mark(W1, 1);
        t.Mark(W2, 2);

        t.Clear();

        Assert.Empty(t.FlaggedWorkspaces);
        Assert.False(t.ClearWindow(W1));
    }

    [Fact]
    public void Clear_OnEmpty_DoesNotThrow()
        => new AttentionTracker().Clear();

    [Fact]
    public void AttentionIsPerWorkspace_NotGlobal()
    {
        var t = new AttentionTracker();
        t.Mark(W1, 0);
        t.Mark(W2, 7);

        Assert.Equal([0, 7], t.FlaggedWorkspaces.OrderBy(i => i));
        Assert.False(t.IsFlagged(3));
    }

    [Fact]
    public void WorkspaceInfo_CarriesAttentionFlag()
    {
        var info = new MinShell.Core.WorkspaceInfo(0, "1", false, 2, true);

        Assert.True(info.Attention);
    }
}
