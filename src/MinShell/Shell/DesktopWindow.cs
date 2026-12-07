using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using MinShell.Core;
using MinShell.Interop;

namespace MinShell.Shell;

/// <summary>
/// Shell mode only: a borderless window spanning the virtual screen that sits permanently at the
/// bottom of the z-order and paints the user's wallpaper (or a solid colour). Right click opens a
/// small context menu that runs MinShell commands. Coordinates are physical pixels (PerMonitorV2).
/// </summary>
public sealed class DesktopWindow : Form
{
    private readonly ContextMenuStrip _menu = new() { Renderer = new DarkMenuRenderer() };
    private readonly List<ToolStripMenuItem> _items = new();
    private CommandRegistry? _commands;
    private RECT _virtualScreen;
    private Bitmap? _image;
    private int _style = 10;
    private bool _tile;

    public DesktopWindow()
    {
        Text = "MinShell Desktop";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(0x1A, 0x1B, 0x26);
        DoubleBuffered = true;
        ContextMenuStrip = _menu;

        AddMenuItem("Terminal", "terminal");
        AddMenuItem("File manager", "explorer");
        AddMenuItem("Launcher", "launcher");
        _menu.Items.Add(new ToolStripSeparator());
        AddMenuItem("Open config", "open-config");
        UpdateMenuEnabled();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= (int)Native.WS_EX_TOOLWINDOW; // keep out of alt-tab / taskbar-like lists
            return cp;
        }
    }

    /// <summary>Called by ShellEnvironment.AttachCommands; menu items stay disabled until then.</summary>
    public void SetCommands(CommandRegistry commands)
    {
        _commands = commands;
        UpdateMenuEnabled();
        Log.Info("Desktop", "Command registry attached; context menu enabled");
    }

    private void AddMenuItem(string header, string command)
    {
        var item = new ToolStripMenuItem(header);
        item.Click += (_, _) => Log.Guard("Desktop", $"menu '{command}'", () =>
        {
            if (_commands == null) { Log.Warn("Desktop", $"Menu '{command}' clicked but no command registry attached"); return; }
            var result = _commands.Execute(command, "desktop-menu");
            if (result != "ok") Log.Warn("Desktop", $"Menu command '{command}' -> {result}");
        });
        _items.Add(item);
        _menu.Items.Add(item);
    }

    private void UpdateMenuEnabled()
    {
        foreach (var i in _items) i.Enabled = _commands != null;
    }

    // ------------------------------------------------------------------ native window setup

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Log.Guard("Desktop", "handle created", () =>
        {
            FitToVirtualScreen();
            LoadWallpaper();
            Log.Info("Desktop", $"Desktop window created 0x{Handle.ToInt64():X}, covering {_virtualScreen}");
        });
    }

    private void FitToVirtualScreen()
    {
        _virtualScreen = new RECT(
            Native.ShGetSystemMetrics(Native.Sh.SM_XVIRTUALSCREEN),
            Native.ShGetSystemMetrics(Native.Sh.SM_YVIRTUALSCREEN),
            Native.ShGetSystemMetrics(Native.Sh.SM_XVIRTUALSCREEN) + Native.ShGetSystemMetrics(Native.Sh.SM_CXVIRTUALSCREEN),
            Native.ShGetSystemMetrics(Native.Sh.SM_YVIRTUALSCREEN) + Native.ShGetSystemMetrics(Native.Sh.SM_CYVIRTUALSCREEN));
        if (!Native.SetWindowPos(Handle, Native.HWND_BOTTOM, _virtualScreen.Left, _virtualScreen.Top,
                _virtualScreen.Width, _virtualScreen.Height, Native.SWP_NOACTIVATE))
            Log.Warn("Desktop", $"SetWindowPos failed, Win32 error {Marshal.GetLastWin32Error()}");
    }

    protected override void WndProc(ref Message m)
    {
        try
        {
            switch ((uint)m.Msg)
            {
                case Native.Sh.WM_WINDOWPOSCHANGING:
                    // Whatever tries to raise us (activation by click, ShowWindow, ...): force bottom.
                    var pos = Marshal.PtrToStructure<Native.ShWindowPos>(m.LParam);
                    if (pos.hwndInsertAfter != Native.HWND_BOTTOM || (pos.flags & Native.SWP_NOZORDER) != 0)
                    {
                        pos.hwndInsertAfter = Native.HWND_BOTTOM;
                        pos.flags &= ~Native.SWP_NOZORDER;
                        Marshal.StructureToPtr(pos, m.LParam, false);
                    }
                    break;

                case Native.Sh.WM_DISPLAYCHANGE:
                    Log.Info("Desktop", "Display configuration changed; refitting and repainting wallpaper");
                    UiThread.Post(() => Log.Guard("Desktop", "refit after display change", () =>
                    {
                        FitToVirtualScreen();
                        LoadWallpaper();
                    }));
                    break;

                case Native.Sh.WM_SETTINGCHANGE when m.WParam.ToInt64() == Native.Sh.SPI_SETDESKWALLPAPER:
                    Log.Info("Desktop", "Wallpaper setting changed; reloading");
                    UiThread.Post(() => Log.Guard("Desktop", "reload wallpaper", LoadWallpaper));
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Desktop", $"WndProc 0x{m.Msg:X} threw", ex);
        }
        base.WndProc(ref m);
    }

    // ------------------------------------------------------------------ wallpaper

    private void LoadWallpaper()
    {
        string path, styleStr, tileStr;
        using (var desktop = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop"))
        {
            path = desktop?.GetValue("WallPaper") as string ?? "";
            styleStr = desktop?.GetValue("WallpaperStyle") as string ?? "10";
            tileStr = desktop?.GetValue("TileWallpaper") as string ?? "0";
        }

        // Empty path happens with slideshows / some themes: Windows keeps the current image here.
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(Environment.ExpandEnvironmentVariables(path)))
        {
            var transcoded = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Windows\Themes\TranscodedWallpaper");
            Log.Debug("Desktop", $"Registry wallpaper '{path}' unusable; trying {transcoded}");
            path = File.Exists(transcoded) ? transcoded : "";
        }
        else path = Environment.ExpandEnvironmentVariables(path);

        BackColor = ReadBackgroundColor();
        _image?.Dispose();
        _image = null;
        if (path.Length > 0)
        {
            try
            {
                // Copy into memory so the file is not kept locked.
                using var stream = new MemoryStream(File.ReadAllBytes(path));
                using var loaded = Image.FromStream(stream);
                _image = new Bitmap(loaded);
            }
            catch (Exception ex)
            {
                Log.Warn("Desktop", $"Could not load wallpaper '{path}'", ex);
            }
        }

        _style = int.TryParse(styleStr, out var s) ? s : 10;
        _tile = tileStr == "1";
        if (_image == null) Log.Info("Desktop", $"No wallpaper image; solid colour {BackColor}");
        else Log.Info("Desktop", $"Wallpaper '{path}' ({_image.Width}x{_image.Height}), style {_style}, tile {_tile}, bg {BackColor}");
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_image == null) return;
        var g = e.Graphics;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        if (_style == 22 && !_tile)
        {
            // Span: one image across the whole virtual screen.
            DrawImage(g, new Rectangle(0, 0, _virtualScreen.Width, _virtualScreen.Height), 10);
            return;
        }
        // Otherwise each monitor shows the image per the style, like Windows does for non-span modes.
        foreach (var m in GetMonitorRects())
            DrawImage(g, new Rectangle(m.Left - _virtualScreen.Left, m.Top - _virtualScreen.Top, m.Width, m.Height), _style);
    }

    private void DrawImage(Graphics g, Rectangle area, int style)
    {
        var img = _image!;
        var state = g.Save();
        g.SetClip(area);
        if (_tile)
        {
            using var brush = new TextureBrush(img, WrapMode.Tile);
            brush.TranslateTransform(area.Left, area.Top);
            g.FillRectangle(brush, area);
        }
        else
        {
            Rectangle dest;
            switch (style)
            {
                case 2: // stretch
                    dest = area;
                    break;
                case 6: // fit
                case 10: // fill (crop)
                    var sx = (double)area.Width / img.Width;
                    var sy = (double)area.Height / img.Height;
                    var scale = style == 6 ? Math.Min(sx, sy) : Math.Max(sx, sy);
                    int w = (int)Math.Round(img.Width * scale), h = (int)Math.Round(img.Height * scale);
                    dest = new Rectangle(area.Left + (area.Width - w) / 2, area.Top + (area.Height - h) / 2, w, h);
                    break;
                default: // 0 = center at 1:1 pixels
                    dest = new Rectangle(area.Left + (area.Width - img.Width) / 2, area.Top + (area.Height - img.Height) / 2, img.Width, img.Height);
                    break;
            }
            g.DrawImage(img, dest);
        }
        g.Restore(state);
    }

    private static Color ReadBackgroundColor()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Colors");
            if (k?.GetValue("Background") is string s)
            {
                var p = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (p.Length == 3 && byte.TryParse(p[0], out var r) && byte.TryParse(p[1], out var g) && byte.TryParse(p[2], out var b))
                    return Color.FromArgb(r, g, b);
            }
        }
        catch (Exception ex) { Log.Debug("Desktop", $"Reading background colour failed: {ex.Message}"); }
        return Color.FromArgb(0x1A, 0x1B, 0x26);
    }

    private static List<RECT> GetMonitorRects()
    {
        var list = new List<RECT>();
        Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr dc, ref RECT r, IntPtr d) =>
        {
            list.Add(r);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _image?.Dispose();
            _menu.Dispose();
        }
        base.Dispose(disposing);
    }
}
