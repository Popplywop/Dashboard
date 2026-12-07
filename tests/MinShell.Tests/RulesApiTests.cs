using MinShell.Rules;

namespace MinShell.Tests;

public sealed class RulesApiTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dashboard-tests-" + Guid.NewGuid().ToString("N"));
    private string RulesFile => Path.Combine(_dir, "rules.json");

    public RulesApiTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private const string Original = """{"rules":[{"name":"a","match":{"process":"slack"},"workspace":3},{"name":"b","match":{"process":"code"}}]}""";

    private RulesStore LoadedStore()
    {
        File.WriteAllText(RulesFile, Original);
        var store = new RulesStore(RulesFile);
        store.Load();
        return store;
    }

    [Fact]
    public void Get_ReturnsCurrentDocumentInOrder()
    {
        using var store = LoadedStore();

        var result = RulesApi.Get(store);

        Assert.Equal(200, result.Status);
        var doc = Assert.IsType<RulesDocument>(result.Body);
        Assert.Equal(["a", "b"], doc.Rules.Select(r => r.Name));
    }

    [Fact]
    public void Get_NoFile_ReturnsEmptyDocument()
    {
        using var store = new RulesStore(RulesFile);
        store.Load();

        var result = RulesApi.Get(store);

        Assert.Equal(200, result.Status);
        Assert.Empty(Assert.IsType<RulesDocument>(result.Body).Rules);
    }

    [Fact]
    public void Put_Valid_SavesAndReturnsDocument()
    {
        using var store = LoadedStore();

        var result = RulesApi.Put(store, """{"rules":[{"name":"n","match":{"process":"notepad"},"workspace":2,"monitor":"primary","sticky":true}]}""");

        Assert.Equal(200, result.Status);
        var doc = Assert.IsType<RulesDocument>(result.Body);
        Assert.Equal("n", Assert.Single(doc.Rules).Name);
        var onDisk = RulesSerializer.Parse(File.ReadAllText(RulesFile)).Document!;
        Assert.Equal("n", Assert.Single(onDisk.Rules).Name);
        Assert.Equal(MonitorSelector.Primary, onDisk.Rules[0].Monitor);
        Assert.True(onDisk.Rules[0].Sticky);
        Assert.Equal(2, store.Current.FirstMatch(new WindowFacts("notepad", "c", "t"))!.Workspace);
        Assert.Null(store.Current.FirstMatch(new WindowFacts("slack", "c", "t")));
    }

    [Fact]
    public void Put_PreservesRuleOrder()
    {
        using var store = LoadedStore();

        RulesApi.Put(store, """{"rules":[{"name":"z","match":{"process":"z"}},{"name":"y","match":{"process":"y"}},{"name":"x","match":{"process":"x"}}]}""");

        Assert.Equal(["z", "y", "x"], RulesSerializer.Parse(File.ReadAllText(RulesFile)).Document!.Rules.Select(r => r.Name));
    }

    [Fact]
    public void Put_EmptyRulesList_ClearsRules()
    {
        using var store = LoadedStore();

        var result = RulesApi.Put(store, """{"rules":[]}""");

        Assert.Equal(200, result.Status);
        Assert.Empty(RulesSerializer.Parse(File.ReadAllText(RulesFile)).Document!.Rules);
        Assert.Empty(store.Current.Rules);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Put_EmptyBody_Is400_AndDoesNotWipeRules(string body)
    {
        using var store = LoadedStore();

        var result = RulesApi.Put(store, body);

        Assert.Equal(400, result.Status);
        Assert.NotEmpty(Assert.IsAssignableFrom<IReadOnlyList<string>>(result.Body));
        Assert.Equal(Original, File.ReadAllText(RulesFile));
        Assert.Equal(2, store.Current.Rules.Count);
    }

    [Fact]
    public void Put_MalformedJson_Is400_AndLeavesEverythingUntouched()
    {
        using var store = LoadedStore();
        var before = store.Current;

        var result = RulesApi.Put(store, "{ nope");

        Assert.Equal(400, result.Status);
        Assert.NotEmpty(Assert.IsAssignableFrom<IReadOnlyList<string>>(result.Body));
        Assert.Equal(Original, File.ReadAllText(RulesFile));
        Assert.Same(before, store.Current);
    }

    [Theory]
    [InlineData("""{"rules":[{"match":{"process":"x"},"workspace":99}]}""")]
    [InlineData("""{"rules":[{"match":{}}]}""")]
    [InlineData("""{"rules":[{"match":{"title":"([bad"}}]}""")]
    [InlineData("""{"rules":[{"match":{"process":"x"},"snap":"middle"}]}""")]
    [InlineData("""{"rules":[{"match":{"process":"x"},"monitor":0}]}""")]
    public void Put_ValidationFailure_Is400_WithErrors_AndLeavesEverythingUntouched(string body)
    {
        using var store = LoadedStore();
        var before = store.Current;

        var result = RulesApi.Put(store, body);

        Assert.Equal(400, result.Status);
        var errors = Assert.IsAssignableFrom<IReadOnlyList<string>>(result.Body);
        Assert.NotEmpty(errors);
        Assert.Contains(errors, e => e.Contains("rule 1", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(Original, File.ReadAllText(RulesFile));
        Assert.Same(before, store.Current);
    }

    [Fact]
    public void Put_ErrorsNameTheOffendingRulePosition()
    {
        using var store = LoadedStore();

        var result = RulesApi.Put(store, """{"rules":[{"match":{"process":"ok"}},{"name":"bad","match":{"process":"x"},"workspace":50}]}""");

        var errors = Assert.IsAssignableFrom<IReadOnlyList<string>>(result.Body);
        Assert.Contains(errors, e => e.Contains("rule 2", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Put_NoTempFilesLeftBehind()
    {
        using var store = LoadedStore();

        RulesApi.Put(store, """{"rules":[{"match":{"process":"x"}}]}""");

        Assert.Equal([RulesFile], Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public void ManagedWindowDto_HasValueEquality()
    {
        var a = new ManagedWindowDto("0x1A2B", "slack", "Cls", "Title", 3, 2, true);
        var b = new ManagedWindowDto("0x1A2B", "slack", "Cls", "Title", 3, 2, true);

        Assert.Equal(a, b);
        Assert.Null(new ManagedWindowDto("0x1", "p", "c", "t", null, null, false).Workspace);
    }
}
