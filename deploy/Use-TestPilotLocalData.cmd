@echo off
setlocal
echo Switch the registered TestPilot service to "%~dp0data".
echo A running service will restart. Existing data files will not be overwritten.
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -File "%~dp0Install-TestPilotService.ps1" -Interactive -UseReleaseData
set "result=%errorlevel%"
pause
exit /b %result%
