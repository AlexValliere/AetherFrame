@echo off
rem Builds AetherFrame.exe and the engine component. AetherFrame must be closed.
if not "%~1"=="" echo Builds AetherFrame.exe and the engine component. AetherFrame must be closed. It takes no options.& exit /b 1
cd /d "%~dp0"
cmd /c engine\build.cmd || exit /b 1
cd /d "%~dp0"
dotnet publish app -c Release -o build\app --nologo -v q || exit /b 1
copy /y build\app\AetherFrame.exe . >nul
