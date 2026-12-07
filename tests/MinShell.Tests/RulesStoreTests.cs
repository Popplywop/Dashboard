using MinShell.Rules;

namespace MinShell.Tests;

public sealed class RulesStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dashboard-tests-" + Guid.NewGuid().ToString("N"));
    private string Path_ => Path.Combine(_dir, "rules.json");

    public RulesStoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private const string OneRule = """{"rules":[{"name":"a","match":{"process":"slack"},"workspace":3}]}""";

    private static RulesDocument Doc(string process, int ws)
        => new() { Rules = { new WindowRule { Match = new RuleMatch { Process = process }, Workspace = ws } } };

    [Fact]
    public void Load_MissingFile_IsEmpty_ReturnsTrue_AndDoesNotCreateFile()
    {
        using var store = new RulesStore(Path_);

        Assert.True(store.Load());

        Assert.Empty(store.Current.Rules);
        Assert.Empty(store.Document.Rules);
        Assert.False(File.Exists(Path_));
    }

    [Fact]
    public void Load_ValidFile_PopulatesCurrentAndDocument()
    {
        File.WriteAllText(Path_, OneRule);
        using var store = new RulesStore(Path_);

        Assert.True(store.Load());

        Assert.Equal(3, store.Document.Rules[0].Workspace);
        Assert.Equal("a", store.Current.FirstMatch(new WindowFacts("Slack", "c", "t"))!.Name);
    }

    [Fact]
    public void Load_ParseError_KeepsPreviousRules_ReturnsFalse()
    {
        File.WriteAllText(Path_, OneRule);
        using var store = new RulesStore(Path_);
        store.Load();
        var before = store.Current;

        File.WriteAllText(Path_, "{ broken");

        Assert.False(store.Load());
        Assert.Same(before, store.Current);
        Assert.Single(store.Document.Rules);
    }

    [Fact]
    public void Load_ValidationError_KeepsPreviousRules()
    {
        File.WriteAllText(Path_, OneRule);
        using var store = new RulesStore(Path_);
        store.Load();

        File.WriteAllText(Path_, """{"rules":[{"match":{"process":"x"},"workspace":99}]}""");

        Assert.False(store.Load());
        Assert.Equal(3, store.Document.Rules[0].Workspace);
    }

    [Fact]
    public void Load_FirstLoadParseError_LeavesEmptyRules()
    {
        File.WriteAllText(Path_, "{ broken");
        using var store = new RulesStore(Path_);

        Assert.False(store.Load());
        Assert.Empty(store.Current.Rules);
    }

    [Fact]
    public void Save_WritesFile_AndUpdatesCurrentImmediately()
    {
        using var store = new RulesStore(Path_);
        store.Load();

        store.Save(Doc("slack", 4));

        Assert.True(File.Exists(Path_));
        Assert.Equal(4, store.Current.FirstMatch(new WindowFacts("slack", "c", "t"))!.Workspace);
        Assert.Equal(4, RulesSerializer.Parse(File.ReadAllText(Path_)).Document!.Rules[0].Workspace);
        Assert.Equal([Path_], Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public void Save_CreatesMissingFolder()
    {
        var nested = Path.Combine(_dir, "sub", "rules.json");
        using var store = new RulesStore(nested);

        store.Save(Doc("x", 1));

        Assert.True(File.Exists(nested));
    }

    [Fact]
    public void Save_Invalid_Throws_AndLeavesFileAndCurrentUntouched()
    {
        File.WriteAllText(Path_, OneRule);
        using var store = new RulesStore(Path_);
        store.Load();
        var before = store.Current;
        var bad = Doc("x", 99);

        var ex = Assert.Throws<RulesValidationException>(() => store.Save(bad));

        Assert.NotEmpty(ex.Errors);
        Assert.Equal(OneRule, File.ReadAllText(Path_));
        Assert.Same(before, store.Current);
    }

    [Fact]
    public async Task Watch_PicksUpFileChange_AndRaisesChanged()
    {
        using var store = new RulesStore(Path_);
        store.Load();
        var tcs = new TaskCompletionSource<RuleSet>(TaskCreationOptions.RunContinuationsAsynchronously);
        store.Changed += set => tcs.TrySetResult(set);
        store.Watch();

        File.WriteAllText(Path_, OneRule);

        var set = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(set.Rules);
        Assert.Same(set, store.Current);
    }

    [Fact]
    public async Task Watch_BrokenFile_KeepsPreviousRules_AndRaisesNothing()
    {
        File.WriteAllText(Path_, OneRule);
        using var store = new RulesStore(Path_);
        store.Load();
        var before = store.Current;
        var raised = 0;
        store.Changed += _ => Interlocked.Increment(ref raised);
        store.Watch();

        File.WriteAllText(Path_, "{ broken");
        await Task.Delay(1500); // debounce is about 300 ms; give the watcher ample time

        Assert.Equal(0, raised);
        Assert.Same(before, store.Current);
    }
}
