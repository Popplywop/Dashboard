using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using MinShell.Core;
using MinShell.Interop;

namespace MinShell.Bar.Data;

// ---------------------------------------------------------------------------
// Everything the bar page shows, as plain data. The page renders it; this file
// only samples the system. Snapshots are immutable records so the host can
// serialize them and skip pushes when nothing changed.
// ---------------------------------------------------------------------------

public sealed record BarStats(
    string Clock,
    string Date,
    string DateLong,
    int? Cpu,
    MemoryStat? Memory,
    BatteryStat? Battery,
    NetworkStat Network,
    VolumeStat? Volume);

public sealed record MemoryStat(int Percent, double UsedGb, double TotalGb);
public sealed record BatteryStat(int Percent, bool Charging, bool PluggedIn);
public sealed record NetworkStat(bool Connected, bool Wireless, string Name, string Ip);
public sealed record VolumeStat(int Percent, bool Muted);

public sealed record WorkspaceStat(int Number, string Name, bool Active, int Windows, bool Attention);

public sealed record TrayIconStat(string Key, string Tooltip, string Process, int Revision);

/// <summary>Current window title (empty when the focused window is not a managed window on the active workspace).</summary>
public sealed record TitleStat(string Title, string Process);

/// <summary>
/// Samples clock, CPU, memory, battery, network and volume once a second (UI thread) and listens to workspace, focus,
/// title and tray events. Raises one event per kind of data; the host pushes them to the bar pages.
/// Registers the "volume" command (up / down / mute / set N).
/// </summary>
public sealed class BarDataService : IDisposable
{
    private const string Area = "BarData";

    private readonly ConfigService _config;
    private readonly IWindowTracker _tracker;
    private readonly IWorkspaceManager _workspaces;
    private readonly ITrayHost _tray;
    private readonly CpuSampler _cpu = new();
    private readonly VolumeControl _volume = new();
    private System.Windows.Forms.Timer? _timer;
    private long _tick;
    private int _networkBusy;
    private NetworkStat _network = new(false, false, "", "");
    private MemoryStat? _memory;
    private BatteryStat? _battery;
    private int? _cpuPct;
    private bool _warnedClockFormat, _warnedDateFormat, _disposed;
    private DateTime _lastErrorLog = DateTime.MinValue;

    public BarStats Stats { get; private set; }
    public IReadOnlyList<WorkspaceStat> Workspaces { get; private set; } = [];
    public TitleStat Title { get; private set; } = new("", "");
    public IReadOnlyList<TrayIconStat> Tray { get; private set; } = [];

    /// <summary>All raised on the UI thread.</summary>
    public event Action<BarStats>? StatsChanged;
    public event Action<IReadOnlyList<WorkspaceStat>>? WorkspacesChanged;
    public event Action<TitleStat>? TitleChanged;
    public event Action<IReadOnlyList<TrayIconStat>>? TrayChanged;

    public BarDataService(ConfigService config, IWindowTracker tracker, IWorkspaceManager workspaces, ITrayHost tray, CommandRegistry commands)
    {
        _config = config; _tracker = tracker; _workspaces = workspaces; _tray = tray;
        Stats = Sample();
        commands.Register("volume", "volume up|down|mute|set <0-100> — master volume of the default device", Volume);
    }

    public void Start()
    {
        _workspaces.Changed += OnWorkspacesChanged;
        _tracker.FocusChanged += OnFocusChanged;
        _tracker.TitleChanged += OnTitleChanged;
        _tray.IconsChanged += OnTrayChanged;
        NetworkChange.NetworkAddressChanged += OnNetworkEvent;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkEvent;

        _cpu.Sample(out _); // prime the delta baseline
        RefreshMemory();
        RefreshBattery();
        RefreshNetwork();
        RefreshWorkspaces();
        RefreshTitle();
        RefreshTray();
        Stats = Sample();

        _timer = UiThread.CreateTimer(1000, OnTick, Area, "tick");
        _timer.Start();
        Log.Info(Area, "Bar data service started");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer?.Dispose();
        _workspaces.Changed -= OnWorkspacesChanged;
        _tracker.FocusChanged -= OnFocusChanged;
        _tracker.TitleChanged -= OnTitleChanged;
        _tray.IconsChanged -= OnTrayChanged;
        NetworkChange.NetworkAddressChanged -= OnNetworkEvent;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkEvent;
        _volume.Dispose();
    }

    // ---------------------------------------------------------------- periodic stats

    private void OnTick()
    {
        _tick++;
        if (_tick % 2 == 0)
        {
            if (_cpu.Sample(out var pct)) _cpuPct = (int)Math.Round(pct);
            RefreshMemory();
        }
        if (_tick % 5 == 0) RefreshBattery();
        if (_tick % 10 == 0) RefreshNetwork();
        if (_tick % 5 == 0 && _tray.IsActive != Tray.Count > 0) RefreshTray(); // host may start after the bar

        var next = Sample();
        if (next == Stats) return;
        Stats = next;
        StatsChanged?.Invoke(next);
    }

    private BarStats Sample()
    {
        var bar = _config.Current.Bar;
        var now = DateTime.Now;
        return new BarStats(
            Format(now, bar.ClockFormat, "HH:mm", ref _warnedClockFormat),
            Format(now, bar.DateFormat, "ddd d MMM", ref _warnedDateFormat),
            now.ToString("dddd, d MMMM yyyy"),
            _cpuPct, _memory, _battery, _network, _volume.Read());
    }

    private static string Format(DateTime now, string format, string fallback, ref bool warned)
    {
        try { return now.ToString(string.IsNullOrEmpty(format) ? fallback : format); }
        catch (FormatException ex)
        {
            if (!warned) { warned = true; Log.Warn(Area, $"Invalid date/time format '{format}', using '{fallback}'", ex); }
            return now.ToString(fallback);
        }
    }

    private void RefreshMemory()
    {
        var ms = new BarMemoryStatusEx { dwLength = (uint)Marshal.SizeOf<BarMemoryStatusEx>() };
        if (!Native.BarApi.GlobalMemoryStatusEx(ref ms))
        {
            LogUpdateError("GlobalMemoryStatusEx", new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
            return;
        }
        const double gb = 1024.0 * 1024 * 1024;
        var total = ms.ullTotalPhys / gb;
        _memory = new MemoryStat((int)ms.dwMemoryLoad, Math.Round(total - ms.ullAvailPhys / gb, 1), Math.Round(total, 1));
    }

    private void RefreshBattery()
    {
        if (!Native.BarApi.GetSystemPowerStatus(out var ps))
        {
            LogUpdateError("GetSystemPowerStatus", new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
            return;
        }
        // BatteryFlag 128 = no system battery; 255 = unknown. Percent 255 = unknown.
        if ((ps.BatteryFlag & 128) != 0 || ps.BatteryFlag == 255 || ps.BatteryLifePercent > 100)
        {
            if (_battery != null) Log.Info(Area, "Battery: no battery present");
            _battery = null;
            return;
        }
        var next = new BatteryStat(ps.BatteryLifePercent, (ps.BatteryFlag & 8) != 0, ps.ACLineStatus == 1);
        if (_battery == null || _battery.Percent / 10 != next.Percent / 10 || _battery.Charging != next.Charging || _battery.PluggedIn != next.PluggedIn)
            Log.Debug(Area, $"Battery {next.Percent}% charging={next.Charging} ac={next.PluggedIn}");
        _battery = next;
    }

    // ---------------------------------------------------------------- network

    private void OnNetworkEvent(object? sender, EventArgs e)
    {
        Log.Debug(Area, "Network change event");
        RefreshNetwork();
    }

    /// <summary>Probes adapters on a worker thread (can block briefly), applies the result on the UI thread.</summary>
    private void RefreshNetwork()
    {
        if (_disposed || Interlocked.Exchange(ref _networkBusy, 1) == 1) return;
        Task.Run(() =>
        {
            NetworkStat stat;
            try { stat = ProbeNetwork(); }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref _networkBusy, 0);
                LogUpdateError("network probe", ex);
                return;
            }
            UiThread.Post(() =>
            {
                Interlocked.Exchange(ref _networkBusy, 0);
                if (_disposed || stat == _network) return;
                Log.Info(Area, stat.Connected ? $"Network: {(stat.Wireless ? "wifi" : "wired")} '{stat.Name}'" : "Network: disconnected");
                _network = stat;
            });
        });
    }

    /// <summary>Picks the best Up adapter: one with a default gateway wins over one without.</summary>
    private static NetworkStat ProbeNetwork()
    {
        NetworkInterface? best = null;
        var bestHasGateway = false;
        var bestIp = "";
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var props = ni.GetIPProperties();
            var ip = props.UnicastAddresses
                .Select(u => u.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.ToString().StartsWith("169.254"));
            if (ip == null) continue;
            var hasGw = props.GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any) && !g.Address.Equals(IPAddress.IPv6Any));
            if (best == null || (hasGw && !bestHasGateway))
            {
                best = ni; bestHasGateway = hasGw; bestIp = ip.ToString();
            }
        }
        if (best == null) return new NetworkStat(false, false, "", "");
        return new NetworkStat(true, best.NetworkInterfaceType == NetworkInterfaceType.Wireless80211, best.Name, bestIp);
    }

    // ---------------------------------------------------------------- event-driven data

    private void OnWorkspacesChanged() => UiThread.Run(() => Log.Guard(Area, "workspaces changed", () =>
    {
        RefreshWorkspaces();
        RefreshTitle(); // focus may be gone (empty workspace) without a FocusChanged event
    }));

    private void OnFocusChanged(IntPtr _) => UiThread.Run(() => Log.Guard(Area, "focus changed", RefreshTitle));

    private void OnTitleChanged(IntPtr hwnd)
    {
        if (hwnd == _tracker.FocusedWindow) UiThread.Run(() => Log.Guard(Area, "title changed", RefreshTitle));
    }

    private void OnTrayChanged() => UiThread.Run(() => Log.Guard(Area, "tray changed", RefreshTray));

    private void RefreshWorkspaces()
    {
        var list = _workspaces.GetWorkspaces()
            .Select(w => new WorkspaceStat(w.Index + 1, w.Name, w.IsActive, w.WindowCount, w.Attention))
            .ToList();
        if (list.SequenceEqual(Workspaces)) return; // Changed fires on every window move between workspaces
        Workspaces = list;
        WorkspacesChanged?.Invoke(list);
    }

    private void RefreshTitle()
    {
        var h = _tracker.FocusedWindow;
        var onActive = h != IntPtr.Zero && _workspaces.WorkspaceOf(h) is int ws && ws == _workspaces.ActiveIndex;
        var next = onActive && _tracker.IsManageable(h)
            ? new TitleStat(_tracker.GetTitle(h), _tracker.GetProcessName(h))
            : new TitleStat("", "");
        if (next == Title) return;
        Title = next;
        TitleChanged?.Invoke(next);
    }

    private void RefreshTray()
    {
        var list = _tray.IsActive
            ? _tray.Icons.Where(i => !i.Hidden && i.IconPng != null)
                .Select(i => new TrayIconStat(i.Key, i.Tooltip, i.ProcessName, i.IconRevision)).ToList()
            : [];
        if (list.SequenceEqual(Tray)) return;
        if (list.Count != Tray.Count) Log.Info(Area, $"Tray: {list.Count} icon(s)");
        Tray = list;
        TrayChanged?.Invoke(list);
    }

    /// <summary>PNG of a tray icon by key, or null.</summary>
    public byte[]? GetTrayIcon(string key) => _tray.Icons.FirstOrDefault(i => i.Key == key)?.IconPng;

    // ---------------------------------------------------------------- volume command

    private void Volume(string[] args)
    {
        var verb = args.Length > 0 ? args[0].ToLowerInvariant() : "mute";
        var changed = verb switch
        {
            "up" => _volume.Step(+0.02f),
            "down" => _volume.Step(-0.02f),
            "mute" => _volume.ToggleMute(),
            "set" when args.Length > 1 && int.TryParse(args[1], out var pct) => _volume.Set(Math.Clamp(pct, 0, 100) / 100f),
            _ => throw new ArgumentException("usage: volume up|down|mute|set <0-100>"),
        };
        if (!changed) return;
        var next = Sample();
        if (next == Stats) return;
        Stats = next;
        StatsChanged?.Invoke(next);
    }

    private void LogUpdateError(string what, Exception ex)
    {
        var now = DateTime.UtcNow;
        if (now - _lastErrorLog > TimeSpan.FromMinutes(1))
        {
            _lastErrorLog = now;
            Log.Warn(Area, $"{what} failed (further errors suppressed for 60 s)", ex);
        }
        else Log.Debug(Area, $"{what} failed again: {ex.Message}");
    }
}

/// <summary>CPU usage from GetSystemTimes deltas (kernel time includes idle).</summary>
internal sealed class CpuSampler
{
    private ulong _prevIdle, _prevTotal;
    private bool _havePrev;

    public bool Sample(out double pct)
    {
        pct = 0;
        if (!Native.BarApi.GetSystemTimes(out var idle, out var kernel, out var user)) return false;
        var total = kernel.Value + user.Value;
        var ok = false;
        if (_havePrev && total > _prevTotal)
        {
            var dTotal = total - _prevTotal;
            var dIdle = idle.Value - _prevIdle;
            pct = Math.Clamp((dTotal - dIdle) * 100.0 / dTotal, 0, 100);
            ok = true;
        }
        _prevIdle = idle.Value; _prevTotal = total; _havePrev = true;
        return ok;
    }
}

/// <summary>Master volume of the default render device via Core Audio. UI (STA) thread only.</summary>
internal sealed class VolumeControl : IDisposable
{
    private static readonly Guid IidEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    private const int ERender = 0, EMultimedia = 1, ClsctxAll = 23;

    private IBarAudioEndpointVolume? _vol;
    private Guid _ctx = Guid.Empty;
    private bool _loggedUnavailable;
    private long _nextAcquireTick;

    /// <summary>Null when no audio device is usable (retried every 10 s).</summary>
    public VolumeStat? Read()
    {
        if (_vol == null && !TryAcquire()) return null;
        var v = _vol!;
        if (v.GetMasterVolumeLevelScalar(out var level) != 0 || v.GetMute(out var muted) != 0)
        {
            // Default device probably changed or went away: re-acquire next time.
            Log.Debug("BarData", "Volume query failed, re-acquiring endpoint");
            Release();
            _nextAcquireTick = 0;
            return null;
        }
        return new VolumeStat((int)Math.Round(level * 100), muted);
    }

    public bool Step(float delta)
    {
        if (_vol == null && !TryAcquire()) return false;
        if (_vol!.GetMasterVolumeLevelScalar(out var level) != 0) return false;
        return Set(Math.Clamp(level + delta, 0f, 1f));
    }

    public bool Set(float level)
    {
        if (_vol == null && !TryAcquire()) return false;
        var hr = _vol!.SetMasterVolumeLevelScalar(level, ref _ctx);
        Log.Debug("BarData", $"Volume -> {level:P0} (hr=0x{hr:X8})");
        return hr == 0;
    }

    public bool ToggleMute()
    {
        if (_vol == null && !TryAcquire()) return false;
        if (_vol!.GetMute(out var m) != 0) return false;
        var hr = _vol.SetMute(!m, ref _ctx);
        Log.Info("BarData", $"Volume mute -> {!m} (hr=0x{hr:X8})");
        return hr == 0;
    }

    private bool TryAcquire()
    {
        var now = Environment.TickCount64;
        if (now < _nextAcquireTick) return false;
        _nextAcquireTick = now + 10_000;
        IBarMMDeviceEnumerator? enumerator = null;
        IBarMMDevice? device = null;
        try
        {
            enumerator = (IBarMMDeviceEnumerator)new BarMMDeviceEnumeratorCom();
            var hr = enumerator.GetDefaultAudioEndpoint(ERender, EMultimedia, out device);
            if (hr != 0) throw new COMException("GetDefaultAudioEndpoint", hr);
            var iid = IidEndpointVolume;
            hr = device.Activate(ref iid, ClsctxAll, IntPtr.Zero, out var obj);
            if (hr != 0) throw new COMException("Activate(IAudioEndpointVolume)", hr);
            _vol = (IBarAudioEndpointVolume)obj;
            if (_loggedUnavailable) Log.Info("BarData", "Volume: audio device now available");
            _loggedUnavailable = false;
            return true;
        }
        catch (Exception ex)
        {
            if (!_loggedUnavailable)
            {
                _loggedUnavailable = true;
                Log.Warn("BarData", "Volume: no usable audio device (will retry every 10 s)", ex);
            }
            return false;
        }
        finally
        {
            if (device != null) Marshal.ReleaseComObject(device);
            if (enumerator != null) Marshal.ReleaseComObject(enumerator);
        }
    }

    private void Release()
    {
        var v = _vol;
        _vol = null;
        if (v != null)
        {
            try { Marshal.ReleaseComObject(v); } catch { /* already released */ }
        }
    }

    public void Dispose() => Release();
}
