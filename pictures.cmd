@echo off
rem Takes pictures of outfits without opening a window. Run it alone to see what it can do.
rem First waits for an update that is being put in place, and finishes one that was cut off at the very end.
rem All on one line, because an update replaces this file while it runs.
(for /l %%i in (1,1,30) do if exist "%~dp0.updating" (del "%~dp0.updating" >nul 2>nul & if exist "%~dp0.updating" ping -n 2 127.0.0.1 >nul)) & (if not exist "%~dp0AetherFrame.exe" if exist "%~dp0AetherFrame.exe.new" ren "%~dp0AetherFrame.exe.new" AetherFrame.exe) & "%~dp0AetherFrame.exe" pictures %* & call exit /b %%errorlevel%%
