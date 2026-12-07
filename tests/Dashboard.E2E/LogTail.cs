using System.Text;
using System.Text.RegularExpressions;

namespace Dashboard.E2E;

/// <summary>Reads only the log lines written after it was created (the log is shared by every run of the day).</summary>
public sealed class LogTail
{
    private readonly string _path = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MinShell", "logs",
        $"minshell-{DateTime.Now:yyyyMMdd}.log");
    private readonly long _start;

    public LogTail() => _start = File.Exists(_path) ? new FileInfo(_path).Length : 0;

    public string FilePath => _path;

    public IReadOnlyList<string> NewLines()
    {
        if (!File.Exists(_path)) return [];
        // The app keeps the file open for writing; share everything so reading never blocks it.
        using var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (fs.Length <= _start) return [];
        fs.Seek(_start, SeekOrigin.Begin);
        using var reader = new StreamReader(fs, Encoding.UTF8);
        var lines = new List<string>();
        while (reader.ReadLine() is { } line) lines.Add(line);
        return lines;
    }

    public string WaitFor(Regex pattern, TimeSpan timeout)
    {
        string? found = null;
        Wait.Until(() => (found = NewLines().FirstOrDefault(l => pattern.IsMatch(l))) is not null, timeout,
            $"log line matching /{pattern}/");
        return found!;
    }
}
