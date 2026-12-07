using Microsoft.Extensions.Logging;
using ShellLog = MinShell.Core.Log;
using ShellLogLevel = MinShell.Core.LogLevel;

namespace Dashboard.App.Services;

/// <summary>
/// Sends Microsoft.Extensions.Logging output to the shell's log file, so the whole app writes one log
/// (%LOCALAPPDATA%\MinShell\logs). The area tag is the last segment of the category ("Dashboard.Core.Services.GitHubService" -> "GitHubService").
/// </summary>
public sealed class ShellLogProvider : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName)
        => new ShellLogger(categoryName[(categoryName.LastIndexOf('.') + 1)..]);

    public void Dispose() { }

    private sealed class ShellLogger(string area) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None && Map(logLevel) >= ShellLog.MinLevel;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var message = formatter(state, exception);
            switch (Map(logLevel))
            {
                case ShellLogLevel.Debug: ShellLog.Debug(area, message); break;
                case ShellLogLevel.Info: ShellLog.Info(area, message); break;
                case ShellLogLevel.Warn: ShellLog.Warn(area, message, exception); break;
                default: ShellLog.Error(area, message, exception); break;
            }
        }

        private static ShellLogLevel Map(LogLevel level) => level switch
        {
            LogLevel.Trace or LogLevel.Debug => ShellLogLevel.Debug,
            LogLevel.Information => ShellLogLevel.Info,
            LogLevel.Warning => ShellLogLevel.Warn,
            _ => ShellLogLevel.Error,
        };
    }
}
