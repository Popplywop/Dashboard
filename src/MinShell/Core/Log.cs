using System.Diagnostics;
using System.IO;
using System.Text;

namespace MinShell.Core;

public enum LogLevel { Debug = 0, Info = 1, Warn = 2, Error = 3 }

/// <summary>
/// Thread-safe file logger. Logging is a first-class concern in MinShell:
/// every subsystem logs what it does under an "area" tag so the log file alone
/// is enough to reconstruct what happened (and what went wrong).
///
/// File: %LOCALAPPDATA%\MinShell\logs\minshell-yyyyMMdd.log (AutoFlush, last 7 kept).
/// Line format: 2026-11-15 12:00:00.123 [INF] [Area] (T12) message
/// </summary>
public static class Log
{
    private static readonly object Sync = new();
    private static StreamWriter? _writer;

    public static LogLevel MinLevel { get; set; } = LogLevel.Debug;
    public static string LogDirectory { get; private set; } = "";
    public static string LogFilePath { get; private set; } = "";

    public static void Init(string? directory = null)
    {
        lock (Sync)
        {
            LogDirectory = directory ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MinShell", "logs");
            Directory.CreateDirectory(LogDirectory);
            LogFilePath = Path.Combine(LogDirectory, $"minshell-{DateTime.Now:yyyyMMdd}.log");
            var stream = new FileStream(LogFilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
            PruneOldLogs();
        }
        Info("Log", $"==== MinShell {typeof(Log).Assembly.GetName().Version} started, pid {Environment.ProcessId}, log {LogFilePath} ====");
    }

    public static void SetLevel(string? level)
    {
        if (Enum.TryParse<LogLevel>(level, true, out var parsed)) MinLevel = parsed;
    }

    public static void Debug(string area, string message) => Write(LogLevel.Debug, area, message, null);
    public static void Info(string area, string message) => Write(LogLevel.Info, area, message, null);
    public static void Warn(string area, string message, Exception? ex = null) => Write(LogLevel.Warn, area, message, ex);
    public static void Error(string area, string message, Exception? ex = null) => Write(LogLevel.Error, area, message, ex);

    /// <summary>Runs an action, logging (not throwing) any exception. Use in event handlers and callbacks.</summary>
    public static void Guard(string area, string what, Action action)
    {
        try { action(); }
        catch (Exception ex) { Error(area, $"{what} failed", ex); }
    }

    private static void Write(LogLevel level, string area, string message, Exception? ex)
    {
        if (level < MinLevel) return;
        var tag = level switch { LogLevel.Debug => "DBG", LogLevel.Info => "INF", LogLevel.Warn => "WRN", _ => "ERR" };
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{tag}] [{area}] (T{Environment.CurrentManagedThreadId}) {message}";
        if (ex != null) line += Environment.NewLine + "    " + ex.ToString().Replace(Environment.NewLine, Environment.NewLine + "    ");
        System.Diagnostics.Debug.WriteLine(line);
        lock (Sync)
        {
            try { _writer?.WriteLine(line); } catch { /* never let logging crash the shell */ }
        }
    }

    private static void PruneOldLogs()
    {
        try
        {
            foreach (var old in new DirectoryInfo(LogDirectory).GetFiles("minshell-*.log")
                         .OrderByDescending(f => f.Name).Skip(7))
                old.Delete();
        }
        catch { /* ignore */ }
    }

    public static void Flush()
    {
        lock (Sync) { try { _writer?.Flush(); } catch { } }
    }
}

/// <summary>Logs elapsed time for a block: using (Log.Time("Bar", "build widgets")) { ... }</summary>
public readonly struct LogTimer : IDisposable
{
    private readonly string _area, _what;
    private readonly Stopwatch _sw;
    public LogTimer(string area, string what) { _area = area; _what = what; _sw = Stopwatch.StartNew(); }
    public void Dispose() => Log.Debug(_area, $"{_what} took {_sw.ElapsedMilliseconds} ms");
}
