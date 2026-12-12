@echo off
setlocal
for %%I in ("%~dp0..") do set "REPO=%%~fI"
set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
for /f "usebackq tokens=*" %%I in (`"%VSWHERE%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VSROOT=%%I"
if not defined VSROOT exit /b 1
call "%VSROOT%\VC\Auxiliary\Build\vcvars64.bat"
if errorlevel 1 exit /b 1
if not exist "%REPO%\build\shell" mkdir "%REPO%\build\shell"
pushd "%REPO%\build\shell" || exit /b 1
cl /nologo /utf-8 /EHsc /std:c++17 /O2 /W4 /WX /MT /LD /DUNICODE /D_UNICODE "%REPO%\src\Arkvello.Shell\Menu.cpp" /link /OUT:Arkvello.Shell.dll /DEF:"%REPO%\src\Arkvello.Shell\Menu.def" ole32.lib shell32.lib user32.lib uuid.lib
if errorlevel 1 exit /b 1
cl /nologo /std:c++17 /EHsc /utf-8 /W4 /WX /wd4191 /MT /DUNICODE /D_UNICODE "%REPO%\tests\ShellChecks.cpp" /link ole32.lib shell32.lib user32.lib uuid.lib
set RESULT=%errorlevel%
popd
exit /b %RESULT%
