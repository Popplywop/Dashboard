<#
.SYNOPSIS  Installs or upgrades Dashboard for the current user (no admin rights needed).
.DESCRIPTION
  1. Checks the .NET 11 Desktop runtime and the WebView2 runtime.
  2. Publishes the app (scripts\publish.ps1, needs the .NET 11 SDK), or takes an already published folder (-SourceDir).
  3. Quits a running Dashboard, copies the files to the install folder (replacing the previous version), and starts
     it again if it was running.
  4. Creates a Start menu shortcut, and with -StartAtSignIn a shortcut in your Startup folder.
  Your settings are not in the install folder (they are in %USERPROFILE%\.dashboard) and are never touched.
  An edited appsettings.json in the install folder is kept; the shipped one is saved next to it as
  appsettings.default.json.
.EXAMPLE
  pwsh -File scripts\install.ps1 -StartAtSignIn -Start
.EXAMPLE
  pwsh -File scripts\install.ps1 -SourceDir D:\Downloads\Dashboard
#>
param(
    [string]$InstallDir,
    [string]$SourceDir,
    [switch]$StartAtSignIn,
    [switch]$NoStartMenuShortcut,
    [switch]$Start,
    # Overridable so the script tests can use temp folders instead of your real Start menu and Startup folder.
    [string]$StartupFolder = [Environment]::GetFolderPath('Startup'),
    [string]$StartMenuFolder = [Environment]::GetFolderPath('Programs')
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'lib\Install.psm1') -Force
$root = Split-Path -Parent $PSScriptRoot
if (-not $InstallDir) { $InstallDir = Get-DefaultInstallDir }
$InstallDir = [IO.Path]::GetFullPath($InstallDir)

function Fail([string]$Message, [int]$Code = 1) { Write-Host "ERROR: $Message" -ForegroundColor Red; exit $Code }

# --- 1. prerequisites
if (-not (Test-DesktopRuntime)) {
    Fail (".NET 11 Desktop Runtime not found (dotnet --list-runtimes shows no Microsoft.WindowsDesktop.App 11.x). " +
          "Install it from https://dotnet.microsoft.com/download/dotnet/11.0 and run this again.")
}
$wv2 = Get-WebView2Version
if ($wv2) { Write-Host "WebView2 runtime $wv2 found." }
else {
    Write-Host ("WARNING: WebView2 runtime not found. Keybinds and workspaces will work, but the bar, launcher and " +
                "views need it: https://developer.microsoft.com/microsoft-edge/webview2/") -ForegroundColor Yellow
}

# --- 2. source
if ($SourceDir) {
    $SourceDir = [IO.Path]::GetFullPath($SourceDir)
} else {
    & (Join-Path $PSScriptRoot 'publish.ps1')
    $SourceDir = Join-Path $root 'publish'
}
if (-not (Test-Path -LiteralPath (Join-Path $SourceDir $ExeName))) { Fail "$ExeName not found in $SourceDir" }
if ($SourceDir.TrimEnd('\') -ieq $InstallDir.TrimEnd('\')) { Fail "The source folder is the install folder: $InstallDir" }
if (-not (Test-SafeInstallDir $InstallDir)) {
    Fail ("$InstallDir exists and does not look like a Dashboard install (no $ExeName, not empty). " +
          "Nothing was changed; pick another -InstallDir.")
}

# --- 3. stop what is running (a running exe cannot be replaced)
if (Get-Process MinShell -ErrorAction SilentlyContinue) {
    Fail "The old MinShell app is running. Quit it first (they cannot run at the same time), then run this again."
}
$running = @(Get-Process Dashboard.App -ErrorAction SilentlyContinue)
$wasRunning = $running.Count -gt 0
if ($wasRunning) {
    Write-Host "Quitting the running Dashboard (windows and taskbar are restored)..."
    $path = $running[0].Path
    if ($path) { Start-Process -FilePath $path -ArgumentList '--cmd', 'quit' -WindowStyle Hidden -Wait }
    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Process Dashboard.App -ErrorAction SilentlyContinue) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 250 }
    if (Get-Process Dashboard.App -ErrorAction SilentlyContinue) {
        Fail "Dashboard did not quit within 20 s. Quit it from the bar menu and run this again."
    }
}

# --- 4. copy
$userSettings = $null
$installedSettings = Join-Path $InstallDir 'appsettings.json'
$shippedSettings = Join-Path $SourceDir 'appsettings.json'
if ((Test-Path -LiteralPath $installedSettings) -and (Test-Path -LiteralPath $shippedSettings) -and
    # Byte compare via .NET, not Get-FileHash: Windows PowerShell started from pwsh may fail to autoload that module.
    ([Convert]::ToBase64String([IO.File]::ReadAllBytes($installedSettings)) -ne
     [Convert]::ToBase64String([IO.File]::ReadAllBytes($shippedSettings)))) {
    $userSettings = Get-Content -Raw -LiteralPath $installedSettings
}

New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
# /IS /IT: copy even files robocopy thinks are unchanged (same size and time), so an upgrade always gets the new bits.
& robocopy $SourceDir $InstallDir /MIR /IS /IT /R:2 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { Fail "Copying to $InstallDir failed (robocopy exit code $LASTEXITCODE)." }
$global:LASTEXITCODE = 0

if ($null -ne $userSettings) {
    Copy-Item -LiteralPath $shippedSettings -Destination (Join-Path $InstallDir 'appsettings.default.json') -Force
    [IO.File]::WriteAllText($installedSettings, $userSettings)
    Write-Host "Kept your edited appsettings.json; the shipped one is appsettings.default.json."
}
$exe = Join-Path $InstallDir $ExeName
Write-Host "Installed to $InstallDir"

# --- 5. shortcuts
if (-not $NoStartMenuShortcut) {
    New-Shortcut -Path (Join-Path $StartMenuFolder 'Dashboard.lnk') -Target $exe
    Write-Host "Start menu shortcut: $(Join-Path $StartMenuFolder 'Dashboard.lnk')"
}
$startupLnk = Join-Path $StartupFolder 'Dashboard.lnk'
if ($StartAtSignIn) {
    New-Shortcut -Path $startupLnk -Target $exe
    Write-Host "Starts at sign-in: $startupLnk"
} elseif (Test-Path -LiteralPath $startupLnk) {
    Write-Host "Start at sign-in stays on (existing $startupLnk)."
}

# --- 6. shell mode check (read only)
$shellValue = (Get-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows NT\CurrentVersion\Winlogon' -Name Shell -ErrorAction SilentlyContinue).Shell
if ($shellValue) {
    if ($shellValue.Trim('"') -ieq $exe) {
        Write-Host "Shell mode: your sign-in shell is this install."
        if ($StartAtSignIn) { Write-Host "Note: in shell mode the Startup shortcut is not needed (a second start just exits)." }
    } elseif ($shellValue -match '(Dashboard\.App|MinShell)\.exe') {
        Write-Host "WARNING: your sign-in shell still points at $shellValue. To use this install as your shell run:" -ForegroundColor Yellow
        Write-Host "    pwsh -File scripts\install-shell.ps1 -ExePath `"$exe`""
    }
}

# --- 7. start
if ($wasRunning -or $Start) {
    Start-Process -FilePath $exe
    Write-Host "Started $exe"
}
Write-Host "Done." -ForegroundColor Green
exit 0
