namespace MinShell.Core;

/// <summary>
/// Every action in MinShell is a text command ("workspace 3", "snap left", "exec notepad").
/// Keybinds, bar clicks, the launcher and the IPC client (MinShell.exe --cmd "...") all go through here.
/// Handlers always run on the UI (dispatcher) thread.
/// </summary>
public sealed class CommandRegistry
{
    private readonly Dictionary<string, (Action<string[]> Handler, string Help)> _commands =
        new(StringComparer.OrdinalIgnoreCase);

    public void Register(string name, string help, Action<string[]> handler)
    {
        _commands[name] = (handler, help);
        Log.Debug("Commands", $"Registered '{name}'");
    }

    public IEnumerable<(string Name, string Help)> List() =>
        _commands.OrderBy(k => k.Key).Select(k => (k.Key, k.Value.Help));

    /// <summary>Executes a command line. Safe to call from any thread. Returns a status string.</summary>
    public string Execute(string commandLine, string source = "?")
    {
        var line = commandLine.Trim();
        if (line.Length == 0) return "error: empty command";
        var (name, args) = Split(line);
        if (!_commands.TryGetValue(name, out var cmd))
        {
            Log.Warn("Commands", $"[{source}] unknown command '{line}'");
            return $"error: unknown command '{name}'";
        }

        string result = "ok";
        void Run()
        {
            Log.Info("Commands", $"[{source}] {line}");
            try { cmd.Handler(args); }
            catch (Exception ex)
            {
                Log.Error("Commands", $"[{source}] '{line}' threw", ex);
                result = "error: " + ex.Message;
            }
        }
        UiThread.Invoke(Run);
        return result;
    }

    /// <summary>Splits on whitespace, honouring double quotes.</summary>
    public static (string Name, string[] Args) Split(string line)
    {
        var parts = new List<string>();
        var sb = new System.Text.StringBuilder();
        var inQuotes = false;
        foreach (var c in line)
        {
            if (c == '"') { inQuotes = !inQuotes; continue; }
            if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (sb.Length > 0) { parts.Add(sb.ToString()); sb.Clear(); }
                continue;
            }
            sb.Append(c);
        }
        if (sb.Length > 0) parts.Add(sb.ToString());
        return (parts[0], parts.Skip(1).ToArray());
    }
}
