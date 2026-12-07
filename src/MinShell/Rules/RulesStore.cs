using System.IO;
using MinShell.Core;

namespace MinShell.Rules;

public sealed class RulesValidationException : Exception
{
    public IReadOnlyList<string> Errors { get; }
    public RulesValidationException(IReadOnlyList<string> errors)
        : base("Invalid rules: " + string.Join("; ", errors)) => Errors = errors;
}

/// <summary>rules.json: loaded, hot reloaded and saved atomically. Parse errors keep the previous rules.</summary>
public sealed class RulesStore : IDisposable
{
    private const string Area = "Rules";

    private readonly string _path;
    private readonly object _lock = new();
    private FileSystemWatcher? _watcher;
    private System.Threading.Timer? _debounce;
    private string? _lastText; // content we last loaded or wrote, so our own save does not look like an external edit
    private volatile RuleSet _current = RuleSet.Empty;
    private RulesDocument _document = new();

    public RulesStore(string path) { _path = path; }

    public RuleSet Current => _current;
    public RulesDocument Document { get { lock (_lock) return _document; } }

    /// <summary>Raised on a background thread after a successful reload from disk or a Save.</summary>
    public event Action<RuleSet>? Changed;

    public bool Load()
    {
        lock (_lock)
        {
            if (!File.Exists(_path))
            {
                _document = new RulesDocument();
                _current = RuleSet.Empty;
                _lastText = null;
                Log.Info(Area, $"No rules file at {_path}; no rules");
                return true;
            }
            string text;
            try { text = File.ReadAllText(_path); }
            catch (Exception ex) { Log.Error(Area, $"Could not read {_path}; keeping previous rules", ex); return false; }

            var parsed = RulesSerializer.Parse(text);
            if (parsed.Document == null)
            {
                Log.Error(Area, $"Rules in {_path} are invalid; keeping previous rules: {string.Join("; ", parsed.Errors)}");
                return false;
            }
            _document = parsed.Document;
            _current = new RuleSet(parsed.Document.Rules);
            _lastText = text;
            Log.Info(Area, $"Loaded {_current.Rules.Count} rule(s) from {_path}");
            return true;
        }
    }

    public void Save(RulesDocument doc)
    {
        var errors = RulesSerializer.Validate(doc);
        if (errors.Count > 0) throw new RulesValidationException(errors);
        RuleSet set;
        lock (_lock)
        {
            var text = RulesSerializer.Serialize(doc);
            AtomicFile.WriteAllText(_path, text);
            _lastText = text;
            _document = doc;
            _current = set = new RuleSet(doc.Rules);
        }
        Log.Info(Area, $"Saved {set.Rules.Count} rule(s) to {_path}");
        Log.Guard(Area, "Changed handlers", () => Changed?.Invoke(set));
    }

    public void Watch()
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(_path))!;
        Directory.CreateDirectory(dir);
        _watcher = new FileSystemWatcher(dir, Path.GetFileName(_path))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
            EnableRaisingEvents = true,
        };
        _debounce = new System.Threading.Timer(_ => Reload(), null, Timeout.Infinite, Timeout.Infinite);
        FileSystemEventHandler onChange = (_, _) => _debounce.Change(300, Timeout.Infinite);
        _watcher.Changed += onChange;
        _watcher.Created += onChange;
        _watcher.Deleted += onChange;
        _watcher.Renamed += (s, e) => onChange(s, e);
        Log.Info(Area, "Watching rules for changes");
    }

    private void Reload()
    {
        string? before;
        lock (_lock) before = _lastText;
        if (!Load()) return;
        string? after;
        lock (_lock) after = _lastText;
        if (after == before) return; // our own Save, or a touch without a content change
        var set = _current;
        Log.Guard(Area, "Changed handlers", () => Changed?.Invoke(set));
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _debounce?.Dispose();
    }
}
