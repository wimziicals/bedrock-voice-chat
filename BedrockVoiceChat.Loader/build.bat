@echo off
rem Builds BedrockVoiceChat.Loader.dll with MSVC. Run from any prompt; finds Visual Studio via vswhere.
setlocal
set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
for /f "usebackq delims=" %%i in (`"%VSWHERE%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VSDIR=%%i"
if not defined VSDIR (
    echo Visual Studio with the C++ x64 tools was not found.
    exit /b 1
)
call "%VSDIR%\VC\Auxiliary\Build\vcvars64.bat" >nul 2>&1
cd /d "%~dp0"
cl /nologo /O1 /MT /LD loader.c /Fe:BedrockVoiceChat.Loader.dll kernel32.lib
if errorlevel 1 exit /b 1
del /q *.obj *.exp *.lib 2>nul
echo LOADER_BUILD_OK
