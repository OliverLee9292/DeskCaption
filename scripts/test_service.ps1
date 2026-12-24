<#
.SYNOPSIS
Registers an installed server as a Windows service with install-service.cmd, uses it, lets it crash, and removes it as the guide says.

.DESCRIPTION
Needs administrator rights and a server that setup has finished. It changes this PC while it runs: a service, a firewall rule, and the
permissions of the server's folder, and those of Python if every user can change it. It refuses to run where a DeskCaption service exists.
Made for the build server and for virtual machines; test_package.ps1 -Service calls it.

.PARAMETER Folder
The folder of the server, the one with install-service.cmd.

.PARAMETER Invite
An invite code of this server.
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Folder, [Parameter(Mandatory)][string]$Invite)
$ErrorActionPreference = 'Stop'
$name = 'DeskCaption'
$server = Join-Path $Folder 'server'
$command = Join-Path $server '.venv\Scripts\deskcaption-server.exe'
$port = (Get-Content (Join-Path $server 'config.json') -Raw -Encoding utf8 | ConvertFrom-Json).port
$rule = "DeskCaption $port"

function Assert([bool]$Condition, [string]$What) {
    if (-not $Condition) { throw "FAILED: $What" }
    "ok    $What"
}

function Wait-Until([scriptblock]$Condition, [int]$Seconds) {
    $until = (Get-Date).AddSeconds($Seconds)
    while (-not (& $Condition)) {
        if ((Get-Date) -gt $until) { return $false }
        Start-Sleep -Milliseconds 500
    }
    $true
}

# what runs from the server's folder: NSSM, Python and llama-server
function Get-Programs([string]$Like = '*') {
    @(Get-CimInstance Win32_Process | Where-Object { $_.Name -like $Like -and "$($_.ExecutablePath) $($_.CommandLine)".Contains($Folder) })
}

function Test-Doctor { & $command doctor --no-models *> $null; $LASTEXITCODE -eq 0 }

function Test-Captions([string]$When) {
    $sound = Get-ChildItem (Join-Path $server 'deskcaption_server\assets') -Filter *.wav | Select-Object -First 1
    & (Join-Path $server '.venv\Scripts\python.exe') (Join-Path $PSScriptRoot 'loadtest.py') 1 20 $sound.FullName --invite $Invite --patience 180
    Assert ($LASTEXITCODE -eq 0) "a simulated PC gets captions and translations $When"
}

$me = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'run this as administrator' }
if (Get-Service $name -ErrorAction SilentlyContinue) { throw "there is a service $name on this PC, and this test would remove it" }

$noPause = $env:DESKCAPTION_NO_PAUSE
try {
    $env:DESKCAPTION_NO_PAUSE = '1'
    # ---------------- registering ----------------
    $python = ((Get-Content (Join-Path $server '.venv\pyvenv.cfg')) -match '^home\s*=') -replace '^home\s*=\s*', '' | Select-Object -First 1
    $said = & (Join-Path $Folder 'install-service.cmd') 2>&1 | Out-String
    if ($LASTEXITCODE -and $said.Contains($python)) {
        Assert (-not (Get-Service $name -ErrorAction SilentlyContinue)) 'a Python that every user of the PC can change is refused'
        # as the message says; S-1-5-32-545 is Users
        & icacls $python /inheritance:r /grant:r '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-545:(OI)(CI)RX' /q | Out-Null
        $said = & (Join-Path $Folder 'install-service.cmd') 2>&1 | Out-String
    }
    if ($LASTEXITCODE) { $said }
    Assert ($LASTEXITCODE -eq 0) 'install-service.cmd ends without an error'
    $service = Get-CimInstance Win32_Service -Filter "Name='$name'"
    Assert ($service.State -eq 'Running' -and $service.StartMode -eq 'Auto') 'the service runs and starts with Windows'
    Assert ($service.PathName.Trim('"') -eq (Join-Path $Folder 'runtime\nssm.exe')) 'its program is in the folder that the script protects'
    $open = Get-NetFirewallRule -DisplayName $rule
    Assert ("$($open.Enabled) $($open.Direction) $($open.Action) $(($open | Get-NetFirewallPortFilter).LocalPort)" -eq "True Inbound Allow $port") 'the firewall lets the apps in'
    $allowed = (Get-Acl -LiteralPath $Folder).Access | ForEach-Object { $_.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value }
    $expected = 'S-1-5-32-544', 'S-1-5-18', $me.Identity.User.Value
    Assert (-not (Compare-Object @($allowed | Sort-Object -Unique) @($expected | Sort-Object -Unique))) 'nobody else can open the folder'
    Assert (Wait-Until { Test-Doctor } 180) 'doctor finds no problem'
    Test-Captions 'from the service'
    & (Join-Path $Folder 'invite.cmd') 'after the service' | Out-Null
    Assert ($LASTEXITCODE -eq 0) 'invite.cmd still works for the person who installed it'

    # ---------------- crashing ----------------
    $before = Get-Programs 'python.exe'
    $translator = Get-Programs 'llama-server.exe'
    Assert ($translator.Count -eq 1) 'one translation program runs'
    $before | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    Assert (Wait-Until { -not (Get-Process -Id $translator[0].ProcessId -ErrorAction SilentlyContinue) } 20) 'when the server crashes, its translation program ends too'
    Assert (Wait-Until { (Get-Programs 'python.exe') -and (Test-Doctor) } 180) 'the service starts the server again'
    Test-Captions 'after the crash'

    # ---------------- the same script again, the way it goes when the window has no administrator rights yet ----------------
    $line = Get-Content (Join-Path $Folder 'install-service.cmd') | Where-Object { $_ -match '-Verb RunAs' }
    Assert (@($line).Count -eq 1) 'install-service.cmd asks Windows for administrator rights'
    $asking = Join-Path ([IO.Path]::GetTempPath()) 'asking.cmd'
    Set-Content $asking "@echo off`r`nset options=-FirewallProfile Domain,Private`r`n$line" -Encoding ascii
    $env:self = Join-Path $Folder 'install-service.cmd'
    & $asking
    $env:self = $null
    Remove-Item $asking
    Assert (Wait-Until { "$((Get-NetFirewallRule -DisplayName $rule).Profile)" -eq 'Domain, Private' } 60) 'that window passes the folder and the options on'
    Assert (Wait-Until { (Get-Service $name).Status -eq 'Running' -and (Test-Doctor) } 180) 'and the service runs again'

    # ---------------- stopping and removing, as docs/en/server.md says ----------------
    Stop-Service $name
    Assert (Wait-Until { -not (Get-Programs 'python.exe') -and -not (Get-Programs 'llama-server.exe') } 20) 'after stopping it, nothing of the server runs'
    Start-Service $name
    Assert (Wait-Until { Test-Doctor } 180) 'it can be started again'
    Stop-Service $name
    & sc.exe delete $name | Out-Null
    Assert ($LASTEXITCODE -eq 0 -and (Wait-Until { -not (Get-Service $name -ErrorAction SilentlyContinue) } 20)) 'the service can be removed'
    Remove-NetFirewallRule -DisplayName $rule
    Assert (-not (Get-NetFirewallRule -DisplayName 'DeskCaption*' -ErrorAction SilentlyContinue)) 'no firewall rule is left'
    'The service can be installed and removed.'
}
catch {
    Get-ChildItem (Join-Path $server 'logs') -Filter *.log -ErrorAction SilentlyContinue | ForEach-Object { "---- $($_.Name)"; Get-Content $_.FullName -Tail 30 -Encoding utf8 }
    throw
}
finally {
    $env:DESKCAPTION_NO_PAUSE = $noPause
    if (Get-Service $name -ErrorAction SilentlyContinue) {
        Stop-Service $name -Force -ErrorAction SilentlyContinue
        & sc.exe delete $name | Out-Null
    }
    Remove-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue
}
