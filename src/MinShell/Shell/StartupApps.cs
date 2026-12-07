using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using MinShell.Core;
using MinShell.Interop;

namespace MinShell.Shell;

/// <summary>
/// Runs the classic "startup apps" (Run keys + Startup folders) once per logon session, which
/// explorer.exe normally does. Honours the Task Manager / Settings enable-disable state stored in
/// Explorer\StartupApproved. "Once per session" is tracked by a marker file keyed to the logon
/// session LUID + boot time, so a relaunch of MinShell after a crash does not start everything again.
/// </summary>
public static class StartupApps
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunKey32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";

    public sealed record Entry(string Source, string Name, string CommandLine, bool Disabled);

    private sealed class Marker { public string Session { get; set; } = ""; public long BootUtcTicks { get; set; } }

    private static string MarkerPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MinShell", "startup-session.json");

    /// <summary>Runs startup apps if not yet done for this logon session. Returns immediately; launches happen in the background.</summary>
    public static void RunOnce()
    {
        try
        {
            if (!ClaimSession()) return;
            var entries = Enumerate();
            Log.Info("Startup", $"{entries.Count} startup entries found ({entries.Count(e => e.Disabled)} disabled)");
            Task.Run(() => LaunchAll(entries));
        }
        catch (Exception ex)
        {
            Log.Error("Startup", "RunOnce failed", ex);
        }
    }

    // ------------------------------------------------------------------ session marker

    private static long GetLogonSessionLuid()
    {
        IntPtr token = IntPtr.Zero, buf = IntPtr.Zero;
        try
        {
            if (!Native.ShOpenProcessToken(Native.ShGetCurrentProcess(), Native.Sh.TOKEN_QUERY, out token))
            {
                Log.Warn("Startup", $"OpenProcessToken failed, Win32 error {Marshal.GetLastWin32Error()}");
                return 0;
            }
            const int size = 256;
            buf = Marshal.AllocHGlobal(size);
            if (!Native.ShGetTokenInformation(token, Native.Sh.TokenStatistics, buf, size, out _))
            {
                Log.Warn("Startup", $"GetTokenInformation failed, Win32 error {Marshal.GetLastWin32Error()}");
                return 0;
            }
            // TOKEN_STATISTICS: TokenId LUID (8 bytes) then AuthenticationId LUID (8 bytes)
            return Marshal.ReadInt64(buf, 8);
        }
        finally
        {
            if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
            if (token != IntPtr.Zero) Native.ShCloseHandle(token);
        }
    }

    /// <summary>Returns true (and records the session) if startup apps have not run in this logon session yet.</summary>
    private static bool ClaimSession()
    {
        var luid = GetLogonSessionLuid();
        var session = $"{Environment.UserName}|{Process.GetCurrentProcess().SessionId}|{luid:X}";
        var boot = DateTime.UtcNow.AddMilliseconds(-Environment.TickCount64);

        try
        {
            if (File.Exists(MarkerPath))
            {
                var m = JsonSerializer.Deserialize<Marker>(File.ReadAllText(MarkerPath));
                if (m != null && m.Session == session &&
                    Math.Abs((new DateTime(m.BootUtcTicks, DateTimeKind.Utc) - boot).TotalMinutes) < 2)
                {
                    Log.Info("Startup", $"Startup apps already ran in this logon session ({session}); skipping");
                    return false;
                }
            }
            Directory.CreateDirectory(Path.GetDirectoryName(MarkerPath)!);
            // Written BEFORE launching: a crash mid-startup must not re-run everything in a loop.
            File.WriteAllText(MarkerPath, JsonSerializer.Serialize(new Marker { Session = session, BootUtcTicks = boot.Ticks }));
            Log.Info("Startup", $"New logon session ({session}); running startup apps");
        }
        catch (Exception ex)
        {
            Log.Warn("Startup", "Session marker unavailable; running startup apps anyway", ex);
        }
        return true;
    }

    // ------------------------------------------------------------------ enumeration

    public static List<Entry> Enumerate()
    {
        var list = new List<Entry>();
        Log.Guard("Startup", "enumerate HKCU Run", () => ReadRun(list, Registry.CurrentUser, RunKey, "HKCU Run", "Run"));
        Log.Guard("Startup", "enumerate HKLM Run", () => ReadRun(list, Registry.LocalMachine, RunKey, "HKLM Run", "Run"));
        Log.Guard("Startup", "enumerate HKLM WOW6432 Run", () => ReadRun(list, Registry.LocalMachine, RunKey32, "HKLM Run (32-bit)", "Run32"));
        Log.Guard("Startup", "enumerate user startup folder", () =>
            ReadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Startup folder (user)"));
        Log.Guard("Startup", "enumerate common startup folder", () =>
            ReadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "Startup folder (all users)"));
        return list;
    }

    private static void ReadRun(List<Entry> list, RegistryKey hive, string path, string source, string approvedSub)
    {
        using var key = hive.OpenSubKey(path);
        if (key == null) { Log.Debug("Startup", $"{source}: key not present"); return; }
        foreach (var name in key.GetValueNames())
        {
            var raw = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            if (string.IsNullOrWhiteSpace(raw)) continue;
            list.Add(new Entry(source, name, raw, IsDisabled(approvedSub, name)));
        }
    }

    private static void ReadFolder(List<Entry> list, string folder, string source)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            var fn = Path.GetFileName(file);
            if (fn.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            list.Add(new Entry(source, fn, file, IsDisabled("StartupFolder", fn)));
        }
    }

    /// <summary>StartupApproved value: first byte odd (e.g. 0x03) = disabled, even (0x02/0x06) = enabled. Per-user state wins.</summary>
    private static bool IsDisabled(string sub, string valueName)
    {
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = hive.OpenSubKey($@"{ApprovedKey}\{sub}");
                if (key?.GetValue(valueName) is byte[] { Length: > 0 } data)
                    return (data[0] & 1) == 1;
            }
            catch (Exception ex) { Log.Debug("Startup", $"StartupApproved read failed for {sub}\\{valueName}: {ex.Message}"); }
        }
        return false;
    }

    // ------------------------------------------------------------------ launching

    private static void LaunchAll(List<Entry> entries)
    {
        try
        {
            Thread.Sleep(1000); // let the bar / desktop come up first
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var self = Environment.ProcessPath ?? "";
            int launched = 0, skipped = 0, failed = 0;

            foreach (var e in entries)
            {
                if (e.Disabled) { Log.Info("Startup", $"Skipped (disabled in StartupApproved): [{e.Source}] {e.Name}"); skipped++; continue; }

                var (exe, args) = ParseCommandLine(e.CommandLine);
                if (string.IsNullOrWhiteSpace(exe)) { Log.Warn("Startup", $"Skipped (unparseable command): [{e.Source}] {e.Name} = '{e.CommandLine}'"); skipped++; continue; }
                if (self.Length > 0 && string.Equals(Path.GetFullPath(SafePath(exe)), self, StringComparison.OrdinalIgnoreCase))
                { Log.Info("Startup", $"Skipped (is MinShell itself): [{e.Source}] {e.Name}"); skipped++; continue; }
                if (!seen.Add(exe + "|" + args)) { Log.Info("Startup", $"Skipped (duplicate): [{e.Source}] {e.Name}"); skipped++; continue; }

                try
                {
                    var psi = new ProcessStartInfo(exe) { Arguments = args, UseShellExecute = true };
                    var dir = Path.GetDirectoryName(SafePath(exe));
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) psi.WorkingDirectory = dir;
                    using var p = Process.Start(psi);
                    Log.Info("Startup", $"Launched: [{e.Source}] {e.Name} -> {exe} {args} (pid {p?.Id.ToString() ?? "n/a"})");
                    launched++;
                }
                catch (Exception ex)
                {
                    Log.Error("Startup", $"Failed to launch [{e.Source}] {e.Name} -> {exe} {args}", ex);
                    failed++;
                }
                Thread.Sleep(300); // stagger to avoid a login-time CPU/disk spike
            }
            Log.Info("Startup", $"Startup apps done: {launched} launched, {skipped} skipped, {failed} failed");
        }
        catch (Exception ex)
        {
            Log.Error("Startup", "LaunchAll failed", ex);
        }
    }

    private static string SafePath(string p)
    {
        try { return Path.GetFullPath(p); } catch { return p; }
    }

    /// <summary>
    /// Splits a Run-key command line into executable and arguments. Handles quoted paths,
    /// environment variables, and unquoted paths containing spaces (longest existing prefix wins).
    /// </summary>
    public static (string Exe, string Args) ParseCommandLine(string commandLine)
    {
        var s = Environment.ExpandEnvironmentVariables(commandLine.Trim());
        if (s.Length == 0) return ("", "");

        if (s[0] == '"')
        {
            var end = s.IndexOf('"', 1);
            if (end < 0) return (s[1..], "");
            return (s[1..end], s[(end + 1)..].Trim());
        }

        // A bare path to an existing file (startup folder entries, paths with spaces and no args).
        if (File.Exists(s)) return (s, "");

        // Try progressively longer prefixes ending at a space: "C:\Program Files\X\x.exe /silent"
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] != ' ') continue;
            var prefix = s[..i];
            if (File.Exists(prefix) || File.Exists(prefix + ".exe"))
                return (prefix, s[(i + 1)..].Trim());
        }

        var sp = s.IndexOf(' ');
        return sp < 0 ? (s, "") : (s[..sp], s[(sp + 1)..].Trim());
    }
}
