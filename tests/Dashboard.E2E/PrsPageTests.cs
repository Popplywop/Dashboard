namespace Dashboard.E2E;

[Trait("Category", "E2E")]
[Collection("Shell")]
public sealed class PrsPageTests(ShellFixture shell) : IAsyncLifetime
{
    private static readonly TimeSpan T = TimeSpan.FromSeconds(10);
    private CdpPage? _page;
    private bool _shownByTest;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (!E2E.Enabled) return;
        if (_page is not null) await _page.DisposeAsync();
        if (_shownByTest && ViewVisible()) shell.Ipc("view prs");
    }

    private bool ViewVisible() => Win32.TopLevelWindows().Any(h =>
        Win32.ProcessId(h) == shell.AppProcess.Id && Win32.Title(h) == "Pull requests" && Win32.IsVisible(h));

    private async Task<CdpPage> OpenAsync()
    {
        if (!ViewVisible())
        {
            shell.Ipc("view prs");
            _shownByTest = true;
            Wait.Until(ViewVisible, T, "PRs view becomes visible");
        }
        _page = await CdpPage.ConnectAsync(shell.DevToolsPort, "/views/prs/", TimeSpan.FromSeconds(15));
        return _page;
    }

    [E2EFact]
    public async Task FakeData_FillsBothSections_WithRepoChecksAndReviewState()
    {
        var page = await OpenAsync();

        await page.WaitForAsync("document.querySelectorAll('#review .pr').length > 0 && document.querySelectorAll('#mine .pr').length > 0",
            T, "both sections list pull requests");
        await page.WaitForAsync("document.querySelector('#review-count').textContent === String(document.querySelectorAll('#review .pr').length)",
            T, "the review count matches its rows");

        var repos = await page.EvaluateAsync("[...document.querySelectorAll('.pr__repo')].every(e => /^[\\w.-]+\\/[\\w.-]+#\\d+$/.test(e.textContent))");
        Assert.True(repos.GetBoolean(), "every row shows owner/name#number");
        var checks = await page.EvaluateAsync("document.querySelectorAll('.pr__checks--failure').length > 0");
        Assert.True(checks.GetBoolean(), "a failing check is drawn");
        var draft = await page.EvaluateAsync("document.querySelectorAll('#mine .pr__badge--draft').length > 0");
        Assert.True(draft.GetBoolean(), "the draft badge is drawn");
    }
}
