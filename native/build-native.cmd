@echo off
rem Builds lz4native.dll (x64, /O2) from the lz4 git submodule sources (lz4.c + lz4hc.c).
rem Used as the reference implementation by the validation tests and the benchmark.
setlocal
set ROOT=%~dp0..
set OUT=%~dp0bin
if not exist "%OUT%" mkdir "%OUT%"

set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
set VSDIR=
for /f "usebackq tokens=*" %%i in (`call "%VSWHERE%" -latest -prerelease -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VSDIR=%%i"
if not defined VSDIR (
  echo Visual Studio C++ tools not found
  exit /b 1
)
call "%VSDIR%\VC\Auxiliary\Build\vcvars64.bat" >nul 2>&1 || exit /b 1

pushd "%OUT%"
cl /nologo /O2 /GL /DNDEBUG /DLZ4_DLL_EXPORT=1 /DLZ4_PUBLISH_STATIC_FUNCTIONS /W3 /LD ^
   "%ROOT%\lz4\lib\lz4.c" "%ROOT%\lz4\lib\lz4hc.c" ^
   /Fe:lz4native.dll /link /LTCG
set ERR=%ERRORLEVEL%
popd
exit /b %ERR%
