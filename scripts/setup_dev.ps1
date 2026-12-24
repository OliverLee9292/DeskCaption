<#
Prepares a PC for work on the code, without administrator rights:
  1) .NET SDK 10 in tools\dotnet (builds the Windows app, which targets .NET Framework 4.8)
  2) server\.venv with the server, its tests and its checkers. No models: the tests need none.

  .\scripts\setup_dev.ps1                                          # with the Python of the command line
  .\scripts\setup_dev.ps1 -Python C:\Python313\python.exe           # or another one
#>
param([string]$Python = 'python')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$tools = Join-Path $root 'tools'
$server = Join-Path $root 'server'
New-Item -ItemType Directory -Force $tools | Out-Null
function Invoke-Checked { param([string]$Program, [string[]]$Arguments) & $Program @Arguments; if ($LASTEXITCODE) { throw "failed: $Program $Arguments" } }

$dotnet = Join-Path $tools 'dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) {
  $installer = Join-Path $tools 'dotnet-install.ps1'
  Invoke-WebRequest https://dot.net/v1/dotnet-install.ps1 -OutFile $installer -UseBasicParsing
  $signature = Get-AuthenticodeSignature $installer
  if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '\bO=Microsoft Corporation\b') { throw 'dotnet-install.ps1 is not signed by Microsoft' }
  'Downloading the .NET SDK, about 300 MB. Nothing is shown until it is here.'
  & $installer -Channel 10.0 -InstallDir (Join-Path $tools 'dotnet') -NoPath
}
& $dotnet --list-sdks
Push-Location $root   # the formatter of the C# code, in the version of .config\dotnet-tools.json
try { Invoke-Checked $dotnet @('tool', 'restore', '--configfile', 'app\nuget.config') } finally { Pop-Location }

'Installing the packages of the server and of its tests.'
$py = Join-Path $server '.venv\Scripts\python.exe'
if (-not (Test-Path $py)) { Invoke-Checked $Python @('-m', 'venv', (Join-Path $server '.venv')) }
Invoke-Checked $py @('-m', 'pip', '--use-feature=truststore', 'install', '--quiet', '--require-hashes', '-r', (Join-Path $server 'requirements-setup.txt'))
Invoke-Checked $py @('-m', 'pip', 'install', '--quiet', '--require-hashes', '-r', (Join-Path $server 'requirements-dev.txt'))
$env:PYTHONWARNINGS = 'ignore'   # setuptools announces a change of its editable installs
Invoke-Checked $py @('-m', 'pip', 'install', '--quiet', '--no-deps', '--no-build-isolation', '--editable', $server)
$env:PYTHONWARNINGS = $null
Push-Location $server
try { Invoke-Checked $py @('-m', 'pytest', '-q') } finally { Pop-Location }
