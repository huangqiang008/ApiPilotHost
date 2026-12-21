@echo off
setlocal
set "ps=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
if /i "%~1"=="-WhatIf" goto preflight
"%ps%" -NoProfile -File "%~dp0Install-TestPilotService.ps1" -Interactive
set "result=%errorlevel%"
if not "%result%"=="0" echo TestPilot installation failed. See the error above.
pause
exit /b %result%

:preflight
"%ps%" -NoProfile -File "%~dp0Install-TestPilotService.ps1" -WhatIf
exit /b %errorlevel%
