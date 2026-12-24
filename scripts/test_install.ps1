<#
.SYNOPSIS
Installs the personal app for the current user, starts it, installs it over itself, removes it, and checks that nothing is left.

.DESCRIPTION
This changes the profile of the user who runs it, as the download does: a folder in %LOCALAPPDATA%, two shortcuts and an entry in Windows'
list of apps. Because it ends with the uninstaller, it refuses to run where the app or its predecessor is in use. Made for the build server and
for virtual machines.

.PARAMETER Exe
The app to test. Without it: both downloads of artifacts\release.

.EXAMPLE
.\scripts\package.ps1; .\scripts\test_install.ps1
#>
[CmdletBinding()]
param([string[]]$Exe)
$ErrorActionPreference = 'Stop'
$release = Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts\release'
if (-not $Exe) { $Exe = 'en', 'ko' | ForEach-Object { Join-Path $release "DeskCaption-Personal-$_.exe" } }

$place = Join-Path $env:LOCALAPPDATA 'DeskCaption'
$installed = Join-Path $place 'DeskCaption.exe'
$entry = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\DeskCaption'
$atStart = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$shortcuts = foreach ($folder in 'Desktop', 'Programs') {
    foreach ($name in 'DeskCaption', '모두의 자막') { Join-Path ([Environment]::GetFolderPath($folder)) "$name.lnk" }
}

function Assert([bool]$Condition, [string]$What) {
    if (-not $Condition) { throw "FAILED: $What" }
    "ok    $What"
}

function Wait-Until([scriptblock]$Condition, [int]$Seconds) {
    $until = (Get-Date).AddSeconds($Seconds)
    while (-not (& $Condition)) {
        if ((Get-Date) -gt $until) { return $false }
        Start-Sleep -Milliseconds 250
    }
    $true
}

function Invoke-App([string]$Program, [string[]]$Arguments) {
    $p = Start-Process $Program -ArgumentList $Arguments -PassThru
    $null = $p.Handle # otherwise the exit code is lost
    if (-not $p.WaitForExit(60000)) { throw "FAILED: $Program $Arguments did not finish" }
    $p.ExitCode
}

function Get-Traces {
    @($place, (Join-Path $env:LOCALAPPDATA 'LanCaption'), $entry) + $shortcuts | Where-Object { Test-Path -LiteralPath $_ }
    if ((Get-ItemProperty $atStart -ErrorAction SilentlyContinue).PSObject.Properties.Name -contains 'DeskCaption') { "$atStart\DeskCaption" }
}

$there = @(Get-Traces)
if ($there) { throw "the app is in use on this PC, and this test would remove it: $($there -join ', ')" }
if ($env:DESKCAPTION_HOME) { throw 'DESKCAPTION_HOME is set: the app would not install itself' }

foreach ($download in $Exe) {
    $name = Split-Path $download -Leaf
    $hash = (Get-FileHash $download).Hash
    $app = $null
    try {
        Assert ((Invoke-App $download '/S') -eq 0) "${name}: installs without a question"
        Assert ((Get-FileHash $installed).Hash -eq $hash) "${name}: the program is in place"
        $listed = Get-ItemProperty $entry
        Assert ($listed.DisplayVersion -eq (Get-Item $download).VersionInfo.ProductVersion.Split('+')[0]) "${name}: is in Windows' list of apps with its version"
        $shell = New-Object -ComObject Shell.Application # WScript.Shell cannot read a Korean name on an English Windows
        $targets = @($shortcuts | Where-Object { Test-Path -LiteralPath $_ } | ForEach-Object {
                $shell.NameSpace((Split-Path $_)).ParseName((Split-Path $_ -Leaf)).GetLink.Path
            })
        Assert ($targets.Count -eq 2 -and -not ($targets | Where-Object { $_ -ne $installed })) "${name}: has a shortcut on the desktop and in the start menu"

        $app = Start-Process $installed -PassThru
        Assert (Wait-Until { $app.Refresh(); $app.HasExited -or $app.MainWindowHandle -ne 0 } 60) "${name}: starts"
        Assert (-not $app.HasExited) "${name}: shows its first window"
        Assert ((Invoke-App $download '/S') -eq 0) "${name}: can be installed again while it runs"
        Assert (-not $app.HasExited) "${name}: goes on running meanwhile"

        Assert ((Invoke-App $installed '/uninstall', '/S') -eq 0) "${name}: uninstalls without a question"
        Assert (Wait-Until { $app.HasExited } 5) "${name}: the running app was closed first"
        $gone = Wait-Until { -not (Get-Traces) } 30
        Assert $gone "${name}: leaves nothing behind $(@(Get-Traces) -join ', ')"
    }
    finally {
        if ($app -and -not $app.HasExited) { Stop-Process -Id $app.Id -Force }
    }
}
'The app can be installed and removed.'
