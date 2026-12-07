using MinShell.Workspaces;

namespace MinShell.Tests;

public sealed class SelfShowPolicyTests
{
    // Arguments: onActiveOrSticky, recentlyOwn, isVisible, reshowedTooOften.
    [Theory]
    // On the active workspace (or sticky): nothing to hide; our own action is ignored, anything else is tracked.
    [InlineData(true, true, true, true, SelfShowAction.Ignore)]
    [InlineData(true, true, true, false, SelfShowAction.Ignore)]
    [InlineData(true, true, false, true, SelfShowAction.Ignore)]
    [InlineData(true, true, false, false, SelfShowAction.Ignore)]
    [InlineData(true, false, true, true, SelfShowAction.Track)]
    [InlineData(true, false, true, false, SelfShowAction.Track)]
    [InlineData(true, false, false, true, SelfShowAction.Track)]
    [InlineData(true, false, false, false, SelfShowAction.Track)]
    // Inactive workspace but the window is not visible: nothing to do.
    [InlineData(false, true, false, true, SelfShowAction.Ignore)]
    [InlineData(false, true, false, false, SelfShowAction.Ignore)]
    [InlineData(false, false, false, true, SelfShowAction.Ignore)]
    [InlineData(false, false, false, false, SelfShowAction.Ignore)]
    // Inactive workspace, visible, shown too often: stop fighting the window.
    [InlineData(false, true, true, true, SelfShowAction.LeaveVisible)]
    [InlineData(false, false, true, true, SelfShowAction.LeaveVisibleWithAttention)]
    // Inactive workspace, visible: hide it again; a show right after our own hide is no request for attention.
    [InlineData(false, true, true, false, SelfShowAction.HideQuietly)]
    [InlineData(false, false, true, false, SelfShowAction.HideWithAttention)]
    public void Decide_ReturnsTheExpectedAction(bool onActiveOrSticky, bool recentlyOwn, bool isVisible, bool reshowedTooOften, SelfShowAction expected)
        => Assert.Equal(expected, SelfShowPolicy.Decide(onActiveOrSticky, recentlyOwn, isVisible, reshowedTooOften));

    [Fact]
    public void SelfShowRightAfterOurOwnHide_OnAnInactiveWorkspace_IsHiddenAgain_NotIgnored()
        => Assert.Equal(SelfShowAction.HideQuietly, SelfShowPolicy.Decide(false, true, true, false));

    [Fact]
    public void Decide_CoversEveryCombinationOfInputs()
    {
        // Guards the table above: all 16 combinations must yield a defined action without throwing.
        for (var i = 0; i < 16; i++)
            Assert.True(Enum.IsDefined(SelfShowPolicy.Decide((i & 1) != 0, (i & 2) != 0, (i & 4) != 0, (i & 8) != 0)));
    }
}
