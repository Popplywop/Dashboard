using System.IO;
using System.IO.Pipes;

namespace MinShell.Core;

/// <summary>
/// Named-pipe command server so the running shell can be scripted:
///   MinShell.exe --cmd "workspace 2"
///   MinShell.exe --cmd "list-commands"
/// Protocol: one UTF-8 line in, one or more lines out, then the pipe closes.
/// </summary>
public sealed class IpcServer : IDisposable
{
    public static string PipeName => $"MinShell.Cmd.{Environment.UserName}";

    private readonly CommandRegistry _commands;
    private readonly CancellationTokenSource _cts = new();

    public IpcServer(CommandRegistry commands) => _commands = commands;

    public void Start()
    {
        Task.Run(() => LoopAsync(_cts.Token));
        Log.Info("Ipc", $"Listening on pipe '{PipeName}'");
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(ct);
                using var reader = new StreamReader(server, leaveOpen: true);
                await using var writer = new StreamWriter(server, leaveOpen: true) { AutoFlush = true };
                var line = await reader.ReadLineAsync(ct) ?? "";
                Log.Debug("Ipc", $"Received '{line}'");
                string response;
                if (line.Trim().Equals("list-commands", StringComparison.OrdinalIgnoreCase))
                    response = string.Join(Environment.NewLine, _commands.List().Select(c => $"{c.Name,-22} {c.Help}"));
                else
                    response = _commands.Execute(line, "ipc");
                await writer.WriteLineAsync(response);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                Log.Warn("Ipc", "Pipe loop error", ex);
                await Task.Delay(250, CancellationToken.None);
            }
        }
    }

    /// <summary>Client side. Returns the response text, or null if no instance is running.</summary>
    public static string? Send(string commandLine, int timeoutMs = 3000)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut);
            client.Connect(timeoutMs);
            var writer = new StreamWriter(client, leaveOpen: true) { AutoFlush = true }; // not disposed: the server may already have closed the pipe, and Dispose would flush and throw
            using var reader = new StreamReader(client, leaveOpen: true);
            writer.WriteLine(commandLine);
            return reader.ReadToEnd().TrimEnd();
        }
        catch (TimeoutException) { return null; }
        catch (IOException ex) { Log.Warn("Ipc", "client pipe error", ex); return null; }
    }

    public void Dispose() => _cts.Cancel();
}
