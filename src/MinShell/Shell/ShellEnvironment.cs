using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using MinShell.Core;
using MinShell.Interop;

namespace MinShell.Shell;

/// <summary>
/// Detects whether explorer.exe is the running shell and, if it is not, sets up the pieces a shell
/// must provide (desktop window, startup apps). Never calls SetShellWindow or anything that could
/// disturb another shell.
/// </summary>
public static class ShellEnvironment
{
    private const string WinlogonKey = @"Software\Microsoft\Windows NT\CurrentVersion\Winlogon";

    private static DesktopWindow? _desktop;
    private static CommandRegistry? _commands;

    /// <summary>True if a Shell_TrayWnd owned by explorer.exe exists (our own TrayHost window does not count).</summary>
    public static bool IsExplorerShellRunning()
    {
        try
        {
            foreach (var h in Native.ShFindTopLevelByClass("Shell_TrayWnd"))
            {
                var pid = Native.ShGetWindowPid(h);
                if (pid == 0 || pid == Environment.ProcessId) continue;
                try
                {
                    using var p = Process.GetProcessById((int)pid);
                    if (p.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch (ArgumentException) { /* process exited between enumeration and lookup */ }
            }
            return false;
        }
        catch (Exception ex)
        {
            Log.Warn("Shell", "IsExplorerShellRunning failed; assuming explorer is running (safe default)", ex);
            return true;
        }
    }

    /// <summary>Winlogon "Shell": per-user (HKCU) override first, else machine-wide (HKLM). Read-only. Empty if unset.</summary>
    public static string GetRegisteredShell()
    {
        try
        {
            foreach (var (name, hive) in new[] { ("HKCU", Registry.CurrentUser), ("HKLM", Registry.LocalMachine) })
            {
                using var key = hive.OpenSubKey(WinlogonKey);
                if (key?.GetValue("Shell") is string s && !string.IsNullOrWhiteSpace(s))
                {
                    Log.Debug("Shell", $"Registered shell from {name}: '{s}'");
                    return s;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Shell", "Reading Winlogon Shell failed", ex);
        }
        return "";
    }

    /// <summary>
    /// Provide the desktop window so that menu commands can run. Call once the CommandRegistry exists
    /// (App only passes ConfigService to <see cref="InitializeAsShell"/>). Safe to call before or after.
    /// </summary>
    public static void AttachCommands(CommandRegistry commands)
    {
        _commands = commands;
        _desktop?.SetCommands(commands);
        Log.Debug("Shell", "Command registry attached to ShellEnvironment");
    }

    /// <summary>
    /// Where focus goes when the active workspace has no window to take it: our own desktop window in shell mode,
    /// otherwise explorer's desktop (the shell window). Zero when there is neither.
    /// </summary>
    public static IntPtr DesktopFocusTarget()
        => _desktop is { IsHandleCreated: true, IsDisposed: false } d ? d.Handle : Native.GetShellWindow();

    /// <summary>Called only when explorer is not the running shell.</summary>
    public static void InitializeAsShell(ConfigService config)
    {
        Log.Info("Shell", $"Initializing as shell (explorer not running). Registered shell: '{GetRegisteredShell()}', " +
                          $"config {config.ConfigPath}");

        Log.Guard("Shell", "show desktop window", () =>
        {
            _desktop = new DesktopWindow();
            if (_commands != null) _desktop.SetCommands(_commands);
            _desktop.Show();
            Log.Info("Shell", "Desktop window shown");
        });

        Log.Guard("Shell", "startup apps", StartupApps.RunOnce);
        Log.Info("Shell", "Shell initialization complete");
    }

    // ------------------------------------------------------------------ crash handling

    private sealed class CrashCount { public List<DateTime> Crashes { get; set; } = new(); }

    private static string CrashFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MinShell", "crash-count.json");

    /// <summary>
    /// Fatal-crash policy. Shell mode: relaunch MinShell at most 3 times per 5 minutes, then fall back to
    /// Task Manager + explorer.exe so the user is never stranded. Explorer mode: log only. Never throws.
    /// </summary>
    public static void HandleFatalCrash()
    {
        try
        {
            if (IsExplorerShellRunning())
            {
                Log.Warn("Shell", "Fatal crash while explorer is the shell: not relaunching (taskbar already restored)");
                Log.Flush();
                return;
            }

            var now = DateTime.UtcNow;
            var data = new CrashCount();
            try
            {
                if (File.Exists(CrashFile))
                    data = JsonSerializer.Deserialize<CrashCount>(File.ReadAllText(CrashFile)) ?? new CrashCount();
            }
            catch (Exception ex) { Log.Warn("Shell", "Could not read crash counter; starting fresh", ex); }

            data.Crashes = data.Crashes.Where(t => now - t < TimeSpan.FromMinutes(5)).ToList();
            var recent = data.Crashes.Count;
            data.Crashes.Add(now);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CrashFile)!);
                File.WriteAllText(CrashFile, JsonSerializer.Serialize(data));
            }
            catch (Exception ex) { Log.Warn("Shell", "Could not write crash counter", ex); }

            if (recent < 3)
            {
                var exe = Environment.ProcessPath;
                Log.Error("Shell", $"Fatal crash as shell ({recent + 1}/3 in 5 min): relaunching '{exe}'");
                if (!string.IsNullOrEmpty(exe))
                {
                    // Short delay so this (dying) process releases the single-instance mutex first.
                    Process.Start(new ProcessStartInfo("cmd.exe",
                        $"/d /c \"ping -n 3 127.0.0.1 >nul & start \"\" \"{exe}\"\"")
                    { UseShellExecute = false, CreateNoWindow = true });
                }
            }
            else
            {
                Log.Error("Shell", "Crash loop (3 crashes in 5 min): NOT relaunching; starting Task Manager and explorer.exe as a safety net");
                TryStart("taskmgr.exe");
                TryStart("explorer.exe");
            }
            Log.Flush();
        }
        catch (Exception ex)
        {
            try { Log.Error("Shell", "HandleFatalCrash itself failed", ex); Log.Flush(); } catch { /* nothing left to do */ }
        }
    }

    private static void TryStart(string file)
    {
        try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true }); Log.Info("Shell", $"Started {file}"); }
        catch (Exception ex) { Log.Error("Shell", $"Could not start {file}", ex); }
    }
}
