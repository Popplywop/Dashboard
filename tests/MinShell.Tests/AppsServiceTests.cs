using System.ComponentModel;
using System.Diagnostics;
using MinShell.Apps;
using MinShell.Core;
using MinShell.Launcher;

namespace MinShell.Tests;

public sealed class AppsServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dashboard-tests-" + Guid.NewGuid().ToString("N"));

    public AppsServiceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    /// <summary>Creates an empty file; the catalog only looks at names, never runs anything.</summary>
    private string Touch(params string[] parts)
    {
        var path = Path.Combine([_dir, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        return path;
    }

    private static List<AppEntry> Build(AppsConfig config, Func<string, int>? launches = null)
        => AppCatalog.Build(config, launches ?? (_ => 0));

    // ---------------------------------------------------------------- catalog

    [Fact]
    public void Build_Empty_IsEmpty()
    {
        Assert.Empty(Build(new AppsConfig()));
    }

    [Fact]
    public void Build_Item_UsesFileNameUnlessNamed()
    {
        var a = Touch("tools", "alpha.exe");
        var b = Touch("tools", "beta.exe");
        var config = new AppsConfig
        {
            Items = { new() { Path = a }, new() { Path = b, Name = " Beta tool ", Args = " --fast ", Admin = true } },
        };

        var list = Build(config);

        Assert.Collection(list,
            e => { Assert.Equal("alpha", e.Name); Assert.Null(e.Args); Assert.False(e.Admin); },
            e => { Assert.Equal("Beta tool", e.Name); Assert.Equal("--fast", e.Args); Assert.True(e.Admin); Assert.Equal(b, e.Path); });
    }

    [Fact]
    public void Build_Item_ExpandsEnvironmentVariables()
    {
        var path = Touch("env", "tool.exe");
        Environment.SetEnvironmentVariable("DASHBOARD_TEST_APPS", _dir);

        var list = Build(new AppsConfig { Items = { new() { Path = @"%DASHBOARD_TEST_APPS%\env\tool.exe" } } });

        Assert.Equal(path, Assert.Single(list).Path);
    }

    [Fact]
    public void Build_MissingItemAndFolder_AreSkipped()
    {
        var config = new AppsConfig
        {
            Items = { new() { Path = Path.Combine(_dir, "nope.exe") }, new() { Path = "  " } },
            Folders = { new() { Path = Path.Combine(_dir, "nofolder") } },
        };

        Assert.Empty(Build(config));
    }

    [Fact]
    public void Build_Folder_ListsOnlyTopLevelExes_UnlessRecursive()
    {
        Touch("bin", "one.exe");
        Touch("bin", "readme.txt");
        Touch("bin", "helper.dll");
        Touch("bin", "sub", "two.exe");

        var flat = Build(new AppsConfig { Folders = { new() { Path = Path.Combine(_dir, "bin") } } });
        var deep = Build(new AppsConfig { Folders = { new() { Path = Path.Combine(_dir, "bin"), Recursive = true } } });

        Assert.Equal(["one"], flat.Select(e => e.Name));
        Assert.Equal(["one", "two"], deep.Select(e => e.Name));
    }

    [Fact]
    public void Build_Folder_SkipsUninstallers()
    {
        Touch("game", "game.exe");
        Touch("game", "unins000.exe");

        var list = Build(new AppsConfig { Folders = { new() { Path = Path.Combine(_dir, "game") } } });

        Assert.Equal("game", Assert.Single(list).Name);
    }

    [Fact]
    public void Build_FolderExeAlreadyListedAsItem_AppearsOnce_WithItemSettings()
    {
        var exe = Touch("bin", "tool.exe");
        var config = new AppsConfig
        {
            Items = { new() { Path = exe, Name = "My tool", Args = "-x" } },
            Folders = { new() { Path = Path.Combine(_dir, "bin") } },
        };

        var entry = Assert.Single(Build(config));

        Assert.Equal("My tool", entry.Name);
        Assert.Equal("-x", entry.Args);
    }

    [Fact]
    public void Build_SameExeWithDifferentArgs_IsTwoEntries_WithDistinctIds()
    {
        var exe = Touch("tool.exe");
        var config = new AppsConfig
        {
            Items = { new() { Path = exe, Name = "a", Args = "1" }, new() { Path = exe, Name = "b", Args = "2" }, new() { Path = exe, Name = "dup", Args = "1" } },
        };

        var list = Build(config);

        Assert.Equal(["a", "b"], list.Select(e => e.Name));
        Assert.NotEqual(list[0].Id, list[1].Id);
    }

    [Fact]
    public void Build_IdIsStableAcrossBuilds_AndIgnoresPathCase()
    {
        var exe = Touch("Tool.exe");

        var first = Assert.Single(Build(new AppsConfig { Items = { new() { Path = exe } } }));
        var second = Assert.Single(Build(new AppsConfig { Items = { new() { Path = exe.ToUpperInvariant() } } }));

        Assert.Equal(first.Id, second.Id);
    }

    [Fact]
    public void Build_SortsByLaunchCount_ThenName()
    {
        Touch("bin", "charlie.exe");
        Touch("bin", "alpha.exe");
        Touch("bin", "bravo.exe");
        var config = new AppsConfig { Folders = { new() { Path = Path.Combine(_dir, "bin") } } };
        var charlie = Build(config).Single(e => e.Name == "charlie").Id;

        var list = Build(config, id => id == charlie ? 3 : 0);

        Assert.Equal(["charlie", "alpha", "bravo"], list.Select(e => e.Name));
        Assert.Equal(3, list[0].Launches);
    }

    // ---------------------------------------------------------------- service

    private (AppsService service, List<ProcessStartInfo> started) Service(AppsConfig apps, Func<ProcessStartInfo, Process?>? start = null)
    {
        var configDir = Path.Combine(_dir, "config");
        Directory.CreateDirectory(configDir);
        var config = new ConfigService(configDir);
        config.Current.Apps = apps;
        var started = new List<ProcessStartInfo>();
        var history = new LaunchHistory(Path.Combine(_dir, "history.json"));
        var service = new AppsService(config, history, start ?? (psi => { started.Add(psi); return null; }));
        return (service, started);
    }

    [Fact]
    public void Launch_StartsListedEntry_WithArgsWorkingDirAndVerb()
    {
        var exe = Touch("bin", "tool.exe");
        var (service, started) = Service(new AppsConfig { Items = { new() { Path = exe, Args = "--go", Admin = true } } });
        var id = Assert.Single(service.List()).Id;

        Assert.Equal(AppLaunchOutcome.Started, service.Launch(id));

        var psi = Assert.Single(started);
        Assert.Equal(exe, psi.FileName);
        Assert.Equal("--go", psi.Arguments);
        Assert.Equal(Path.Combine(_dir, "bin"), psi.WorkingDirectory);
        Assert.Equal("runas", psi.Verb);
        Assert.True(psi.UseShellExecute);
    }

    [Fact]
    public void Launch_CountsTowardsOrder()
    {
        Touch("bin", "alpha.exe");
        Touch("bin", "zulu.exe");
        var (service, _) = Service(new AppsConfig { Folders = { new() { Path = Path.Combine(_dir, "bin") } } });
        var zulu = service.List().Single(e => e.Name == "zulu").Id;

        service.Launch(zulu);

        Assert.Equal(["zulu", "alpha"], service.List().Select(e => e.Name));
    }

    [Fact]
    public void Launch_UnknownId_IsNotFound_AndStartsNothing()
    {
        var (service, started) = Service(new AppsConfig { Items = { new() { Path = Touch("tool.exe") } } });
        service.List();

        Assert.Equal(AppLaunchOutcome.NotFound, service.Launch("0123456789abcdef"));
        Assert.Empty(started);
    }

    [Fact]
    public void Launch_BeforeList_FindsEntry()
    {
        var exe = Touch("tool.exe");
        var (service, started) = Service(new AppsConfig { Items = { new() { Path = exe } } });

        Assert.Equal(AppLaunchOutcome.Started, service.Launch(AppCatalog.IdOf(exe, null, false)));
        Assert.Single(started);
    }

    [Fact]
    public void Launch_DeclinedUac_IsCancelled_AndNotCounted()
    {
        var (service, _) = Service(new AppsConfig { Items = { new() { Path = Touch("tool.exe"), Admin = true } } },
            _ => throw new Win32Exception(1223));
        var id = Assert.Single(service.List()).Id;

        Assert.Equal(AppLaunchOutcome.Cancelled, service.Launch(id));
        Assert.Equal(0, Assert.Single(service.List()).Launches);
    }

    [Fact]
    public void Launch_StartFailure_Throws()
    {
        var (service, _) = Service(new AppsConfig { Items = { new() { Path = Touch("tool.exe") } } },
            _ => throw new Win32Exception(2));
        var id = Assert.Single(service.List()).Id;

        Assert.Throws<Win32Exception>(() => service.Launch(id));
    }
}
