<#
.SYNOPSIS
Builds the four downloads of a release into artifacts\release, with their SHA-256 values in SHA256SUMS.txt.

.DESCRIPTION
  DeskCaption-Personal-en.exe   the app for one PC, English
  DeskCaption-Personal-ko.exe   the app for one PC, Korean
  DeskCaption-Server-en.zip     the server for a team, with the English app in it
  DeskCaption-Server-ko.zip     the server for a team, with the Korean app in it

The same commit, built with the same SDK, gives the same bytes: files go into the archives in a fixed order and with a fixed date.

.PARAMETER Version
Three numbers. Without it, the version in app\Directory.Build.props.

.PARAMETER Repository
owner/name on GitHub whose releases the personal app offers as updates.

.EXAMPLE
.\scripts\package.ps1; .\scripts\test_package.ps1
#>
[CmdletBinding()]
param([string]$Version, [string]$Repository)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root 'artifacts\release'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory $out | Out-Null
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

# What the server download holds: its place in the archive, and the file. A list and not "everything but", so that no settings,
# invites or logs of the PC that builds can get in.
function Get-ServerFiles([string]$Language, [string]$App) {
    $files = [ordered]@{
        'DeskCaption.exe'          = $App
        'README.md'                = "packaging\server\README.$Language.md"
        'LICENSE'                  = 'LICENSE'
        'THIRD_PARTY_NOTICES.md'   = 'THIRD_PARTY_NOTICES.md'
        'install.cmd'              = 'packaging\server\install.cmd'
        'install-service.cmd'      = 'packaging\server\install-service.cmd'
        'invite.cmd'               = 'packaging\server\invite.cmd'
        'server/pyproject.toml'    = 'server\pyproject.toml'
        'server/requirements.txt'  = 'server\requirements.txt'
        'server/requirements-nvidia.txt' = 'server\requirements-nvidia.txt'
        'server/requirements-setup.txt' = 'server\requirements-setup.txt'
    }
    # the documents of both languages, because they link to each other
    $pages = 'COMMERCIAL.md', 'COMMERCIAL.ko.md', 'PRIVACY.md', 'PRIVACY.ko.md', 'SECURITY.md', 'CHANGELOG.md', 'docs/benchmarks.md', 'docs/protocol.md'
    foreach ($name in $pages) { $files[$name] = $name }
    foreach ($l in 'en', 'ko') { $files["docs/images/setup.$l.png"] = "docs\images\setup.$l.png" }
    foreach ($l in 'en', 'ko') { foreach ($f in Get-ChildItem (Join-Path $root "docs\$l") -Filter *.md) { $files["docs/$l/$($f.Name)"] = "docs\$l\$($f.Name)" } }
    foreach ($name in 'install_server.ps1', 'install_service.ps1', 'invite.ps1', 'language.ps1') { $files["scripts/$name"] = "scripts\$name" }
    foreach ($f in Get-ChildItem (Join-Path $root 'server\deskcaption_server') -Filter *.py) { $files["server/deskcaption_server/$($f.Name)"] = $f.FullName }
    foreach ($f in Get-ChildItem (Join-Path $root 'server\deskcaption_server\assets') -File) { $files["server/deskcaption_server/assets/$($f.Name)"] = $f.FullName }
    $files
}

function Add-Entry($Archive, [string]$Name, [byte[]]$Content) {
    $entry = $Archive.CreateEntry("DeskCaption-Server/$Name", [IO.Compression.CompressionLevel]::Optimal)
    $entry.LastWriteTime = [DateTimeOffset]::new(2026, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
    $stream = $entry.Open()
    try { $stream.Write($Content, 0, $Content.Length) } finally { $stream.Dispose() }
}

foreach ($language in 'en', 'ko') {
    $build = @{ Language = $language }
    if ($Version) { $build.Version = $Version }
    if ($Repository) { $build.Repository = $Repository }
    & (Join-Path $root 'app\build.ps1') @build | Out-Host
    $app = Join-Path $out "DeskCaption-Personal-$language.exe"
    Copy-Item (Join-Path $root "artifacts\DeskCaption-Personal-$language.exe") $app

    $zip = [IO.Compression.ZipFile]::Open((Join-Path $out "DeskCaption-Server-$language.zip"), 'Create')
    try {
        $files = Get-ServerFiles $language $app
        foreach ($name in ($files.Keys | Sort-Object { $_ } -Culture '')) {
            $path = if ([IO.Path]::IsPathRooted($files[$name])) { $files[$name] } else { Join-Path $root $files[$name] }
            Add-Entry $zip $name ([IO.File]::ReadAllBytes($path))
        }
        Add-Entry $zip 'server/edition.txt' ([Text.Encoding]::ASCII.GetBytes("$language`n"))
    }
    finally { $zip.Dispose() }
}

$sums = foreach ($f in Get-ChildItem $out -File | Sort-Object Name) { "$((Get-FileHash $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($f.Name)" }
[IO.File]::WriteAllText((Join-Path $out 'SHA256SUMS.txt'), ($sums -join "`n") + "`n") # the form that sha256sum -c reads
Get-ChildItem $out -File | ForEach-Object { '{0,12:N0}  {1}' -f $_.Length, $_.Name }
