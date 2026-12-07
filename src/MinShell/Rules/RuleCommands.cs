using MinShell.Core;
using MinShell.Interop;
using MinShell.WindowManagement;
using MinShell.Workspaces;

namespace MinShell.Rules;

public static class RuleCommands
{
    private const string Area = "Rules";

    public static void Register(CommandRegistry commands, IWindowTracker tracker, WorkspaceManager workspaces, RulesStore? rules)
    {
        commands.Register("sticky-toggle", "toggle the focused window between one workspace and every workspace (until restart)", _ =>
        {
            var w = WindowCommands.Target(tracker, "sticky-toggle");
            if (w == IntPtr.Zero) return;
            workspaces.SetSticky(w, !workspaces.IsSticky(w), "sticky-toggle");
        });

        commands.Register("remember-window", "remember-window [0xHWND] — write a rule for the focused (or given managed) window: process + class, workspace, monitor, sticky", args =>
        {
            if (rules == null) { Log.Warn(Area, "remember-window: rules are not available"); return; }
            var w = IntPtr.Zero;
            if (args.Length > 0)
            {
                var text = args[0].StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? args[0][2..] : args[0];
                var ok = long.TryParse(text, System.Globalization.NumberStyles.HexNumber, null, out var h);
                w = ok ? new IntPtr(h) : IntPtr.Zero;
                if (!tracker.ManagedWindows.Contains(w)) { Log.Warn(Area, $"remember-window: {args[0]} is not a managed window"); return; }
            }
            else w = WindowCommands.Target(tracker, "remember-window");
            if (w == IntPtr.Zero) return;
            var ws = workspaces.WorkspaceOf(w);
            if (ws == null) { Log.Warn(Area, "remember-window: window has no workspace"); return; }

            var monitors = WindowGeometry.GetMonitors();
            var here = WindowGeometry.MonitorOf(w);
            var bounds = monitors.Select(m => m.Bounds).ToList();
            var idx = here == null ? -1 : monitors.FindIndex(m => m.Handle == here.Handle);
            var position = MonitorOrder.PositionOf(idx, bounds) ?? 1;

            var facts = new WindowFacts(tracker.GetProcessName(w), Native.GetWindowClass(w), tracker.GetTitle(w));
            var rule = RuleEdits.FromWindow(facts, ws.Value + 1, position, workspaces.IsSticky(w));
            try
            {
                rules.Save(new RulesDocument { Rules = RuleEdits.Remember(rules.Document.Rules, rule) });
                Log.Info(Area, $"Remembered {facts.Process} [{facts.Class}]: workspace {rule.Workspace}, monitor {position}, sticky {rule.Sticky}");
            }
            catch (RulesValidationException ex) { Log.Warn(Area, $"remember-window: rule rejected: {string.Join("; ", ex.Errors)}"); }
        });

        commands.Register("forget-window", "remove the rules that match exactly the focused window's process + class", _ =>
        {
            if (rules == null) { Log.Warn(Area, "forget-window: rules are not available"); return; }
            var w = WindowCommands.Target(tracker, "forget-window");
            if (w == IntPtr.Zero) return;
            var process = tracker.GetProcessName(w);
            var cls = Native.GetWindowClass(w);
            var kept = RuleEdits.Forget(rules.Document.Rules, process, cls, out var removed);
            if (removed == 0) { Log.Info(Area, $"forget-window: no rule for {process} [{cls}]"); return; }
            try
            {
                rules.Save(new RulesDocument { Rules = kept });
                Log.Info(Area, $"Forgot {removed} rule(s) for {process} [{cls}]");
            }
            catch (RulesValidationException ex) { Log.Warn(Area, $"forget-window: {string.Join("; ", ex.Errors)}"); }
        });

        commands.Register("apply-rules", "apply rules.json (and assignRules) to every current window", _ => workspaces.ApplyRules());
    }
}
