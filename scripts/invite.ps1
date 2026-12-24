<#
Invites people to use this server. For every name it makes a folder with the app and an invite in clients\, and shows it in the Explorer.
Double-click invite.cmd, or name them: .\invite.cmd Anna "Kim Minsu"
#>
[CmdletBinding(PositionalBinding = $false)]
param([Parameter(ValueFromRemainingArguments)][string[]]$Name = @())
$ErrorActionPreference = 'Stop'
trap { Write-Host $_.Exception.Message -ForegroundColor Red; exit 1 }   # the sentence only, without the place in this script
. (Join-Path $PSScriptRoot 'language.ps1')
$root = Split-Path $PSScriptRoot -Parent
$command = Join-Path $root 'server\.venv\Scripts\deskcaption-server.exe'
if (-not (Test-Path $command) -or -not (Test-Path (Join-Path $root 'server\config.json'))) {
  Write-Host (T 'The server is not set up yet. Open install.cmd first.' '서버가 아직 설치되지 않았습니다. install.cmd를 먼저 실행하십시오.')
  exit 1
}

function New-Invite([string]$For) {
  $folder = Join-Path $root ('clients\' + ($For -replace '[\\/:*?<>|\x00-\x1f]', '_').TrimEnd('.', ' '))
  if (Test-Path (Join-Path $folder 'DeskCaption.invite')) {
    Write-Host (T "There already is a folder for $For. Type another name, for example $For 2." "이미 만든 이름입니다. 다른 이름을 적으십시오. 예: $For 2") -ForegroundColor Yellow
    if (-not $asked) { $script:code = 1 }
    return
  }
  & $command make-client $folder "--name=$For" | Out-Host
  if ($LASTEXITCODE) { $script:code = 1; return }   # it has said why
  Write-Host (T "Hand over a copy of the whole folder. $For opens DeskCaption.exe in it and clicks Connect. If you send it as a ZIP file, it has to be extracted first." `
                "폴더를 통째로 복사해 전달하십시오. 받은 사람은 폴더의 DeskCaption.exe를 열고 [연결]을 누르면 됩니다. ZIP으로 보냈다면 압축을 먼저 풀어야 합니다.")
  if ($asked) { Start-Process "$env:SystemRoot\explorer.exe" "/select,`"$folder`"" -ErrorAction SilentlyContinue }
}

$code = 0
$ask = T 'Who is the invite for? Type a name, or only Enter to finish' '누구에게 줄 초대입니까? 이름을 적으십시오. 끝내려면 Enter만 누르십시오'
$asked = -not $Name -and -not [Console]::IsInputRedirected
$names = { if ($Name) { $Name } else { while ($one = "$(Read-Host $ask)".Trim()) { $one } } }
& $names | ForEach-Object { New-Invite $_.Replace('"', '').Trim() }
exit $code
