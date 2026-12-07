using System.Text.Json;

namespace Dashboard.E2E;

[Trait("Category", "E2E")]
[Collection("Shell")]
public sealed class AttentionTests(ShellFixture shell)
{
    private static readonly TimeSpan T = TimeSpan.FromSeconds(5);

    private async Task<bool> StateAttentionAsync(int workspace)
    {
        var state = await shell.ShellApiAsync("bar/state");
        foreach (var w in Json.Prop(state, "workspaces").EnumerateArray())
            if (Json.Prop(w, "number").GetInt32() == workspace) return Json.Prop(w, "attention").GetBoolean();
        throw new InvalidOperationException($"workspace {workspace} not in bar state");
    }

    /// <summary>Whether the bar's pill for the workspace carries the attention class (pills are titled "Workspace N (...").</summary>
    private async Task<bool> BarPillAttentionAsync(int workspace)
        => (await shell.BarPage.EvaluateAsync(
            $"[...document.querySelectorAll('.workspace')].some(p => p.title.startsWith('Workspace {workspace} ') && p.classList.contains('workspace--attention'))"))
            .ValueKind == JsonValueKind.True;

    private async Task WaitAttentionAsync(int workspace, bool expected)
    {
        await Wait.UntilAsync(async () => await StateAttentionAsync(workspace) == expected, T, $"bar state attention on workspace {workspace} is {expected}");
        await Wait.UntilAsync(async () => await BarPillAttentionAsync(workspace) == expected, T, $"bar pill attention on workspace {workspace} is {expected}");
    }

    private sealed record Setup(TestWindow Window, TestWindow Anchor, System.Diagnostics.Stopwatch SinceMove);

    /// <summary>
    /// A test window moved to the hidden workspace 9, plus an "anchor" window that keeps the foreground on workspace 8.
    /// The anchor matters: FlashWindowEx with FLASHW_TIMERNOFG does nothing for the foreground window, and with no other
    /// window on 8 the hidden window would stay the foreground one. A real user always has something focused.
    /// </summary>
    private Setup HiddenOnNine(string title)
    {
        var anchor = shell.StartTestWindow(title + "-anchor", 650, 100);
        var w = shell.StartTestWindow(title, 100, 100);
        try
        {
            w.Focus();
            shell.Ipc("move-to-workspace 9");
            var moved = System.Diagnostics.Stopwatch.StartNew();
            Wait.Until(() => !w.IsVisible && shell.WorkspaceOf(w) == 9, T, "window hidden on workspace 9");
            anchor.Focus();
            return new Setup(w, anchor, moved);
        }
        catch { shell.Close(w); shell.Close(anchor); throw; }
    }

    /// <summary>Close the windows, then visit workspace 9 so no attention flag outlives the test.</summary>
    private void Cleanup(Setup s)
    {
        shell.Close(s.Window);
        shell.Close(s.Anchor);
        shell.Ipc("workspace 9");
        shell.WaitForWorkspace(9);
    }

    [E2EFact]
    public async Task FlashOnHiddenWorkspace_DoesNotSwitch_AndMarksTheWorkspaceInTheBar()
    {
        using var _ = shell.UseScratchWorkspace(8);
        var setup = HiddenOnNine("E2E-attn-flash");
        var w = setup.Window;
        try
        {
            w.Flash();

            await WaitAttentionAsync(9, true);
            Wait.Stays(() => !w.IsVisible && shell.ActiveWorkspace() == 8 && setup.Anchor.IsForeground, TimeSpan.FromSeconds(1),
                "flashing window stays hidden, workspace stays 8, the anchor keeps the foreground");
        }
        finally { Cleanup(setup); }
    }

    [E2EFact]
    public async Task Attention_SurvivesTitleChangesOfTheFlashingWindow()
    {
        using var _ = shell.UseScratchWorkspace(8);
        var setup = HiddenOnNine("E2E-attn-title");
        var w = setup.Window;
        try
        {
            w.Flash();
            await WaitAttentionAsync(9, true);

            w.SetTitle("E2E-attn-title (3)");
            w.SetTitle("E2E-attn-title (4)");

            await Wait.StaysAsync(async () => await StateAttentionAsync(9) && await BarPillAttentionAsync(9), TimeSpan.FromSeconds(1.5),
                "attention stays on workspace 9 after title changes");
        }
        finally { Cleanup(setup); }
    }

    [E2EFact]
    public async Task VisitingTheWorkspace_ClearsAttention()
    {
        using var _ = shell.UseScratchWorkspace(8);
        var setup = HiddenOnNine("E2E-attn-visit");
        var w = setup.Window;
        try
        {
            w.Flash();
            await WaitAttentionAsync(9, true);

            Win32.Combo("win+9");
            shell.WaitForWorkspace(9);
            await WaitAttentionAsync(9, false);

            Win32.Combo("win+8");
            shell.WaitForWorkspace(8);
        }
        finally { Cleanup(setup); }
    }

    [E2EFact]
    public async Task SelfShowOnHiddenWorkspace_IsHiddenAgain_WithoutSwitching_AndMarksTheWorkspace()
    {
        using var _ = shell.UseScratchWorkspace(8);
        var setup = HiddenOnNine("E2E-attn-show");
        var w = setup.Window;
        try
        {
            // WorkspaceManager.OwnActionWindowMs: the app ignores show events within 1000 ms of its own hide ("Ignoring
            // show event within 1000 ms of our own action"). Nothing observable tells us that window is over, so wait it out.
            Wait.Until(() => setup.SinceMove.ElapsedMilliseconds > 1200, TimeSpan.FromSeconds(5), "own-action window of the move has passed");
            setup.Anchor.Focus();

            w.Show(Win32.SW_SHOW);

            Wait.Until(() => !w.IsVisible, T, "self-shown window is hidden again");
            Wait.Stays(() => !w.IsVisible && shell.ActiveWorkspace() == 8, TimeSpan.FromSeconds(1), "no workspace switch, window stays hidden");
            await WaitAttentionAsync(9, true);
        }
        finally { Cleanup(setup); }
    }

    [E2EFact]
    public async Task SelfShowRightAfterBeingHidden_IsHiddenAgain_WithoutABadge()
    {
        using var _ = shell.UseScratchWorkspace(8);
        var setup = HiddenOnNine("E2E-attn-quick");
        var w = setup.Window;
        try
        {
            // No wait for the app's own-action window: a show this soon after our hide used to be ignored and left
            // the window visible on the wrong workspace. It must be hidden again, but it is no request for attention.
            w.Show(Win32.SW_SHOW);

            Wait.Until(() => !w.IsVisible, T, "self-shown window is hidden again");
            await Wait.StaysAsync(async () => !w.IsVisible && shell.ActiveWorkspace() == 8 && setup.Anchor.IsForeground && !await StateAttentionAsync(9),
                TimeSpan.FromSeconds(1), "window stays hidden, workspace stays 8, anchor keeps the foreground, no attention on workspace 9");
        }
        finally { Cleanup(setup); }
    }
}
