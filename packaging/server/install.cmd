@echo off
setlocal
rem Installs the DeskCaption server, or updates it. Double-click it, or give it options: install.cmd --host 192.168.0.10 --yes
rem Started from PowerShell 7, Windows PowerShell would look for its commands in the folders of the other one and miss some.
set "PSModulePath="
if not exist "%~dp0scripts\install_server.ps1" goto packed
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\install_server.ps1" %*
set "code=%errorlevel%"
if not defined DESKCAPTION_NO_PAUSE pause
exit /b %code%

:packed
rem Opened inside the ZIP file: Windows has unpacked this one file only.
chcp 65001 >nul
echo Extract the whole ZIP file first: right-click it, choose Extract All, and open install.cmd in the extracted folder.
echo ZIP 파일의 압축을 먼저 푸세요. 오른쪽 클릭 후 [압축 풀기]를 고르고, 풀린 폴더에서 install.cmd 파일을 여세요.
if not defined DESKCAPTION_NO_PAUSE pause
exit /b 1
