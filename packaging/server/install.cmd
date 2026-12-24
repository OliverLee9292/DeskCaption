@echo off
rem Installs the DeskCaption server, or updates it. Double-click it, or give it options: install.cmd --host 192.168.0.10 --yes
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\install_server.ps1" %*
set "code=%errorlevel%"
if not defined DESKCAPTION_NO_PAUSE pause
exit /b %code%
