<#
Registers the team server as a Windows service that starts with the PC (NSSM), and opens its port in Windows Firewall.
Run it as administrator after setup. Re-running is safe.

The service runs with full rights, so nobody else may change its programs: the script takes away the access of other users to the
whole folder. Administrators, Windows and the account that runs the script keep theirs.

  .\scripts\install_service.ps1
  .\scripts\install_service.ps1 -Nssm C:\Users\me\Downloads\nssm.exe   # without internet; it is copied to runtime\nssm.exe
  .\scripts\install_service.ps1 -FirewallProfile Domain,Private        # open the port only on those network types, also later
#>
param([string]$Nssm, [string]$Name = 'DeskCaption', [string[]]$FirewallProfile = @('Any'))
$ErrorActionPreference = 'Stop'
trap { Write-Host $_.Exception.Message -ForegroundColor Red; exit 1 }   # the sentence only, without the place in this script
. (Join-Path $PSScriptRoot 'language.ps1')
$root = Split-Path $PSScriptRoot -Parent
$server = Join-Path $root 'server'
$py = Join-Path $server '.venv\Scripts\python.exe'
$config = Join-Path $server 'config.json'
$logs = Join-Path $server 'logs'
$me = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw (T 'run this as administrator' '관리자 권한으로 실행하십시오') }
if (-not (Test-Path $py) -or -not (Test-Path $config)) { throw (T 'run scripts\install_server.ps1 first' 'scripts\install_server.ps1을 먼저 실행하십시오') }
$port = (Get-Content $config -Raw -Encoding utf8 | ConvertFrom-Json).port
if (-not $port) { $port = 18443 }

function Protect-Folder([string]$Folder) {
  $user = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
  # S-1-5-32-544 is Administrators and S-1-5-18 is SYSTEM, in every language of Windows
  & icacls $Folder /inheritance:r /grant:r '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-18:(OI)(CI)F' "*${user}:(OI)(CI)F" /q | Out-Null
  if ($LASTEXITCODE) { throw (T "could not set the permissions of $Folder" "폴더 권한을 바꾸지 못했습니다: $Folder") }
}

function Test-OthersCanChange([string]$Path) {
  $everyone = 'S-1-1-0', 'S-1-5-11', 'S-1-5-4', 'S-1-5-32-545'   # Everyone, Authenticated Users, Interactive, Users
  $change = [Security.AccessControl.FileSystemRights]'WriteData, AppendData, Delete, DeleteSubdirectoriesAndFiles, ChangePermissions, TakeOwnership'
  $rules = (Get-Acl -LiteralPath $Path).GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])
  [bool]($rules | Where-Object { $_.AccessControlType -eq 'Allow' -and $_.IdentityReference.Value -in $everyone -and
      ($_.FileSystemRights -band $change) -and -not ($_.PropagationFlags -band [Security.AccessControl.PropagationFlags]::InheritOnly) })
}

# NSSM 2.24 (public domain) runs a program as a service. Only the exact known file is accepted.
function Save-Nssm([string]$Target) {
  $temporary = Join-Path (Split-Path $Target) 'nssm-download'
  New-Item -ItemType Directory -Force $temporary | Out-Null
  try {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $zip = Join-Path $temporary 'nssm.zip'
    foreach ($url in 'https://nssm.cc/release/nssm-2.24.zip', 'https://web.archive.org/web/2020id_/https://nssm.cc/release/nssm-2.24.zip') {
      try { Invoke-WebRequest $url -OutFile $zip -UseBasicParsing -TimeoutSec 60 } catch { continue }
      if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne '727D1E42275C605E0F04ABA98095C38A8E1E46DEF453CDFFCE42869428AA6743') { continue }
      Expand-Archive $zip $temporary -Force
      Copy-Item (Join-Path $temporary 'nssm-2.24\win64\nssm.exe') $Target
      return
    }
  } finally { Remove-Item $temporary -Recurse -Force }
  throw (T 'NSSM could not be downloaded. Get nssm-2.24.zip from https://nssm.cc/download on any PC and name the program in it: -Nssm C:\folder\nssm.exe' `
           'NSSM을 내려받지 못했습니다. 다른 PC에서 https://nssm.cc/download 의 nssm-2.24.zip을 받아 그 안의 프로그램을 적으십시오: -Nssm C:\folder\nssm.exe')
}

$ownNssm = Join-Path $root 'runtime\nssm.exe'
if (-not (Test-Path $ownNssm)) {
  New-Item -ItemType Directory -Force (Split-Path $ownNssm) | Out-Null
  if ($Nssm) { Copy-Item $Nssm $ownNssm } else { Save-Nssm $ownNssm }
}
$Nssm = $ownNssm
New-Item -ItemType Directory -Force $logs | Out-Null
Protect-Folder $root
$python = ((Get-Content (Join-Path $server '.venv\pyvenv.cfg')) -match '^home\s*=') -replace '^home\s*=\s*', '' | Select-Object -First 1
foreach ($path in $python, (Join-Path $python 'python.exe'), $py, $Nssm, (Join-Path $server 'deskcaption_server\cli.py')) {
  if (Test-OthersCanChange $path) {
    throw (T ("Every user of this PC can change $path, and the service would run it with full rights. Take away their write access, or for " +
              'Python: install it below C:\Program Files, delete server\.venv and run scripts\install_server.ps1 again.') `
             ("이 PC의 모든 사용자가 $path 을(를) 바꿀 수 있는데, 서비스는 이것을 최고 권한으로 실행합니다. 다른 사용자의 쓰기 권한을 없애십시오. " +
              'Python이라면 C:\Program Files 아래에 설치하고 server\.venv 폴더를 지운 뒤 scripts\install_server.ps1을 다시 실행하십시오.'))
  }
}

$service = Get-CimInstance Win32_Service -Filter "Name='$Name'"
if (-not $service) { & $Nssm install $Name $py }
elseif ($service.PathName.Trim('"') -ne $Nssm) {   # an nssm.exe in another place, which this script does not protect
  $changed = Invoke-CimMethod -InputObject $service -MethodName Change -Arguments @{ PathName = "`"$Nssm`"" }
  if ($changed.ReturnValue) { throw (T "could not change the program of the service (code $($changed.ReturnValue))" "서비스의 프로그램을 바꾸지 못했습니다(코드 $($changed.ReturnValue))") }
}
& $Nssm set $Name Application $py
& $Nssm set $Name AppParameters '-I -X utf8 -m deskcaption_server run'
& $Nssm set $Name AppDirectory $server
& $Nssm set $Name AppEnvironmentExtra "DESKCAPTION_CONFIG=$config"
& $Nssm set $Name DisplayName 'DeskCaption server'
& $Nssm set $Name Description "Live captions and translation for the DeskCaption app (port $port)"
& $Nssm set $Name AppStdout (Join-Path $logs 'service.out.log')
& $Nssm set $Name AppStderr (Join-Path $logs 'service.err.log')
& $Nssm set $Name AppRotateFiles 1
& $Nssm set $Name AppRotateBytes 10485760
& $Nssm set $Name AppStopMethodConsole 15000   # time to say goodbye to the apps and to stop llama-server
& $Nssm set $Name AppExit Default Restart
& $Nssm set $Name AppRestartDelay 5000
& $Nssm set $Name Start SERVICE_AUTO_START

$rule = "DeskCaption $port"
$kinds = $FirewallProfile -split ','   # powershell -File hands "Domain,Private" over as one text
if (-not (Get-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue)) {
  New-NetFirewallRule -DisplayName $rule -Direction Inbound -Action Allow -Protocol TCP -LocalPort $port -Profile $kinds | Out-Null
} elseif ($PSBoundParameters.ContainsKey('FirewallProfile')) { Set-NetFirewallRule -DisplayName $rule -Profile $kinds }
Restart-Service $Name   # starts it if it was not running
& $Nssm status $Name
Write-Host (T "The server now starts with Windows. Check it with: server\.venv\Scripts\deskcaption-server.exe doctor" `
              "이제 Windows와 함께 서버가 시작됩니다. 점검 명령: server\.venv\Scripts\deskcaption-server.exe doctor")
