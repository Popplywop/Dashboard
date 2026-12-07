<#
.SYNOPSIS  Publishes Dashboard (shell + views; Release, win-x64, framework-dependent) to .\publish
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

$out = Join-Path $root 'publish'
Write-Host "Publishing Dashboard to $out ..."
dotnet publish (Join-Path $root 'src\Dashboard.App') -c Release -r win-x64 --self-contained false -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

$exe = Join-Path $out 'Dashboard.App.exe'
if (-not (Test-Path $exe)) { throw "Publish finished but $exe was not found" }
Write-Host ""
Write-Host "Published: $exe"
