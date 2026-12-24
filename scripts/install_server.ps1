<#
Installs the team server into server\.venv, starts its setup, and offers to start it with Windows. Installs Python if it is missing and you
agree. No administrator rights needed. Re-running is safe.

  .\scripts\install_server.ps1                              # asks for the address and the language
  .\scripts\install_server.ps1 --host 192.168.0.10 --yes    # everything after the options below goes to: deskcaption-server setup
  .\scripts\install_server.ps1 -Processor                   # no NVIDIA card: skips NVIDIA's library
  .\scripts\install_server.ps1 -Packages E:\packages --from E:\models   # no internet, see docs\en\server.md
#>
[CmdletBinding(PositionalBinding = $false)]
param([string]$Python, [switch]$Processor, [string]$Packages,
      [Parameter(ValueFromRemainingArguments)][string[]]$Setup = @())
$ErrorActionPreference = 'Stop'
trap { Write-Host $_.Exception.Message -ForegroundColor Red; exit 1 }   # the sentence only, without the place in this script
. (Join-Path $PSScriptRoot 'language.ps1')
$server = Join-Path (Split-Path $PSScriptRoot -Parent) 'server'
$py = Join-Path $server '.venv\Scripts\python.exe'

function Invoke-Checked([string]$Program, [string[]]$Arguments) {
  & $Program @Arguments
  if ($LASTEXITCODE) { throw (T "this did not work: $Program $Arguments" "실행하지 못했습니다: $Program $Arguments") }
}

$inside = Join-Path (Split-Path $PSScriptRoot -Parent) 'DeskCaption-Server'
if (Test-Path (Join-Path $inside 'install.cmd')) {
  throw (T "There is another download inside this folder: $inside. To update, copy everything in it into this folder, delete it there, and open install.cmd again." `
           "이 폴더 안에 새로 받은 파일이 폴더째 들어 있습니다: $inside. 업데이트하려면 그 안의 파일을 모두 이 폴더로 옮겨 덮어쓰고, 빈 폴더를 지운 뒤 install.cmd를 다시 여십시오.")
}

$quiet = [Console]::IsInputRedirected -or $Setup -contains '--yes'   # nobody to ask

function Test-Yes([string]$Question) { "$(Read-Host $Question)".Trim() -notin 'n', 'no', 'ㅜ', '아니오', '아니요' }   # ㅜ is the n key of a Korean keyboard

# The command of a Python this server runs with. "python" alone is not enough: Windows has a program of that name that opens the Store.
# The full places are for one that was installed just now: this window does not have its folder in PATH yet.
function Find-Python {
  $places = foreach ($v in '313', '312', '311') { foreach ($base in "$env:LOCALAPPDATA\Programs\Python", $env:ProgramFiles) { , @("$base\Python$v\python.exe") } }
  $candidates = if ($Python) { , @($Python) } else { @('py', '-3.13'), @('py', '-3.12'), @('py', '-3.11'), @('python') + $places }
  foreach ($c in $candidates) {
    if (-not (Get-Command $c[0] -CommandType Application -ErrorAction SilentlyContinue)) { continue }
    $check = 'import sys; print(sys.executable if (3, 11) <= sys.version_info[:2] <= (3, 13) and sys.maxsize > 2**32 else "")'
    $rest = @($c | Select-Object -Skip 1) + '-c' + $check.Replace('"', '\"')
    $ErrorActionPreference = 'Continue'   # Windows PowerShell takes a message of the program for an error
    $found = & $c[0] @rest 2>$null | Select-Object -Last 1
    $ErrorActionPreference = 'Stop'
    if ($LASTEXITCODE -eq 0 -and $found) { return $found }
  }
}

function Install-Python {
  $question = T 'The server needs Python, which this PC does not have. Install Python 3.13 now, for your account? [Y/n]' `
                '서버에는 Python이 필요한데 이 PC에 없습니다. 지금 내 계정에 Python 3.13을 설치할까요? [Y/n]'
  $can = -not $Python -and -not $Packages -and (Get-Command winget -CommandType Application -ErrorAction SilentlyContinue)
  if ($can -and ($Setup -contains '--yes' -or (-not $quiet -and (Test-Yes $question)))) {
    & winget install --exact --id Python.Python.3.13 --source winget --scope user --silent --accept-package-agreements --accept-source-agreements | Out-Host
    if ($found = Find-Python) { return $found }
  }
  throw (T ("Python 3.11, 3.12 or 3.13 (64-bit) is needed. To install it:`n  winget install Python.Python.3.13`n" +
            "or from https://www.python.org/downloads/windows, then run this again. If it is in a special place: -Python C:\folder\python.exe") `
           ("Python 3.11, 3.12, 3.13 중 하나(64비트)가 필요합니다. 설치 명령:`n  winget install Python.Python.3.13`n" +
            "또는 https://www.python.org/downloads/windows 에서 받아 설치한 뒤 다시 실행하십시오. 다른 위치에 있다면: -Python C:\folder\python.exe"))
}

if (-not (Test-Path $py)) {
  $found = Find-Python
  if (-not $found) { $found = Install-Python }
  Invoke-Checked $found @('-m', 'venv', (Join-Path $server '.venv'))
}
Write-Host (T 'Installing the Python packages. This takes some minutes.' 'Python 패키지를 설치합니다. 몇 분 걸립니다.')
if ($Packages) { $env:PIP_NO_INDEX = '1'; $env:PIP_FIND_LINKS = (Resolve-Path $Packages).Path }
# the pip that comes with older Pythons does not use the certificates of Windows, which company networks need, unless told to
Invoke-Checked $py @('-m', 'pip', '--use-feature=truststore', 'install', '--quiet', '--require-hashes', '-r', (Join-Path $server 'requirements-setup.txt'))
$files = @('-r', (Join-Path $server 'requirements.txt'))
if (-not $Processor) { $files += @('-r', (Join-Path $server 'requirements-nvidia.txt')) }
Invoke-Checked $py (@('-m', 'pip', 'install', '--quiet', '--require-hashes') + $files)
$env:PYTHONWARNINGS = 'ignore'   # a note for Python developers that would only worry the administrator
Invoke-Checked $py @('-m', 'pip', 'install', '--quiet', '--no-deps', '--no-build-isolation', '--editable', $server)
$env:PYTHONWARNINGS = $null
if ($Processor) { $Setup += '--processor' }
& (Join-Path $server '.venv\Scripts\deskcaption-server.exe') setup @Setup
$code = $LASTEXITCODE
$service = Join-Path (Split-Path $server -Parent) 'install-service.cmd'   # in the download, not among the source code
if ($code -eq 0 -and -not $quiet -and (Test-Path $service) -and -not ($Setup -match '^(-h|--help)$')) {
  Write-Host ''
  if (Test-Yes (T 'Start the server with Windows from now on, and open its port in the firewall? Windows asks for permission. [Y/n]' `
                  '이제부터 Windows와 함께 서버를 시작하고 방화벽에서 포트를 열까요? Windows가 권한을 묻습니다. [Y/n]')) { & $service }
}
exit $code
