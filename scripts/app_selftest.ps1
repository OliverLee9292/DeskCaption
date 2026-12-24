<#
.SYNOPSIS
Draws every window of the app with sample content into pictures and measures the drawing speed.

.DESCRIPTION
Runs DeskCaption.exe --selftest. Needs no sound, network, models or visible desktop. The app gets a temporary folder of its
own (DESKCAPTION_HOME), so an installed DeskCaption and its settings are not touched.

.PARAMETER Exe
The program to test. Without it, artifacts\DeskCaption.exe, which app\build.ps1 makes.

.PARAMETER Out
Folder for the pictures and the reports. Without it, artifacts\selftest.

.PARAMETER Language
en, ko or both.

.EXAMPLE
.\app\build.ps1; .\scripts\app_selftest.ps1
#>
[CmdletBinding()]
param([string]$Exe, [string]$Out, [ValidateSet('en', 'ko')][string[]]$Language = @('en', 'ko'))
$ErrorActionPreference = 'Stop'
$artifacts = Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts'
if (-not $Exe) { $Exe = Join-Path $artifacts 'DeskCaption.exe' }
if (-not $Out) { $Out = Join-Path $artifacts 'selftest' }
if (-not (Test-Path $Exe)) { throw "$Exe does not exist. Build the app first: app\build.ps1" }
New-Item -ItemType Directory -Force $Out | Out-Null
$Exe = (Resolve-Path $Exe).ProviderPath
$Out = (Resolve-Path $Out).ProviderPath

$before = $env:DESKCAPTION_HOME
$temporary = Join-Path ([IO.Path]::GetTempPath()) ('DeskCaption selftest ' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory $temporary | Out-Null
$failed = $false
try {
    $env:DESKCAPTION_HOME = $temporary
    foreach ($l in $Language) {
        $prefix = Join-Path $Out "$($l)_"
        Remove-Item "$prefix*" -Force -ErrorAction SilentlyContinue
        $p = Start-Process $Exe -ArgumentList "--selftest `"$prefix`" --language $l" -PassThru
        $null = $p.Handle # without this, Windows PowerShell does not keep the exit code
        if (-not $p.WaitForExit(120000)) {
            $p.Kill()
            $p.WaitForExit()
            Write-Warning "$($l): not finished after two minutes; stopped"
            $failed = $true
            continue
        }
        "$($l): $(@(Get-ChildItem "$prefix*.png").Count) pictures, exit code $($p.ExitCode)"
        if (Test-Path "$($prefix)report.txt") { Get-Content "$($prefix)report.txt" -Encoding UTF8 | ForEach-Object { "  $_" } }
        if ($p.ExitCode -ne 0) { $failed = $true }
    }
}
finally {
    $env:DESKCAPTION_HOME = $before
    Remove-Item $temporary -Recurse -Force -ErrorAction SilentlyContinue
}
"Pictures and reports: $Out"
if ($failed) { exit 1 }
