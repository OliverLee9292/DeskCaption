<#
Installs the team server into server\.venv and starts its setup. No administrator rights needed. Re-running is safe.

  .\scripts\install_server.ps1                              # asks for the address and the language
  .\scripts\install_server.ps1 --host 192.168.0.10 --yes    # everything after the options below goes to: deskcaption-server setup
  .\scripts\install_server.ps1 -Processor                   # no NVIDIA card: skips NVIDIA's library
  .\scripts\install_server.ps1 -Packages E:\packages --from E:\models   # no internet, see docs\en\server.md
#>
[CmdletBinding(PositionalBinding = $false)]
param([string]$Python, [switch]$Processor, [string]$Packages,
      [Parameter(ValueFromRemainingArguments)][string[]]$Setup = @())
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'language.ps1')
$server = Join-Path (Split-Path $PSScriptRoot -Parent) 'server'
$py = Join-Path $server '.venv\Scripts\python.exe'

function Invoke-Checked([string]$Program, [string[]]$Arguments) {
  & $Program @Arguments
  if ($LASTEXITCODE) { throw (T "this did not work: $Program $Arguments" "실행하지 못했습니다: $Program $Arguments") }
}

# The command of a Python this server runs with. "python" alone is not enough: Windows has a program of that name that opens the Store.
function Find-Python {
  $candidates = if ($Python) { , @($Python) } else { @('py', '-3.13'), @('py', '-3.12'), @('py', '-3.11'), @('python') }
  foreach ($c in $candidates) {
    if (-not (Get-Command $c[0] -CommandType Application -ErrorAction SilentlyContinue)) { continue }
    $check = 'import sys; print(sys.executable if (3, 11) <= sys.version_info[:2] <= (3, 13) and sys.maxsize > 2**32 else "")'
    $rest = @($c | Select-Object -Skip 1) + '-c' + $check.Replace('"', '\"')
    $ErrorActionPreference = 'Continue'   # Windows PowerShell takes a message of the program for an error
    $found = & $c[0] @rest 2>$null | Select-Object -Last 1
    $ErrorActionPreference = 'Stop'
    if ($LASTEXITCODE -eq 0 -and $found) { return $found }
  }
  throw (T ("Python 3.11, 3.12 or 3.13 (64-bit) is needed. To install it:`n  winget install Python.Python.3.13`n" +
            "or from https://www.python.org/downloads/windows, then run this again. If it is in a special place: -Python C:\folder\python.exe") `
           ("Python 3.11, 3.12, 3.13 중 하나(64비트)가 필요합니다. 설치 명령:`n  winget install Python.Python.3.13`n" +
            "또는 https://www.python.org/downloads/windows 에서 받아 설치한 뒤 다시 실행하십시오. 다른 위치에 있다면: -Python C:\folder\python.exe"))
}

if (-not (Test-Path $py)) {
  Invoke-Checked (Find-Python) @('-m', 'venv', (Join-Path $server '.venv'))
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
exit $LASTEXITCODE
