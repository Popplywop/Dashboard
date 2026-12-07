<#
.SYNOPSIS  Removes a Dashboard install made by install.ps1 (current user, no admin rights needed).
.DESCRIPTION
  Quits Dashboard if it runs from the install folder, removes the Start menu and Startup shortcuts that point into it,
  and deletes the install folder. Your settings, rules and logs are kept unless you pass -RemoveUserData (which asks
  you to type YES first).
  Refuses while Dashboard is your sign-in shell: run scripts\uninstall-shell.ps1 and sign out and in first, or you
  would sign in to no shell at all.
.EXAMPLE
  pwsh -File scripts\uninstall.ps1
.EXAMPLE
  pwsh -File scripts\uninstall.ps1 -RemoveUserData
#>
param(
    [string]$InstallDir,
    [switch]$RemoveUserData,
    [string]$StartupFolder = [Environment]::GetFolderPath('Startup'),
    [string]$StartMenuFolder = [Environment]::GetFolderPath('Programs')
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'lib\Install.psm1') -Force
if (-not $InstallDir) { $InstallDir = Get-DefaultInstallDir }
$InstallDir = [IO.Path]::GetFullPath($InstallDir)

function Fail([string]$Message, [int]$Code = 1) { Write-Host "ERROR: $Message" -ForegroundColor Red; exit $Code }

$shellValue = (Get-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows NT\CurrentVersion\Winlogon' -Name Shell -ErrorAction SilentlyContinue).Shell
if (Test-PathUnder $shellValue $InstallDir) {
    Fail ("Dashboard is your sign-in shell ($shellValue). Run scripts\uninstall-shell.ps1, sign out and back in, " +
          "then run this again.") 2
}
if (-not (Test-SafeInstallDir $InstallDir)) {
    Fail "$InstallDir does not look like a Dashboard install (no $ExeName). Nothing was removed."
}

# Quit only an instance that runs from this folder; its files cannot be deleted while it runs.
$mine = @(Get-Process Dashboard.App -ErrorAction SilentlyContinue | Where-Object { Test-PathUnder $_.Path $InstallDir })
if ($mine.Count -gt 0) {
    Write-Host "Quitting Dashboard (windows and taskbar are restored)..."
    Start-Process -FilePath $mine[0].Path -ArgumentList '--cmd', 'quit' -WindowStyle Hidden -Wait
    $deadline = (Get-Date).AddSeconds(20)
    while (($mine | Where-Object { -not $_.HasExited }) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 250 }
    if ($mine | Where-Object { -not $_.HasExited }) { Fail "Dashboard did not quit within 20 s. Quit it from the bar menu and run this again." }
}

foreach ($lnk in @((Join-Path $StartMenuFolder 'Dashboard.lnk'), (Join-Path $StartupFolder 'Dashboard.lnk'))) {
    if (Remove-ShortcutInto $lnk $InstallDir) { Write-Host "Removed $lnk" }
}
if (Test-Path -LiteralPath $InstallDir) {
    Remove-Item -LiteralPath $InstallDir -Recurse -Force
    Write-Host "Removed $InstallDir"
} else {
    Write-Host "$InstallDir was not there."
}

if ($RemoveUserData) {
    $backup = Join-Path $env:LOCALAPPDATA 'MinShell\shell-backup.json'
    if (Test-Path -LiteralPath $backup) {
        # The backup holds your original sign-in shell; deleting it would lose the way back.
        Fail "Not removing user data: $backup exists (shell mode was installed). Run scripts\uninstall-shell.ps1 first." 2
    }
    $folders = @(
        (Join-Path $env:USERPROFILE '.dashboard'),
        (Join-Path $env:LOCALAPPDATA 'Dashboard'),
        (Join-Path $env:LOCALAPPDATA 'MinShell')
    ) | Where-Object { Test-Path -LiteralPath $_ }
    if ($folders.Count -eq 0) { Write-Host "No user data found." }
    else {
        Write-Host ""
        Write-Host "This permanently deletes your Dashboard settings, rules, view layout and logs:" -ForegroundColor Yellow
        $folders | ForEach-Object { Write-Host "    $_" }
        Write-Host "(%USERPROFILE%\.minshell, the old MinShell config, is left alone.)"
        $answer = Read-Host "Type YES to delete them"
        if ($answer -cne 'YES') { Write-Host "User data kept." }
        else { $folders | ForEach-Object { Remove-Item -LiteralPath $_ -Recurse -Force; Write-Host "Removed $_" } }
    }
}
Write-Host "Done." -ForegroundColor Green
exit 0
