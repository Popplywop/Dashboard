<#
.SYNOPSIS  Tests for install.ps1, uninstall.ps1 and the helpers in scripts\lib\Install.psm1.
.DESCRIPTION
  Uses only temp folders (fake published app, install folder, Start menu and Startup folders); never touches your real
  install, shortcuts or registry (the scripts only read HKCU Winlogon Shell). Needs no desktop session.
  Plain PowerShell asserts, no test framework. Exit code = number of failed tests.
.EXAMPLE
  pwsh -File scripts\tests\install-scripts.tests.ps1
  powershell -File scripts\tests\install-scripts.tests.ps1
#>
$ErrorActionPreference = 'Stop'
$scripts = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $scripts 'lib\Install.psm1') -Force
$host_ = (Get-Process -Id $PID).Path   # run the scripts under the same PowerShell as the tests
$failed = 0
$passed = 0

function Test([string]$Name, [scriptblock]$Body) {
    $script:tmp = Join-Path ([IO.Path]::GetTempPath()) ("dashboard-install-test-" + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tmp | Out-Null
    try { & $Body; Write-Host "PASS $Name" -ForegroundColor Green; $script:passed++ }
    catch { Write-Host "FAIL $Name`n     $($_.Exception.Message)" -ForegroundColor Red; $script:failed++ }
    finally { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }
}
function Assert([bool]$Condition, [string]$What) { if (-not $Condition) { throw "expected: $What" } }

function New-FakePublish([string]$Dir, [hashtable]$Files = @{}) {
    New-Item -ItemType Directory -Force -Path $Dir | Out-Null
    Set-Content -LiteralPath (Join-Path $Dir 'Dashboard.App.exe') -Value 'not a real exe'
    Set-Content -LiteralPath (Join-Path $Dir 'appsettings.json') -Value '{ "shipped": 1 }'
    foreach ($k in $Files.Keys) { Set-Content -LiteralPath (Join-Path $Dir $k) -Value $Files[$k] }
    $Dir
}
# Runs a script in a child process and returns its exit code; output is kept for failure messages.
function Invoke-Script([string]$Name, [string[]]$Arguments) {
    $script:lastOutput = & $host_ -NoProfile -ExecutionPolicy Bypass -File (Join-Path $scripts $Name) @Arguments 2>&1 | Out-String
    return $LASTEXITCODE
}
function Paths {
    @{ Src = Join-Path $tmp 'src'; Dir = Join-Path $tmp 'install'; Menu = Join-Path $tmp 'menu'; Startup = Join-Path $tmp 'startup' }
}
function Install-Args($p, [string[]]$Extra = @()) {
    @('-SourceDir', $p.Src, '-InstallDir', $p.Dir, '-StartMenuFolder', $p.Menu, '-StartupFolder', $p.Startup) + $Extra
}

Test 'install copies the app and creates only a Start menu shortcut' {
    $p = Paths; New-FakePublish $p.Src | Out-Null
    $code = Invoke-Script 'install.ps1' (Install-Args $p)
    Assert ($code -eq 0) "exit 0, got $code`n$lastOutput"
    Assert (Test-Path (Join-Path $p.Dir 'Dashboard.App.exe')) 'exe copied'
    Assert ((Get-ShortcutTarget (Join-Path $p.Menu 'Dashboard.lnk')) -ieq (Join-Path $p.Dir 'Dashboard.App.exe')) 'Start menu shortcut to the exe'
    Assert (-not (Test-Path (Join-Path $p.Startup 'Dashboard.lnk'))) 'no Startup shortcut without -StartAtSignIn'
}

Test '-StartAtSignIn creates a Startup shortcut, -NoStartMenuShortcut skips the Start menu' {
    $p = Paths; New-FakePublish $p.Src | Out-Null
    $code = Invoke-Script 'install.ps1' (Install-Args $p @('-StartAtSignIn', '-NoStartMenuShortcut'))
    Assert ($code -eq 0) "exit 0, got $code`n$lastOutput"
    Assert ((Get-ShortcutTarget (Join-Path $p.Startup 'Dashboard.lnk')) -ieq (Join-Path $p.Dir 'Dashboard.App.exe')) 'Startup shortcut to the exe'
    Assert (-not (Test-Path (Join-Path $p.Menu 'Dashboard.lnk'))) 'no Start menu shortcut'
}

Test 'upgrade replaces the files and keeps start at sign-in' {
    $p = Paths; New-FakePublish $p.Src @{ 'old.dll' = 'v1' } | Out-Null
    Assert ((Invoke-Script 'install.ps1' (Install-Args $p @('-StartAtSignIn'))) -eq 0) "first install`n$lastOutput"
    Remove-Item (Join-Path $p.Src 'old.dll'); Set-Content (Join-Path $p.Src 'new.dll') 'v2'
    $code = Invoke-Script 'install.ps1' (Install-Args $p)
    Assert ($code -eq 0) "exit 0, got $code`n$lastOutput"
    Assert (-not (Test-Path (Join-Path $p.Dir 'old.dll'))) 'file removed from the new version is gone'
    Assert (Test-Path (Join-Path $p.Dir 'new.dll')) 'new file present'
    Assert (Test-Path (Join-Path $p.Startup 'Dashboard.lnk')) 'Startup shortcut kept'
}

Test 'upgrade keeps an edited appsettings.json and saves the shipped one as appsettings.default.json' {
    $p = Paths; New-FakePublish $p.Src | Out-Null
    Assert ((Invoke-Script 'install.ps1' (Install-Args $p)) -eq 0) "first install`n$lastOutput"
    Set-Content (Join-Path $p.Dir 'appsettings.json') '{ "mine": true }'
    Set-Content (Join-Path $p.Src 'appsettings.json') '{ "shipped": 2 }'
    $code = Invoke-Script 'install.ps1' (Install-Args $p)
    Assert ($code -eq 0) "exit 0, got $code`n$lastOutput"
    Assert ((Get-Content -Raw (Join-Path $p.Dir 'appsettings.json')) -match '"mine"') 'edited settings kept'
    $default = Join-Path $p.Dir 'appsettings.default.json'
    $got = if (Test-Path $default) { Get-Content -Raw $default } else { '<missing>' }
    Assert ($got -match '"shipped": 2') "shipped settings saved aside, got $got`n$lastOutput"
}

Test 'install refuses a folder that is not a Dashboard install and leaves it untouched' {
    $p = Paths; New-FakePublish $p.Src | Out-Null
    New-Item -ItemType Directory -Path $p.Dir | Out-Null; Set-Content (Join-Path $p.Dir 'precious.txt') 'keep me'
    $code = Invoke-Script 'install.ps1' (Install-Args $p)
    Assert ($code -ne 0) 'non-zero exit'
    Assert ((Get-Content -Raw (Join-Path $p.Dir 'precious.txt')) -match 'keep me') 'user file untouched'
    Assert (-not (Test-Path (Join-Path $p.Dir 'Dashboard.App.exe'))) 'nothing copied'
}

Test 'install refuses a source folder without Dashboard.App.exe' {
    $p = Paths; New-Item -ItemType Directory -Path $p.Src | Out-Null
    $code = Invoke-Script 'install.ps1' (Install-Args $p)
    Assert ($code -ne 0) 'non-zero exit'
    Assert (-not (Test-Path $p.Dir)) 'install folder not created'
}

Test 'uninstall removes the folder and our shortcuts, but not a same-named shortcut to something else' {
    $p = Paths; New-FakePublish $p.Src | Out-Null
    Assert ((Invoke-Script 'install.ps1' (Install-Args $p @('-StartAtSignIn'))) -eq 0) "install`n$lastOutput"
    $otherMenu = Join-Path $tmp 'othermenu'
    New-Shortcut -Path (Join-Path $otherMenu 'Dashboard.lnk') -Target (Join-Path $env:WINDIR 'notepad.exe')
    $code = Invoke-Script 'uninstall.ps1' @('-InstallDir', $p.Dir, '-StartMenuFolder', $p.Menu, '-StartupFolder', $p.Startup)
    Assert ($code -eq 0) "exit 0, got $code`n$lastOutput"
    Assert (-not (Test-Path $p.Dir)) 'install folder removed'
    Assert (-not (Test-Path (Join-Path $p.Menu 'Dashboard.lnk'))) 'Start menu shortcut removed'
    Assert (-not (Test-Path (Join-Path $p.Startup 'Dashboard.lnk'))) 'Startup shortcut removed'
    $code = Invoke-Script 'uninstall.ps1' @('-InstallDir', (Join-Path $tmp 'nothing'), '-StartMenuFolder', $otherMenu, '-StartupFolder', $p.Startup)
    Assert (Test-Path (Join-Path $otherMenu 'Dashboard.lnk')) 'foreign shortcut kept'
}

Test 'uninstall refuses a folder that is not a Dashboard install' {
    $p = Paths; New-Item -ItemType Directory -Path $p.Dir | Out-Null; Set-Content (Join-Path $p.Dir 'precious.txt') 'keep me'
    $code = Invoke-Script 'uninstall.ps1' @('-InstallDir', $p.Dir, '-StartMenuFolder', $p.Menu, '-StartupFolder', $p.Startup)
    Assert ($code -ne 0) 'non-zero exit'
    Assert (Test-Path (Join-Path $p.Dir 'precious.txt')) 'user file untouched'
}

Test 'Test-KeepShellBackup keeps the original backup when switching from an exe we installed' {
    $b = Join-Path $tmp 'shell-backup.json'
    Assert (-not (Test-KeepShellBackup $b 'C:\old\MinShell.exe' 'C:\new\Dashboard.App.exe')) 'no backup file: write a new one'
    @{ HadValue = $false; Value = $null; InstalledExe = 'C:\old\MinShell.exe' } | ConvertTo-Json | Set-Content $b
    Assert (Test-KeepShellBackup $b 'C:\old\MinShell.exe' 'C:\new\Dashboard.App.exe') 'switching from our old exe keeps it'
    Assert (Test-KeepShellBackup $b 'C:\new\Dashboard.App.exe' 'C:\new\Dashboard.App.exe') 'repeated install keeps it'
    Assert (-not (Test-KeepShellBackup $b 'C:\other\shell.exe' 'C:\new\Dashboard.App.exe')) 'a shell we did not install: back it up'
    @{ HadValue = $true; Value = 'C:\x.exe' } | ConvertTo-Json | Set-Content $b
    Assert (-not (Test-KeepShellBackup $b 'C:\old\MinShell.exe' 'C:\new\Dashboard.App.exe')) 'backup without InstalledExe: back up again'
}

Test 'Test-SafeInstallDir accepts missing, empty and Dashboard folders only' {
    Assert (Test-SafeInstallDir (Join-Path $tmp 'missing')) 'missing'
    New-Item -ItemType Directory (Join-Path $tmp 'empty') | Out-Null
    Assert (Test-SafeInstallDir (Join-Path $tmp 'empty')) 'empty'
    New-FakePublish (Join-Path $tmp 'dash') | Out-Null
    Assert (Test-SafeInstallDir (Join-Path $tmp 'dash')) 'Dashboard install'
    New-Item -ItemType Directory (Join-Path $tmp 'other') | Out-Null; Set-Content (Join-Path $tmp 'other\a.txt') 'x'
    Assert (-not (Test-SafeInstallDir (Join-Path $tmp 'other'))) 'folder with other files'
}

Write-Host ""
Write-Host "$passed passed, $failed failed"
exit $failed
