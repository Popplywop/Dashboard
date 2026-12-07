<#
.SYNOPSIS  Registers MinShell as YOUR shell (instead of explorer.exe) for the current user only.
.DESCRIPTION
  Sets HKCU\Software\Microsoft\Windows NT\CurrentVersion\Winlogon "Shell". Takes effect at next sign-in.
  The previous value is backed up to %LOCALAPPDATA%\MinShell\shell-backup.json.
  NOTHING is changed until you type YES.
#>
param(
    [Parameter(Mandatory = $true)][string]$ExePath
)
$ErrorActionPreference = 'Stop'

$keyPath = 'HKCU:\Software\Microsoft\Windows NT\CurrentVersion\Winlogon'
$backupDir = Join-Path $env:LOCALAPPDATA 'MinShell'
$backupFile = Join-Path $backupDir 'shell-backup.json'

if (-not (Test-Path -LiteralPath $ExePath -PathType Leaf)) {
    Write-Error "Executable not found: $ExePath"
    exit 1
}
$ExePath = (Resolve-Path -LiteralPath $ExePath).Path

$existing = $null
if (Test-Path $keyPath) {
    $existing = (Get-ItemProperty -Path $keyPath -Name 'Shell' -ErrorAction SilentlyContinue).Shell
}

Write-Host ""
Write-Host "This will set your per-user Windows shell to:" -ForegroundColor Yellow
Write-Host "    $ExePath"
Write-Host "Current HKCU Shell value: $(if ($existing) { $existing } else { '<not set> (explorer.exe from HKLM applies)' })"
Write-Host ""
Write-Host "How to get back if anything goes wrong:" -ForegroundColor Yellow
Write-Host "  1. Press Ctrl+Shift+Esc to open Task Manager"
Write-Host "  2. File > Run new task > type explorer.exe > OK"
Write-Host "  3. Run scripts\uninstall-shell.ps1, then sign out and back in"
Write-Host "  (Emergency hotkey inside MinShell: Ctrl+Alt+Shift+X)"
Write-Host ""
$answer = Read-Host "Type YES to continue"
if ($answer -cne 'YES') {
    Write-Host "Aborted. Nothing was changed."
    exit 1
}

New-Item -ItemType Directory -Force -Path $backupDir | Out-Null
$backup = [ordered]@{
    HadValue  = [bool]$existing
    Value     = $existing
    SavedAt   = (Get-Date).ToString('o')
    InstalledExe = $ExePath
}
# Never overwrite an earlier backup with our own value on a repeated install.
if ((Test-Path $backupFile) -and ($existing -eq $ExePath)) {
    Write-Host "Existing backup kept (shell already points at MinShell)."
} else {
    $backup | ConvertTo-Json | Set-Content -Path $backupFile -Encoding UTF8
    Write-Host "Backup written to $backupFile"
}

if (-not (Test-Path $keyPath)) { New-Item -Path $keyPath -Force | Out-Null }
Set-ItemProperty -Path $keyPath -Name 'Shell' -Value $ExePath -Type String
Write-Host ""
Write-Host "Done. HKCU Winlogon Shell = $ExePath" -ForegroundColor Green
Write-Host "SIGN OUT and sign back in for it to take effect."
Write-Host "To revert: run scripts\uninstall-shell.ps1 (or see the Task Manager steps above)."
