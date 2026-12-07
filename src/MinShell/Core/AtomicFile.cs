using System.IO;
using System.Text;

namespace MinShell.Core;

public static class AtomicFile
{
    /// <summary>
    /// Writes via a temp file in the same folder and renames over the target, so a crash or a concurrent reader
    /// (the config file watcher) never sees a half-written file.
    /// </summary>
    public static void WriteAllText(string path, string contents)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(tmp, contents, new UTF8Encoding(false));
            // File.Move(overwrite) fails with access denied while a reader still has the target open (even with
            // FileShare.Delete); ReplaceFile tolerates such readers.
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }
        catch
        {
            try { File.Delete(tmp); } catch { /* best effort */ }
            throw;
        }
    }
}
