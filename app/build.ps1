<#
.SYNOPSIS
Builds DeskCaption.exe into artifacts\.

.DESCRIPTION
Uses tools\dotnet (put there by scripts\setup_dev.ps1) if it is there, else the dotnet on PATH. Needs the .NET 10 SDK, 10.0.400 or later.
Works in Windows PowerShell 5.1 and in PowerShell 7.

.PARAMETER Version
Version of the build, three numbers. Without it, the one in app\Directory.Build.props.

.PARAMETER Repository
owner/name on GitHub whose releases the app offers as updates. Without it, the app never looks for updates on GitHub.

.PARAMETER Language
en or ko: builds the download of that language, DeskCaption-Personal-<language>.exe. It begins in this language and updates itself with the
file of the same name; both languages are in every build. Without it, the app begins in the language of Windows.

.PARAMETER Test
Also builds and runs the tests. Results and coverage go to artifacts\tests; below 90 % of the lines of the core the build fails. The tests of the windows start the app with
folders of its own; where there is a desktop, its windows appear for some seconds.

.EXAMPLE
.\app\build.ps1 -Test

.EXAMPLE
.\app\build.ps1 -Version 2.0.1 -Repository someone/deskcaption
#>
[CmdletBinding()]
param(
    [ValidatePattern('^\d{1,5}\.\d{1,5}\.\d{1,5}$')][string]$Version,
    [ValidatePattern('^[A-Za-z0-9-]+/[A-Za-z0-9._-]+$')][string]$Repository,
    [ValidateSet('', 'en', 'ko')][string]$Language = '',
    [switch]$Test
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root 'artifacts'

$dotnet = Join-Path $root 'tools\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) {
    $found = Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $found) { throw 'No .NET SDK found. Run scripts\setup_dev.ps1, or install the .NET 10 SDK.' }
    $dotnet = $found.Source
}
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:TESTINGPLATFORM_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

function Invoke-Build([string]$Project, [string]$Configuration) {
    # locked: only the packages in packages.lock.json, with the hashes noted there
    $options = @('-c', $Configuration, '-v', 'minimal', '-p:RestoreLockedMode=true')
    if ($Version) { $options += "-p:Version=$Version" }
    if ($Repository) { $options += "-p:UpdateRepository=$Repository" }
    if ($Language) { $options += "-p:Edition=$Language" }
    & $dotnet build (Join-Path $PSScriptRoot $Project) @options
    if ($LASTEXITCODE -ne 0) { throw "The build of $Project failed." }
}

New-Item -ItemType Directory -Force $out | Out-Null
Invoke-Build 'src\DeskCaption\DeskCaption.csproj' Release
$exe = Join-Path $out $(if ($Language) { "DeskCaption-Personal-$Language.exe" } else { 'DeskCaption.exe' })
Copy-Item (Join-Path $PSScriptRoot 'src\DeskCaption\bin\Release\net48\DeskCaption.exe') $exe -Force

if ($Test) {
    # Debug: coverage needs the symbols that release builds leave out
    Invoke-Build 'tests\DeskCaption.Core.Tests\DeskCaption.Core.Tests.csproj' Debug
    $results = Join-Path $out 'tests'
    if (Test-Path $results) { Remove-Item $results -Recurse -Force }
    # The voice detector is left out of the coverage: counting its inner loops makes it slower than real time.
    & (Join-Path $PSScriptRoot 'tests\DeskCaption.Core.Tests\bin\Debug\net48\DeskCaption.Core.Tests.exe') `
        --coverlet --coverlet-output-format cobertura --coverlet-include '[DeskCaption*]*' `
        --coverlet-exclude '[DeskCaption.Core]DeskCaption.Audio.SileroVad*' `
        --timeout 10m --report-xunit-junit --report-xunit-junit-filename core-tests.xml --results-directory $results
    if ($LASTEXITCODE -ne 0) { throw "Core tests failed; see $results" }
    $report = Get-ChildItem $results -Recurse -Filter '*cobertura*.xml' | Select-Object -First 1
    $core = ([xml](Get-Content $report.FullName -Raw)).coverage.packages.package | Where-Object name -EQ 'DeskCaption.Core'
    $covered = [math]::Round(100 * [double]$core.'line-rate', 1)
    "Coverage of the core: $covered % of the lines"
    if ($covered -lt 90) { throw 'The tests cover too little of the core.' }

    # Release: these start the same program that users get
    Invoke-Build 'tests\DeskCaption.UI.Tests\DeskCaption.UI.Tests.csproj' Release
    & (Join-Path $PSScriptRoot 'tests\DeskCaption.UI.Tests\bin\Release\net48\DeskCaption.UI.Tests.exe') `
        --timeout 10m --report-xunit-junit --report-xunit-junit-filename ui-tests.xml --results-directory $results
    if ($LASTEXITCODE -ne 0) { throw "UI tests failed; see $results" }
}

$file = Get-Item $exe
'{0}  version {1}  {2:N0} bytes' -f $file.FullName, $file.VersionInfo.FileVersion, $file.Length
"SHA-256 $((Get-FileHash $exe -Algorithm SHA256).Hash.ToLowerInvariant())"
