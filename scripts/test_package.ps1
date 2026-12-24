<#
.SYNOPSIS
Unpacks the four downloads of artifacts\release the way a user does, and tries them.

.DESCRIPTION
Checks the hashes, the files in each server download, the links in its documents and the language of each edition. Draws every window of both
apps. Installs both servers with install.cmd into folders with spaces and Korean letters. With -Models or -Download it also sets a server up,
starts it, connects simulated PCs and checks that text and translation come back.

Everything happens in a temporary folder. An installed app or server is not touched.

.PARAMETER Models
Folder with the model files (Whisper small and Hy-MT3 1.8B, and llama.cpp), for the full test without downloads.

.PARAMETER Download
The full test with the real downloads, about 2 GB.

.PARAMETER Port
Port of the server under test.

.PARAMETER Service
After the full test, also registers that server as a Windows service, uses it and removes it. Needs administrator rights.

.EXAMPLE
.\scripts\package.ps1; .\scripts\test_package.ps1
#>
[CmdletBinding()]
param([string]$Models, [switch]$Download, [int]$Port = 18991, [switch]$Service)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$release = Join-Path $root 'artifacts\release'
$latin = [Text.Encoding]::GetEncoding(28591)
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Assert([bool]$Condition, [string]$What) {
    if (-not $Condition) { throw "FAILED: $What" }
    "ok    $What"
}

# ---------------- the files ----------------
$names = 'DeskCaption-Personal-en.exe', 'DeskCaption-Personal-ko.exe', 'DeskCaption-Server-en.zip', 'DeskCaption-Server-ko.zip'
$sums = Get-Content (Join-Path $release 'SHA256SUMS.txt')
Assert (($sums | ForEach-Object { ($_ -split '\s+')[1] }) -join ' ' -eq ($names -join ' ')) 'SHA256SUMS.txt names the four downloads'
foreach ($line in $sums) {
    $hash, $name = $line -split '\s+'
    Assert ((Get-FileHash (Join-Path $release $name)).Hash -eq $hash) "$name has the SHA-256 of the list"
}

$folder = Join-Path ([IO.Path]::GetTempPath()) ('DeskCaption 시험 ' + [guid]::NewGuid().ToString('N').Substring(0, 6))
New-Item -ItemType Directory $folder | Out-Null
$noPause = $env:DESKCAPTION_NO_PAUSE
$running = @()
try {
    $env:DESKCAPTION_NO_PAUSE = '1'
    $installs = @{}
    foreach ($language in 'en', 'ko') {
        # ---------------- the app ----------------
        $app = Join-Path $release "DeskCaption-Personal-$language.exe"
        $marker = 'Edition' + [char]2 + $language # as the compiler stores it
        Assert $latin.GetString([IO.File]::ReadAllBytes($app)).Contains($marker) "$language app: begins in its language"
        $global:LASTEXITCODE = 0
        & (Join-Path $PSScriptRoot 'app_selftest.ps1') -Exe $app -Language $language -Out (Join-Path $root 'artifacts\selftest') | Out-Null
        Assert ($LASTEXITCODE -in $null, 0) "$language app: all windows can be drawn"

        # ---------------- the server's archive ----------------
        $place = Join-Path $folder $language
        [IO.Compression.ZipFile]::ExtractToDirectory((Join-Path $release "DeskCaption-Server-$language.zip"), $place)
        Assert (@(Get-ChildItem $place).Count -eq 1) "$language server: one folder in the archive"
        $server = Join-Path $place 'DeskCaption-Server'
        $files = Get-ChildItem $server -Recurse -File | ForEach-Object { $_.FullName.Substring($server.Length + 1) }
        $strange = $files | Where-Object { $_ -match 'config\.json|\\(certs|data|logs|tests|local|\.venv)\\|^clients\\|\.(key|crt|pem|invite|log)$' }
        Assert (-not $strange) "$language server: no settings, keys or logs in it ($(@($files).Count) files) $strange"
        Assert ((Get-FileHash (Join-Path $server 'DeskCaption.exe')).Hash -eq (Get-FileHash $app).Hash) "$language server: holds the app of the same language"
        $broken = foreach ($page in Get-ChildItem $server -Recurse -Filter *.md) {
            foreach ($m in [regex]::Matches([IO.File]::ReadAllText($page.FullName), '\]\(([^)#:\s]+)(#[^)\s]*)?\)')) {
                $target = $m.Groups[1].Value
                if ($target -match '(releases|issues|security)(/|$)' -and $target -match '^\.\./') { continue } # pages of GitHub
                if (-not (Test-Path (Join-Path $page.DirectoryName $target))) { "$($page.Name): $target" }
            }
        }
        Assert (-not $broken) "$language server: every link in its documents leads somewhere $($broken -join ', ')"

        # opened inside the ZIP file: Windows then unpacks this one file only
        $alone = Join-Path $folder "$language alone"
        New-Item -ItemType Directory $alone | Out-Null
        foreach ($name in 'install.cmd', 'install-service.cmd', 'invite.cmd') {
            Copy-Item (Join-Path $server $name) $alone
            $said = (& (Join-Path $alone $name)) -join ' '
            Assert ($LASTEXITCODE -eq 1 -and $said -match 'ZIP') "$language server: $name alone says that the ZIP file has to be extracted"
        }

        # an update extracted into the server's folder, one level too deep: the old version must not run as if it were the new one
        $nested = Join-Path $server 'DeskCaption-Server'
        New-Item -ItemType Directory $nested | Out-Null
        Copy-Item (Join-Path $server 'install.cmd') $nested
        $said = (& (Join-Path $server 'install.cmd') 6>&1) -join ' '
        Assert ($LASTEXITCODE -eq 1 -and $said -match 'DeskCaption-Server') "$language server: an update in a folder too deep is noticed"
        Remove-Item $nested -Recurse

        # both at the same time: most of it is waiting for pip
        $log = Join-Path $folder "$language.log"
        $installs[$language] = @{ Server = $server; Log = $log; Process = Start-Process cmd -PassThru -WindowStyle Hidden `
                -ArgumentList '/d', '/c', "`"`"$server\install.cmd`" -Processor --help > `"$log`" 2>&1`"" }
        $null = $installs[$language].Process.Handle
        $running += $installs[$language].Process
    }

    # ---------------- installing ----------------
    $expected = @{ en = 'ask nothing'; ko = '주소' }
    foreach ($language in 'en', 'ko') {
        $i = $installs[$language]
        if (-not $i.Process.WaitForExit(15 * 60000)) { throw "FAILED: install.cmd ($language) did not finish" }
        $said = [IO.File]::ReadAllText($i.Log)
        if ($i.Process.ExitCode) { $said }
        Assert ($i.Process.ExitCode -eq 0) "$language server: install.cmd installs the packages"
        $command = Join-Path $i.Server 'server\.venv\Scripts\deskcaption-server.exe'
        $env:PYTHONUTF8 = '1'
        $before = [Console]::OutputEncoding
        [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
        $help = (& $command setup --help) -join "`n"
        [Console]::OutputEncoding = $before
        Assert ($help.Contains($expected[$language])) "$language server: speaks its language"
    }

    # ---------------- a whole server ----------------
    if ($Models -or $Download) {
        $i = $installs['ko']
        $command = Join-Path $i.Server 'server\.venv\Scripts\deskcaption-server.exe'
        $options = @('--processor', '--host', '127.0.0.1', '--port', $Port, '--language', 'ko', '--yes')
        if ($Models) { $options += '--from', (Resolve-Path $Models).ProviderPath }
        $log = Join-Path $folder 'setup.log'
        $ErrorActionPreference = 'Continue' # what a program writes to its error output is no error for Windows PowerShell
        & $command setup @options *> $log
        $code = $LASTEXITCODE
        $ErrorActionPreference = 'Stop'
        if ($code) { Get-Content $log -Encoding utf8 }
        Assert ($code -eq 0) 'setup gets the models, recognizes and translates a sentence'

        $serving = Start-Process $command -ArgumentList 'run' -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $folder 'run.log') `
            -RedirectStandardError (Join-Path $folder 'run.err.log')
        $running += $serving
        $python = Join-Path $i.Server 'server\.venv\Scripts\python.exe'
        $until = (Get-Date).AddMinutes(3)
        do {
            Start-Sleep 2
            & $command doctor --no-models *> (Join-Path $folder 'doctor.log')
        } until ($LASTEXITCODE -eq 0 -or (Get-Date) -gt $until -or $serving.HasExited)
        Assert ($LASTEXITCODE -eq 0) 'doctor finds no problem while the server runs'

        $client = Join-Path $i.Server 'clients\김대리 A_B'
        & (Join-Path $i.Server 'invite.cmd') '김대리 A/B' | Out-Null
        Assert ($LASTEXITCODE -eq 0) 'invite.cmd invites somebody'
        Assert ((Test-Path (Join-Path $client 'DeskCaption.exe')) -and (Test-Path (Join-Path $client 'DeskCaption.invite'))) 'and makes a folder with the app and the invite'
        & (Join-Path $i.Server 'invite.cmd') '김대리 A/B' | Out-Null
        Assert ($LASTEXITCODE -eq 1) 'invite.cmd does not take a name twice'
        $code = [IO.File]::ReadAllText((Join-Path $client 'DeskCaption.invite')).Trim()
        $sound = Get-ChildItem (Join-Path $i.Server 'server\deskcaption_server\assets') -Filter *.wav | Select-Object -First 1
        & $python (Join-Path $PSScriptRoot 'loadtest.py') 2 20 $sound.FullName --invite $code --patience 180 | Tee-Object (Join-Path $folder 'load.log')
        Assert ($LASTEXITCODE -eq 0) 'two simulated PCs get captions and translations'

        if ($Service) {
            & taskkill /t /f /pid $serving.Id *> $null
            & (Join-Path $PSScriptRoot 'test_service.ps1') -Folder $i.Server -Invite $code
        }
    }
    'All downloads work.'
}
finally {
    $env:DESKCAPTION_NO_PAUSE = $noPause
    foreach ($p in $running) { if (-not $p.HasExited) { & taskkill /t /f /pid $p.Id *> $null } }
    Start-Sleep 1
    Remove-Item $folder -Recurse -Force -ErrorAction SilentlyContinue
}
