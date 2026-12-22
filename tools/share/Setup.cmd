@echo off
setlocal
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -STA -ExecutionPolicy Bypass -File "%~dp0Setup.ps1" %*
set "setup_result=%ERRORLEVEL%"
pause
exit /b %setup_result%
