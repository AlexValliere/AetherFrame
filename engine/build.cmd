@echo off
rem Builds the engine component, and puts it into the benchmark copy if there is one here. The benchmark must be closed.
if not "%~1"=="" echo Builds the engine component, and puts it into the benchmark copy if there is one here. The benchmark must be closed. It takes no options.& exit /b 1
set "vs="
cd /d "%ProgramFiles(x86)%\Microsoft Visual Studio\Installer" 2>nul && for /f "usebackq delims=" %%i in (`.\vswhere.exe -latest -products * -version "[17.0,18.0)" -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "vs=%%i"
if not defined vs echo Install Visual Studio 2022, or its Build Tools, with "Desktop development with C++".& exit /b 1
call "%vs%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
cd /d "%~dp0"
if not exist ..\build\engine mkdir ..\build\engine
dxc /nologo /T cs_6_5 /E main /O3 /Vn g_rays /Fh ..\build\engine\rays.hlsl.h rays.hlsl || exit /b 1
dxc /nologo /T cs_6_5 /E light /O3 /Vn g_light /Fh ..\build\engine\light.hlsl.h light.hlsl || exit /b 1
dxc /nologo /T cs_6_5 /E sun /O3 /Vn g_sun /Fh ..\build\engine\sun.hlsl.h light.hlsl || exit /b 1
fxc /nologo /T vs_5_0 /E bindPosition /O3 /Vn g_bindPosition /Fh ..\build\engine\inspection.hlsl.h inspection.hlsl >nul || exit /b 1
fxc /nologo /T ps_5_0 /E keep /O3 /Vn g_skinKeep /Fh ..\build\engine\skin_keep.h skin_detail.hlsl >nul || exit /b 1
for /L %%i in (0,1,1) do fxc /nologo /T ps_5_0 /O3 /D FACE=%%i /Vn g_skinDetail%%i /Fh ..\build\engine\skin_detail%%i.h skin_detail.hlsl >nul || exit /b 1
type nul > ..\build\engine\hair.hlsl.h
for %%s in (cs:pose cs:bounds vs:mark vs:thread vs:under vs:whole gs:body gs:solid ps:shade ps:colour ps:below ps:dark ps:plain ps:before ps:blend ps:full) do for /f "tokens=1,2 delims=:" %%a in ("%%s") do (
  fxc /nologo /T %%a_5_0 /E %%b /O3 /Vn hair_%%b /Fh ..\build\engine\part.h hair.hlsl >nul || exit /b 1
  type ..\build\engine\part.h >> ..\build\engine\hair.hlsl.h
)
dxc /nologo /T cs_6_5 /E ground /O3 /Vn g_floor /Fh ..\build\engine\floor.hlsl.h light.hlsl || exit /b 1
type nul > ..\build\engine\photo.hlsl.h
for %%s in (cs:light cs:widest cs:lens cs:fewer cs:together cs:smaller cs:larger cs:held vs:whole ps:finish) do for /f "tokens=1,2 delims=:" %%a in ("%%s") do (
  fxc /nologo /T %%a_5_0 /E %%b /O3 /Vn photo_%%b /Fh ..\build\engine\part.h photo.hlsl >nul || exit /b 1
  type ..\build\engine\part.h >> ..\build\engine\photo.hlsl.h
)
type nul > ..\build\engine\ground.hlsl.h
for %%s in (cs:floor_ cs:mirror cs:joined cs:darker cs:sunny cs:around cs:lake vs:whole ps:stored ps:joining ps:shaded) do for /f "tokens=1,2 delims=:" %%a in ("%%s") do (
  fxc /nologo /T %%a_5_0 /E %%b /O3 /Vn ground_%%b /Fh ..\build\engine\part.h ground.hlsl >nul || exit /b 1
  type ..\build\engine\part.h >> ..\build\engine\ground.hlsl.h
)
rem /Brepro: the same source gives the same file, so a release can be compared with its source.
cl /nologo /Brepro /std:c++20 /O2 /W3 /wd4244 /wd4701 /wd4310 /EHsc /MT /LD /utf-8 /Iminhook\include /Fo..\build\engine\ aetherframe.cpp mirror.cpp inspection.cpp rays.cpp light.cpp scenery.cpp reflecting.cpp skin.cpp hair.cpp grow.cpp pose.cpp photo.cpp ground.cpp ^
  minhook\src\buffer.c minhook\src\hook.c minhook\src\trampoline.c minhook\src\hde\hde64.c ^
  /link /Brepro /DEF:dinput8.def /OUT:..\build\engine\dinput8.dll /IMPLIB:..\build\engine\dinput8.lib user32.lib shell32.lib || exit /b 1
if not exist ..\benchmark\game echo built& exit /b 0
if not exist ..\benchmark\game\skin.bin echo The benchmark copy has no skin.bin. tools\make_skin.py makes it, with a Python that has NumPy.& exit /b 1
copy /y ..\build\engine\dinput8.dll ..\benchmark\game\dinput8.dll >nul || exit /b 1
echo built
