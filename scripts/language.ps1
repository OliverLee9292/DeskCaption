# T 'English' '한국어': the text in the language of the server's commands, chosen as in server\deskcaption_server\messages.py:
# DESKCAPTION_LANG, else the edition of this download, else the language of Windows.
$edition = Join-Path (Split-Path $PSScriptRoot -Parent) 'server\edition.txt'
$korean = 'ko' -eq (@($env:DESKCAPTION_LANG, $(if (Test-Path $edition) { (Get-Content $edition -Raw).Trim() }), (Get-UICulture).TwoLetterISOLanguageName) |
    Where-Object { $_ -match '^(en|ko)' } | Select-Object -First 1 | ForEach-Object { $_.Substring(0, 2) })

function T([string]$English, [string]$Korean) { if ($script:korean) { $Korean } else { $English } }
