@echo off
rem Makes the server start with Windows and opens its port in the firewall. Windows asks for administrator rights.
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
