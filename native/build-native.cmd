@echo off
rem Builds lz4native.dll (x64, /O2 /GL, AVX2) from the lz4 git submodule sources (lz4.c, lz4hc.c, lz4frame.c, xxhash.c).
rem Used as the reference implementation by the validation tests and the benchmark.
rem
rem Instruction set : LZ4_ARCH selects the MSVC /arch option (AVX, AVX2, AVX512, AVX10.1 ...), default AVX2,
rem the same level as the .NET JIT on AVX2 CPUs without AVX-512 (x86-64-v3).
rem Use LZ4_ARCH=AVX512 on CPUs supporting AVX-512 ; the DLL then requires such a CPU.
rem Example : set LZ4_ARCH=AVX512 ^&^& native\build-native.cmd
setlocal
if not defined LZ4_ARCH set LZ4_ARCH=AVX2
set ROOT=%~dp0..
set OUT=%~dp0bin
if not "%~1"=="" set "OUT=%~1"
if not exist "%OUT%" mkdir "%OUT%"

set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
set VSDIR=
for /f "usebackq tokens=*" %%i in (`call "%VSWHERE%" -latest -prerelease -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VSDIR=%%i"
if not defined VSDIR (
  echo Visual Studio C++ tools not found
  exit /b 1
)
call "%VSDIR%\VC\Auxiliary\Build\vcvars64.bat" >nul 2>&1 || exit /b 1

pushd "%OUT%" || exit /b 1
echo building lz4native.dll with /arch:%LZ4_ARCH%
cl /nologo /O2 /GL /arch:%LZ4_ARCH% /DNDEBUG /DLZ4_DLL_EXPORT=1 /DLZ4_PUBLISH_STATIC_FUNCTIONS /W3 /LD ^
   "%ROOT%\lz4\lib\lz4.c" "%ROOT%\lz4\lib\lz4hc.c" "%ROOT%\lz4\lib\lz4frame.c" "%ROOT%\lz4\lib\xxhash.c" ^
   /Fe:lz4native.dll /link /LTCG
set ERR=%ERRORLEVEL%
popd
exit /b %ERR%
