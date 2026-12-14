@echo off
rem Builds BedrockVoiceChat.Loader.dll with MSVC. Finds Visual Studio via vswhere.
rem Optional version argument, e.g.  build.bat 1.0.0-beta.5   (default 0.0.0-dev)
setlocal
set "VSTR=%~1"
if "%VSTR%"=="" set "VSTR=0.0.0-dev"
for /f "tokens=1-3 delims=.-+" %%a in ("%VSTR%") do (
    set "V1=%%a"
    set "V2=%%b"
    set "V3=%%c"
)
if not defined V2 set "V2=0"
if not defined V3 set "V3=0"

set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
for /f "usebackq delims=" %%i in (`"%VSWHERE%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VSDIR=%%i"
if not defined VSDIR (
    echo Visual Studio with the C++ x64 tools was not found.
    exit /b 1
)
call "%VSDIR%\VC\Auxiliary\Build\vcvars64.bat" >nul 2>&1
cd /d "%~dp0"
rc /nologo /dBVC_V1=%V1% /dBVC_V2=%V2% /dBVC_V3=%V3% /dBVC_V4=0 /dBVC_VSTR="\"%VSTR%\"" /fo loader.res loader.rc
if errorlevel 1 exit /b 1
cl /nologo /O1 /MT /LD loader.c loader.res /Fe:BedrockVoiceChat.Loader.dll kernel32.lib
if errorlevel 1 exit /b 1
del /q *.obj *.exp *.lib *.res 2>nul
echo LOADER_BUILD_OK
