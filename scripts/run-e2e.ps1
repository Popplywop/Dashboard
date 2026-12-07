<#
.SYNOPSIS
  Builds the solution and runs the end-to-end suite (tests/Dashboard.E2E) against a real Dashboard.App instance.

.DESCRIPTION
  WHAT IT DOES TO YOUR DESKTOP: the suite starts Dashboard.App with an isolated config folder (your
  %USERPROFILE%\.dashboard is never read or written), switches workspaces, starts small test windows, and presses real
  keys (Win+N, Alt+Tab, ...). Your own windows on the active workspace get hidden and shown during the run. Do not type
  or use the mouse while it runs. It refuses to start while Dashboard.App or MinShell is already running.

  Output goes to <repo>\artifacts\e2e\: e2e.log (console output), e2e.trx (test results), exitcode.txt.
  The exit code is the test result (0 = all passed), 2 = refused to start, 124 = timeout (-ViaTask).

  -ViaTask: Claude Code and other service-like hosts run in session 0 and cannot see the desktop. This runs the same
  script inside your interactive session through a one-off scheduled task, waits for it and prints the log.

.EXAMPLE
  pwsh -File scripts\run-e2e.ps1                       # from a desktop terminal
.EXAMPLE
  pwsh -File scripts\run-e2e.ps1 -ViaTask              # from a non-interactive host
.EXAMPLE
  pwsh -File scripts\run-e2e.ps1 -Configuration Release -Filter "FullyQualifiedName~Snap"
#>
param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug',
    [string]$Filter,
    [switch]$ViaTask,
    [int]$TimeoutMinutes = 30,
    # Internal: the task's inner run reads Configuration/Filter from this JSON file. Filter strings contain & | ( ) =
    # and would otherwise have to survive two quoting levels (task argument -> conhost -> shell).
    [string]$ArgsFile
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$outDir = Join-Path $repo 'artifacts\e2e'
$logPath = Join-Path $outDir 'e2e.log'
$trxPath = Join-Path $outDir 'e2e.trx'
$exitPath = Join-Path $outDir 'exitcode.txt'
$taskName = 'DashboardE2E'

if ($ArgsFile) {
    $inner = Get-Content -LiteralPath $ArgsFile -Raw | ConvertFrom-Json
    $Configuration = $inner.Configuration
    $Filter = $inner.Filter
}

function Get-AppProcesses {
    @(Get-Process -Name 'Dashboard.App', 'MinShell' -ErrorAction SilentlyContinue)
}

function Write-Result([int]$code) {
    Write-Host ''
    Write-Host "Log: $logPath"
    Write-Host "Trx: $trxPath"
    Write-Host "Exit code: $code"
}

New-Item -ItemType Directory -Force -Path $outDir | Out-Null

# E2E and a normal instance would share the single-instance mutex, IPC pipe and recovery files.
if ((Get-AppProcesses).Count -gt 0) {
    Write-Host 'Refusing to run: Dashboard.App or MinShell is already running. Quit it first (Dashboard.App.exe --cmd quit).'
    exit 2
}

if (-not $ViaTask) {
    # ---- direct mode: must be in the interactive desktop session ----------------------------------
    if ([System.Diagnostics.Process]::GetCurrentProcess().SessionId -eq 0) {
        Write-Host 'This process runs in session 0 and cannot see the desktop. Use -ViaTask.'
        exit 2
    }

    Remove-Item -LiteralPath $logPath, $trxPath, $exitPath -ErrorAction SilentlyContinue
    $ErrorActionPreference = 'Continue' # native stderr must not abort the script (Windows PowerShell 5.1)

    & dotnet build (Join-Path $repo 'Dashboard.sln') -c $Configuration 2>&1 |
        ForEach-Object { "$_" } | Tee-Object -FilePath $logPath -Append
    $code = $LASTEXITCODE
    if ($code -eq 0) {
        $testFilter = 'Category=E2E'
        if ($Filter) { $testFilter = "Category=E2E&($Filter)" }
        $env:DASHBOARD_E2E = '1'
        try {
            & dotnet test (Join-Path $repo 'tests\Dashboard.E2E\Dashboard.E2E.csproj') -c $Configuration --no-build `
                --filter $testFilter --logger 'trx;LogFileName=e2e.trx' --results-directory $outDir 2>&1 |
                ForEach-Object { "$_" } | Tee-Object -FilePath $logPath -Append
            $code = $LASTEXITCODE
        }
        finally {
            Remove-Item Env:\DASHBOARD_E2E -ErrorAction SilentlyContinue
        }
    }

    Set-Content -LiteralPath $exitPath -Value $code
    Write-Result $code
    exit $code
}

# ---- -ViaTask: run the same script in the interactive session ------------------------------------
Remove-Item -LiteralPath $logPath, $trxPath, $exitPath -ErrorAction SilentlyContinue
$argsPath = Join-Path $outDir 'task-args.json'
[pscustomobject]@{ Configuration = $Configuration; Filter = $Filter } | ConvertTo-Json | Set-Content -LiteralPath $argsPath -Encoding UTF8

$shell = 'powershell.exe'
if (Get-Command pwsh.exe -ErrorAction SilentlyContinue) { $shell = 'pwsh.exe' }
$scriptPath = Join-Path $PSScriptRoot 'run-e2e.ps1'
# conhost --headless: the task's console is then not a visible, workspace-managed window.
$action = New-ScheduledTaskAction -Execute 'conhost.exe' -Argument (
    "--headless $shell -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$scriptPath`" -ArgsFile `"$argsPath`"")
$principal = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" -LogonType Interactive -RunLevel Limited
# The defaults would refuse to start (or stop the run) on battery power.
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
    -ExecutionTimeLimit (New-TimeSpan -Minutes ($TimeoutMinutes + 5))

$timedOut = $false
try {
    Register-ScheduledTask -TaskName $taskName -Action $action -Principal $principal -Settings $settings -Force | Out-Null
    Start-ScheduledTask -TaskName $taskName
    Write-Host "Started scheduled task $taskName in your interactive session; waiting (timeout $TimeoutMinutes min)."

    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    # Give the task time to leave 'Ready'; a very short run may already be finished.
    while ($sw.Elapsed.TotalSeconds -lt 15 -and -not (Test-Path -LiteralPath $exitPath) -and
        (Get-ScheduledTask -TaskName $taskName).State -eq 'Ready') { Start-Sleep -Seconds 1 }
    while ((Get-ScheduledTask -TaskName $taskName).State -in 'Running', 'Queued') {
        if ($sw.Elapsed.TotalMinutes -ge $TimeoutMinutes) { $timedOut = $true; break }
        Start-Sleep -Seconds 1
    }

    if ($timedOut) {
        Write-Host "Timed out after $TimeoutMinutes minutes; stopping the task and restoring the desktop."
        Stop-ScheduledTask -TaskName $taskName
        $exe = Join-Path $repo "src\Dashboard.App\bin\$Configuration\net11.0-windows\Dashboard.App.exe"
        $running = @(Get-Process -Name 'Dashboard.App' -ErrorAction SilentlyContinue)
        if ($running.Count -gt 0) {
            # Start-Process -Wait: Dashboard.App is a GUI-subsystem exe, so '&' would not wait for it.
            try { Start-Process -FilePath $exe -ArgumentList '--cmd', 'quit' -Wait -WindowStyle Hidden } catch { Write-Host "quit failed: $_" }
            $wait = [System.Diagnostics.Stopwatch]::StartNew()
            while ((Get-Process -Name 'Dashboard.App' -ErrorAction SilentlyContinue) -and $wait.Elapsed.TotalSeconds -lt 15) {
                Start-Sleep -Milliseconds 500
            }
            Get-Process -Name 'Dashboard.App' -ErrorAction SilentlyContinue | Stop-Process -Force
        }
        # --restore is safe any time; it shows windows hidden by workspaces and fixes taskbar/work area.
        if (Test-Path -LiteralPath $exe) {
            try { Start-Process -FilePath $exe -ArgumentList '--restore' -Wait -WindowStyle Hidden } catch { Write-Host "restore failed: $_" }
        }
        Get-Process -Name 'DashboardTestWindow' -ErrorAction SilentlyContinue | Stop-Process -Force
    }
}
finally {
    Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue
}

if (Test-Path -LiteralPath $logPath) { Get-Content -LiteralPath $logPath }

if ($timedOut) {
    Write-Result 124
    exit 124
}
$code = 1
if (Test-Path -LiteralPath $exitPath) {
    $code = [int](Get-Content -LiteralPath $exitPath -Raw).Trim()
}
else {
    Write-Host 'The task finished without writing exitcode.txt (it may have failed to start or crashed).'
}
Write-Result $code
exit $code
