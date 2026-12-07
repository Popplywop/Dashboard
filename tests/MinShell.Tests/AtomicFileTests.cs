using System.Text;
using MinShell.Core;

namespace MinShell.Tests;

public sealed class AtomicFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dashboard-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    [Fact]
    public void WriteAllText_CreatesParentFolderAndFile()
    {
        var path = Path.Combine(_dir, "a", "b", "rules.json");

        AtomicFile.WriteAllText(path, "{}");

        Assert.Equal("{}", File.ReadAllText(path));
    }

    [Fact]
    public void WriteAllText_OverwritesExistingFile()
    {
        var path = Path.Combine(_dir, "rules.json");
        AtomicFile.WriteAllText(path, "old content that is longer");

        AtomicFile.WriteAllText(path, "new");

        Assert.Equal("new", File.ReadAllText(path));
    }

    [Fact]
    public void WriteAllText_LeavesOnlyTheTarget_NoTempFiles()
    {
        var path = Path.Combine(_dir, "rules.json");

        AtomicFile.WriteAllText(path, "one");
        AtomicFile.WriteAllText(path, "two");

        Assert.Equal([path], Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public void WriteAllText_IsUtf8WithoutBom()
    {
        var path = Path.Combine(_dir, "rules.json");

        AtomicFile.WriteAllText(path, "ä€");

        Assert.Equal(new UTF8Encoding(false).GetBytes("ä€"), File.ReadAllBytes(path));
    }

    [Fact]
    public void WriteAllText_WhileAnotherHandleReadsShared_StillReplaces()
    {
        var path = Path.Combine(_dir, "rules.json");
        AtomicFile.WriteAllText(path, "old");
        using var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        AtomicFile.WriteAllText(path, "new");

        Assert.Equal("new", File.ReadAllText(path));
    }
}
