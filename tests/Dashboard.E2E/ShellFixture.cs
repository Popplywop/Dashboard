using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using MinShell.Core;

namespace Dashboard.E2E;

/// <summary>
/// One Dashboard.App instance with an isolated config folder for the whole "Shell" collection.
/// xUnit builds collection fixtures even when every test is skipped, so nothing at all happens unless
/// <see cref="E2E.Enabled"/>: a plain <c>dotnet test</c> must never start the app.
/// </summary>
public sealed class ShellFixture : IDisposable
{
    private readonly List<TestWindow> _windows = [];
    private CdpPage? _barPage;
    private bool _started;

    public string ConfigDir { get; private set; } = "";
    public string ConfigPath => Path.Combine(ConfigDir, "config.json");
    public string RulesPath => Path.Combine(ConfigDir, "rules.json");
    public int DevToolsPort { get; private set; }
    public Process AppProcess { get; private set; } = null!;
    public string AppExe { get; private set; } = "";

    public ShellFixture()
    {
        if (!E2E.Enabled) return;
        try { Start(); }
        catch
        {
            // xUnit does not call Dispose when the constructor throws; clean up what this fixture started.
            try { Shutdown(throwOnProblems: false); } catch { /* best effort */ }
            throw;
        }
    }

    private void Start()
    {
        // Refuse before creating or starting anything: the pipe, mutex and recovery files are global, and the
        // cleanup below must never touch the user's own instance.
        var running = Process.GetProcessesByName("Dashboard.App").Concat(Process.GetProcessesByName("MinShell")).ToList();
        if (running.Count > 0)
            throw new InvalidOperationException(
                "Dashboard.App or MinShell is already running (pid " + string.Join(", ", running.Select(p => p.Id)) +
                "). E2E tests need the single-instance slot; quit it first.");

        AppExe = FindAppExe();
        ConfigDir = Path.Combine(Path.GetTempPath(), "dashboard-e2e-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(ConfigDir);
        // "keybinds" is omitted on purpose: a missing list means the default Win-key binds.
        File.WriteAllText(ConfigPath, """
            {
              "general": { "hideWindowsTaskbar": false },
              "launcher": { "indexUserFiles": false },
              "github": { "useFakeData": true },
              "bar": { "enabled": true }
            }
            """);
        File.WriteAllText(RulesPath, """{ "rules": [] }""");
        DevToolsPort = FreePort();

        var psi = new ProcessStartInfo(AppExe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(AppExe)! };
        psi.ArgumentList.Add("--Shell:ConfigDir=" + ConfigDir);
        psi.ArgumentList.Add("--Shell:DevToolsPort=" + DevToolsPort);
        AppProcess = Process.Start(psi) ?? throw new InvalidOperationException("could not start " + AppExe);
        _started = true;

        Wait.Until(() =>
        {
            if (AppProcess.HasExited) throw new InvalidOperationException($"{AppExe} exited early with code {AppProcess.ExitCode}");
            return IpcServer.Send("list-commands", 500) is not null;
        }, TimeSpan.FromSeconds(30), "IPC answers list-commands");
        _barPage = CdpPage.ConnectAsync(DevToolsPort, "/views/bar/", TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
    }

    private static string FindAppExe()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Dashboard.sln"))) dir = dir.Parent;
        if (dir is null) throw new InvalidOperationException("Dashboard.sln not found above " + AppContext.BaseDirectory);
#if DEBUG
        const string cfg = "Debug";
#else
        const string cfg = "Release";
#endif
        var exe = Path.Combine(dir.FullName, "src", "Dashboard.App", "bin", cfg, "net11.0-windows", "Dashboard.App.exe");
        if (!File.Exists(exe))
            throw new FileNotFoundException($"{exe} is missing; build the solution in {cfg} first (dotnet build -c {cfg}).", exe);
        return exe;
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        try { return ((IPEndPoint)l.LocalEndpoint).Port; }
        finally { l.Stop(); }
    }

    /// <summary>Sends a command over the real pipe; throws if no instance answers.</summary>
    public string Ipc(string command) => IpcServer.Send(command) ?? throw new InvalidOperationException($"no IPC answer for '{command}'");

    public LogTail NewLogTail() => new();

    /// <summary>Starts DashboardTestWindow.exe and waits for its top-level window (by pid and title).</summary>
    public TestWindow StartTestWindow(string title, int x, int y, int w = 500, int h = 350, bool waitVisible = true, bool waitManaged = true)
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "DashboardTestWindow.exe");
        if (!File.Exists(exe)) throw new FileNotFoundException("test window helper missing from the test output", exe);
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var a in new[] { "--title", title, "--x", x.ToString(), "--y", y.ToString(), "--w", w.ToString(), "--h", h.ToString() })
            psi.ArgumentList.Add(a);
        var process = Process.Start(psi) ?? throw new InvalidOperationException("could not start " + exe);

        // Register before any wait so a timeout below cannot leak the process (see the catch).
        var window = new TestWindow(process, IntPtr.Zero, title);
        _windows.Add(window);
        try
        {
            IntPtr hwnd = IntPtr.Zero;
            // A rule can hide the window the instant it appears, so callers testing that pass waitVisible: false.
            Wait.Until(() =>
            {
                hwnd = Win32.TopLevelWindows().FirstOrDefault(
                    hw => Win32.ProcessId(hw) == process.Id && Win32.Title(hw) == title && (!waitVisible || Win32.IsVisible(hw)));
                return hwnd != IntPtr.Zero;
            }, TimeSpan.FromSeconds(15), $"test window '{title}' appears");
            window.Hwnd = hwnd;
            if (waitVisible)
            {
                if (waitManaged)
                    Wait.Until(() => ManagedWindow(window) is not null, TimeSpan.FromSeconds(10), $"shell manages test window '{title}'");
                // Do not rely on the window activating itself (foreground rules differ for processes started by the
                // test host); focusing it explicitly also means its own late self-activation can only target itself.
                window.Focus();
            }
            return window;
        }
        catch
        {
            Close(window);
            throw;
        }
    }

    /// <summary>GET /api/&lt;path&gt; as the bar page would do it (the fake same-origin server only answers pages).</summary>
    public async Task<JsonElement> ShellApiAsync(string path)
        => await BarPage.EvaluateAsync($"fetch('/api/{path.TrimStart('/')}').then(r => r.json())");

    /// <summary>Closes the window (WM_CLOSE, kill as fallback) and forgets it.</summary>
    public void Close(TestWindow window)
    {
        _windows.Remove(window);
        try
        {
            if (window.Process.HasExited) return;
            if (window.Hwnd != IntPtr.Zero) Win32.PostClose(window.Hwnd);
            if (!window.Process.WaitForExit(3000)) { window.Process.Kill(true); window.Process.WaitForExit(3000); }
        }
        catch { /* already gone */ }
    }

    public async Task<int> ActiveWorkspaceAsync()
    {
        var state = await ShellApiAsync("bar/state");
        foreach (var w in Json.Prop(state, "workspaces").EnumerateArray())
            if (Json.Prop(w, "active").GetBoolean()) return Json.Prop(w, "number").GetInt32();
        return -1;
    }

    /// <summary>The 1-based active workspace according to the bar state.</summary>
    public int ActiveWorkspace() => ActiveWorkspaceAsync().GetAwaiter().GetResult();

    public void WaitForWorkspace(int workspace)
        => Wait.Until(() => ActiveWorkspace() == workspace, TimeSpan.FromSeconds(5), $"workspace {workspace} becomes active");

    /// <summary>Switches to a workspace no user window is on and back to the original on dispose.</summary>
    public IDisposable UseScratchWorkspace(int workspace = 8)
    {
        var original = ActiveWorkspace();
        Ipc($"workspace {workspace}");
        WaitForWorkspace(workspace);
        return new ScratchWorkspace(this, original);
    }

    private sealed class ScratchWorkspace(ShellFixture shell, int original) : IDisposable
    {
        public void Dispose()
        {
            if (original <= 0) return;
            shell.Ipc($"workspace {original}");
            shell.WaitForWorkspace(original);
        }
    }

    /// <summary>The /api/windows entry of a test window, or null while the shell does not manage it.</summary>
    public JsonElement? ManagedWindow(TestWindow window)
    {
        var all = ShellApiAsync("windows").GetAwaiter().GetResult();
        var hwnd = $"0x{window.Hwnd.ToInt64():X}";
        foreach (var w in all.EnumerateArray())
            if (string.Equals(Json.Prop(w, "hwnd").GetString(), hwnd, StringComparison.OrdinalIgnoreCase)) return w;
        return null;
    }

    public int? WorkspaceOf(TestWindow window)
        => ManagedWindow(window) is { } w && Json.Prop(w, "workspace").ValueKind == JsonValueKind.Number ? Json.Prop(w, "workspace").GetInt32() : null;

    public bool IsSticky(TestWindow window) => ManagedWindow(window) is { } w && Json.Prop(w, "sticky").GetBoolean();

    /// <summary>
    /// Writes rules.json and waits until the app logged loading that many rules, so the next window sees them.
    /// </summary>
    public void SetRules(string json, int expectedCount)
    {
        var tail = NewLogTail();
        File.WriteAllText(RulesPath, json);
        tail.WaitFor(new Regex($@"\[INF\] \[Rules\].*Loaded {expectedCount} rule\(s\) from " + Regex.Escape(RulesPath)), TimeSpan.FromSeconds(5));
    }

    public void ResetRules() => SetRules("""{ "rules": [] }""", 0);

    public CdpPage BarPage => _barPage ?? throw new InvalidOperationException("the bar page is not connected");

    public void Dispose()
    {
        if (!E2E.Enabled) return;
        Shutdown(throwOnProblems: true);
    }

    private void Shutdown(bool throwOnProblems)
    {
        var problems = new List<string>();
        if (_barPage is not null)
        {
            try { _barPage.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { }
            _barPage = null;
        }

        var needRestore = false;
        if (_started)
        {
            // The app may already have quit (the quit test does it itself); then there is nothing to ask or kill.
            if (!AppProcess.HasExited)
                try { IpcServer.Send("quit"); } catch { }
            if (!AppProcess.WaitForExit(15000))
            {
                problems.Add("Dashboard.App did not exit within 15 s after quit; killed it");
                try { AppProcess.Kill(true); AppProcess.WaitForExit(5000); } catch { }
                needRestore = true;
            }
        }

        // Quit must have shown every window again; check before --restore could paper over a failure.
        if (!needRestore)
            foreach (var w in _windows)
                if (!w.Process.HasExited && !w.IsVisible)
                    problems.Add($"test window {w} is still hidden after the app quit");

        if (_started)
            RunRestore(); // always safe, and the backstop for a killed or crashed app

        foreach (var w in _windows)
        {
            try
            {
                if (w.Process.HasExited) continue;
                w.Process.CloseMainWindow();
                if (!w.Process.WaitForExit(3000)) { w.Process.Kill(true); w.Process.WaitForExit(3000); }
            }
            catch { }
        }

        if (ConfigDir.Length > 0)
        {
            // WebView2 helper processes can hold files in the profile for a few seconds after the app exits.
            var gone = false;
            for (var i = 0; i < 100 && !gone; i++)
            {
                try { Directory.Delete(ConfigDir, true); gone = true; }
                catch (DirectoryNotFoundException) { gone = true; }
                catch { Thread.Sleep(100); }
            }
            if (!gone) problems.Add($"could not delete {ConfigDir}");
        }

        if (throwOnProblems && problems.Count > 0)
            throw new AggregateException("E2E fixture cleanup found problems", problems.Select(p => new InvalidOperationException(p)));
    }

    private void RunRestore()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(AppExe, "--restore") { UseShellExecute = false, CreateNoWindow = true });
            p?.WaitForExit(15000);
        }
        catch { /* nothing more to do */ }
    }
}
