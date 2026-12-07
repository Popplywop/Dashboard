# Helpers shared by install.ps1, uninstall.ps1 and install-shell.ps1. Kept free of side effects where possible so
# scripts\tests\install-scripts.tests.ps1 can exercise them against temp folders.
# Works in Windows PowerShell 5.1 and PowerShell 7.

$ExeName = 'Dashboard.App.exe'
$WebView2ClientId = '{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'

function Get-DefaultInstallDir { Join-Path $env:LOCALAPPDATA 'Programs\Dashboard' }

# True when the .NET 11 Windows Desktop runtime is installed (the published app is framework-dependent).
function Test-DesktopRuntime {
    $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    if (-not $dotnet) { return $false }
    $lines = & $dotnet.Source --list-runtimes 2>$null
    return [bool]($lines | Where-Object { $_ -match '^Microsoft\.WindowsDesktop\.App 11\.' })
}

# The WebView2 runtime registers itself under EdgeUpdate (machine-wide, 32/64-bit view, or per user).
function Get-WebView2Version {
    $keys = @(
        "HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\$WebView2ClientId",
        "HKLM:\SOFTWARE\Microsoft\EdgeUpdate\Clients\$WebView2ClientId",
        "HKCU:\Software\Microsoft\EdgeUpdate\Clients\$WebView2ClientId"
    )
    foreach ($k in $keys) {
        $pv = (Get-ItemProperty -Path $k -Name pv -ErrorAction SilentlyContinue).pv
        if ($pv -and $pv -ne '0.0.0.0') { return $pv }
    }
    return $null
}

# A folder we may mirror into or delete: missing, empty, or already holding Dashboard. Anything else could be the
# user's own folder, and robocopy /MIR or Remove-Item would destroy it.
function Test-SafeInstallDir([string]$Dir) {
    if (-not (Test-Path -LiteralPath $Dir)) { return $true }
    if (-not (Test-Path -LiteralPath $Dir -PathType Container)) { return $false }
    if (Test-Path -LiteralPath (Join-Path $Dir $ExeName)) { return $true }
    return -not (Get-ChildItem -LiteralPath $Dir -Force | Select-Object -First 1)
}

function New-Shortcut([string]$Path, [string]$Target, [string]$Arguments = '', [string]$Description = 'Dashboard') {
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Path) | Out-Null
    $shell = New-Object -ComObject WScript.Shell
    $lnk = $shell.CreateShortcut($Path)
    $lnk.TargetPath = $Target
    $lnk.Arguments = $Arguments
    $lnk.WorkingDirectory = Split-Path -Parent $Target
    $lnk.Description = $Description
    $lnk.Save()
}

function Get-ShortcutTarget([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    $shell = New-Object -ComObject WScript.Shell
    return $shell.CreateShortcut($Path).TargetPath
}

# Removes a shortcut only if it points into $Dir, so a same-named shortcut the user made for something else survives.
function Remove-ShortcutInto([string]$Path, [string]$Dir) {
    $target = Get-ShortcutTarget $Path
    if (-not $target) { return $false }
    $full = [IO.Path]::GetFullPath($Dir).TrimEnd('\') + '\'
    if (-not $target.StartsWith($full, [StringComparison]::OrdinalIgnoreCase)) { return $false }
    Remove-Item -LiteralPath $Path -Force
    return $true
}

function Test-PathUnder([string]$Path, [string]$Dir) {
    if (-not $Path) { return $false }
    $full = [IO.Path]::GetFullPath($Dir).TrimEnd('\') + '\'
    return $Path.Trim('"').StartsWith($full, [StringComparison]::OrdinalIgnoreCase)
}

# install-shell.ps1 backs up the Shell value it replaces. When the value it finds is the exe it installed itself
# earlier (for example the old MinShell.exe, or Dashboard from another folder), that backup already holds the user's
# real original shell and must be kept: overwriting it would make uninstall-shell.ps1 "restore" our old exe, which may
# no longer exist, leaving the user with no shell at sign-in.
function Test-KeepShellBackup([string]$BackupFile, [string]$CurrentValue, [string]$NewExe) {
    if (-not (Test-Path -LiteralPath $BackupFile)) { return $false }
    if ($CurrentValue -and ($CurrentValue -eq $NewExe)) { return $true }
    try { $backup = Get-Content -Raw -LiteralPath $BackupFile | ConvertFrom-Json } catch { return $false }
    return [bool]($CurrentValue -and $backup.InstalledExe -and ($CurrentValue -eq $backup.InstalledExe))
}

Export-ModuleMember -Function * -Variable ExeName
