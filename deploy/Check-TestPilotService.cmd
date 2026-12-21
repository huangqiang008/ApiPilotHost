@echo off
setlocal
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -File "%~dp0Check-TestPilotService.ps1"
set "result=%errorlevel%"
pause
exit /b %result%
