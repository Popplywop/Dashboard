<#
.SYNOPSIS  Reverts install-shell.ps1: restores the backed-up HKCU Shell value, or removes it so HKLM's explorer.exe applies.
#>
$ErrorActionPreference = 'Stop'

$keyPath = 'HKCU:\Software\Microsoft\Windows NT\CurrentVersion\Winlogon'
$backupFile = Join-Path (Join-Path $env:LOCALAPPDATA 'MinShell') 'shell-backup.json'

$restored = $false
if (Test-Path $backupFile) {
    $backup = Get-Content -Raw -Path $backupFile | ConvertFrom-Json
    if ($backup.HadValue -and $backup.Value) {
        Set-ItemProperty -Path $keyPath -Name 'Shell' -Value $backup.Value -Type String
        Write-Host "Restored HKCU Shell to previous value: $($backup.Value)"
        $restored = $true
    }
}
if (-not $restored) {
    if ((Test-Path $keyPath) -and (Get-ItemProperty -Path $keyPath -Name 'Shell' -ErrorAction SilentlyContinue)) {
        Remove-ItemProperty -Path $keyPath -Name 'Shell'
        Write-Host "Removed HKCU Shell value; the machine-wide shell (explorer.exe) applies again."
    } else {
        Write-Host "HKCU Shell value was not set; nothing to remove."
    }
}
if (Test-Path $backupFile) { Remove-Item -Path $backupFile -Force }

Write-Host ""
Write-Host "Sign out and back in for the change to take effect." -ForegroundColor Green
Write-Host "If you are in MinShell right now: Ctrl+Shift+Esc > Run new task > explorer.exe"
