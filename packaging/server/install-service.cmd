@echo off
setlocal
rem Makes the server start with Windows and opens its port in the firewall. Windows asks for administrator rights.
rem Started from PowerShell 7, Windows PowerShell would look for its commands in the folders of the other one and miss some.
set "PSModulePath="
if not exist "%~dp0scripts\install_service.ps1" goto packed
set "self=%~f0"
set options=%*
net session >nul 2>&1
if errorlevel 1 (
  rem cmd /s takes away the outer quotation marks only, so that the folder and the options may contain spaces
  powershell -NoProfile -Command "$q = [char]34; Start-Process -Verb RunAs -FilePath $env:ComSpec -ArgumentList ('/d /s /c ' + $q + $q + $env:self + $q + ' ' + $env:options + $q)"
  exit /b
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\install_service.ps1" %*
set "code=%errorlevel%"
if not defined DESKCAPTION_NO_PAUSE pause
exit /b %code%

:packed
rem Opened inside the ZIP file: Windows has unpacked this one file only.
chcp 65001 >nul
echo Extract the whole ZIP file first: right-click it, choose Extract All, and open install-service.cmd in the extracted folder.
echo ZIP 파일의 압축을 먼저 푸세요. 오른쪽 클릭 후 [압축 풀기]를 고르고, 풀린 폴더에서 install-service.cmd 파일을 여세요.
if not defined DESKCAPTION_NO_PAUSE pause
exit /b 1
