# Captures the whole virtual screen (all monitors, physical pixels) to a PNG.
# Usage: pwsh -File tools\screenshot.ps1 -Path C:\temp\shot.png [-Region top] [-Height 120]
#   -Region top : crop to the top strip (useful for inspecting the bar)
param(
    [Parameter(Mandatory = $true)][string]$Path,
    [ValidateSet('full', 'top', 'bottom')][string]$Region = 'full',
    [int]$Height = 120
)
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type @"
using System.Runtime.InteropServices;
public static class DpiFix { [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(System.IntPtr v); }
"@
[void][DpiFix]::SetProcessDpiAwarenessContext([IntPtr]::new(-4)) # PER_MONITOR_AWARE_V2 -> physical pixels

$vs = [System.Windows.Forms.SystemInformation]::VirtualScreen
$x = $vs.X; $y = $vs.Y; $w = $vs.Width; $h = $vs.Height
if ($Region -eq 'top') { $h = [Math]::Min($Height, $h) }
if ($Region -eq 'bottom') { $y = $vs.Bottom - $Height; $h = $Height }

$bmp = New-Object System.Drawing.Bitmap $w, $h
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($x, $y, 0, 0, $bmp.Size)
$dir = Split-Path -Parent $Path
if ($dir) { New-Item -ItemType Directory -Force $dir | Out-Null }
$bmp.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()
Write-Output "Saved $Path ($w x $h at $x,$y)"
