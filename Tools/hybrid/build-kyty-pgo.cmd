@echo off
setlocal EnableExtensions DisableDelayedExpansion
rem Run in a Visual Studio x64 developer prompt, or set KYTY_VCVARS64.
rem Usage: build-kyty-pgo.cmd [configure|build]
for %%R in ("%~dp0..\..") do set "ROOT=%%~fR"
set "SRC=C:\kyty-src19"
if not defined KYTY_BUILD_DIR if exist "E:\AstroHybrid-Work\build\kyty-pgo\CMakeCache.txt" set "KYTY_BUILD_DIR=E:\AstroHybrid-Work\build\kyty-pgo"
if not defined KYTY_BUILD_DIR set "KYTY_BUILD_DIR=%ROOT%\work\kyty-pgo"
if not defined KYTY_DEPS_DIR set "KYTY_DEPS_DIR=%ROOT%\Tools\KytyPS5\_Build\windows\_deps"
set "OUT=%KYTY_BUILD_DIR%"
set "DEPS=%KYTY_DEPS_DIR%"
if not defined INCLUDE if not defined KYTY_VCVARS64 if exist "%ProgramFiles(x86)%\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat" set "KYTY_VCVARS64=%ProgramFiles(x86)%\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat"
if not defined INCLUDE if defined KYTY_VCVARS64 call "%KYTY_VCVARS64%" >nul
if not defined INCLUDE (
  echo Start this script from a Visual Studio x64 developer prompt. >&2
  exit /b 10
)
if not defined LIB (
  echo The Visual Studio developer prompt did not provide LIB. >&2
  exit /b 10
)
if not defined KYTY_LLVM_BIN if exist "%OUT%\CMakeCache.txt" (
  for /f "tokens=1,* delims==" %%A in ('findstr /B /C:"CMAKE_CXX_COMPILER:" "%OUT%\CMakeCache.txt"') do if not defined KYTY_LLVM_BIN for %%L in ("%%B") do set "KYTY_LLVM_BIN=%%~dpL"
)
if not defined KYTY_LLVM_BIN if exist "E:\AstroHybrid-Work\tools\LLVM-22.1.3\bin\clang-cl.exe" set "KYTY_LLVM_BIN=E:\AstroHybrid-Work\tools\LLVM-22.1.3\bin"
if not defined KYTY_LLVM_BIN (
  for /f "delims=" %%L in ('where clang-cl.exe 2^>nul') do if not defined KYTY_LLVM_BIN set "KYTY_LLVM_BIN=%%~dpL"
)
if not defined KYTY_LLVM_BIN (
  echo Set KYTY_LLVM_BIN to LLVM 22.1.3's bin directory. >&2
  exit /b 10
)
for %%L in ("%KYTY_LLVM_BIN%\.") do set "LLVM=%%~fL"
if not exist "%LLVM%\clang-cl.exe" (
  echo clang-cl.exe was not found in KYTY_LLVM_BIN. >&2
  exit /b 10
)
if not defined VULKAN_SDK if exist "C:\VulkanSDK\1.4.363.0\Bin" set "VULKAN_SDK=C:\VulkanSDK\1.4.363.0"
if defined VULKAN_SDK set "PATH=%VULKAN_SDK%\Bin;%PATH%"
set "PATH=%LLVM%;%PATH%"
if /i "%~1"=="build" goto build
if not exist "%SRC%\CMakeLists.txt" (
  echo Create the C:\kyty-src19 junction to your patched Kyty checkout. >&2
  echo See Source\kyty-pgo\README.md for the junction command. >&2
  exit /b 11
)

set "BASE_PROFILE=%SRC%\tools\pgo\u59-int21-1.profdata"
set "RENDERER_COUNTERS=%ROOT%\Source\kyty-pgo\int21-renderer-counts.tsv"
if not defined KYTY_PGO_PROFILE goto int21_profile
if /i "%KYTY_PGO_PROFILE%"=="int21" goto int21_profile
if /i "%KYTY_PGO_PROFILE%"=="none" goto no_profile
if /i not "%KYTY_PGO_PROFILE%"=="tuned" goto configure
if not exist "%RENDERER_COUNTERS%" (
  echo Tuned PGO requires Source\kyty-pgo\int21-renderer-counts.tsv. >&2
  exit /b 13
)

python -I "%ROOT%\Tools\hybrid\renderer_pgo_profile.py" --llvm-profdata "%LLVM%\llvm-profdata.exe" ensure "%BASE_PROFILE%" "%RENDERER_COUNTERS%" "%OUT%\pgo" || exit /b 13
set "PROFILE_BASENAME="
set /p "PROFILE_BASENAME="<"%OUT%\pgo\selected-profile.txt"
if not defined PROFILE_BASENAME exit /b 13
set "KYTY_PGO_PROFILE=%OUT%\pgo\%PROFILE_BASENAME%"
goto configure

:int21_profile
set "KYTY_PGO_PROFILE=%BASE_PROFILE%"
goto configure

:no_profile
set "KYTY_PGO_PROFILE="

:configure
set "NGX_OPTION="
set "STREAMLINE_OPTION="
set "FFX_OPTION="
if defined KYTY_NGX_SDK_DIR set NGX_OPTION=-DKYTY_NGX_SDK_DIR="%KYTY_NGX_SDK_DIR%"
if defined KYTY_STREAMLINE_DIR set STREAMLINE_OPTION=-DKYTY_STREAMLINE_DIR="%KYTY_STREAMLINE_DIR%"
if defined KYTY_FFX_SDK_DIR set FFX_OPTION=-DKYTY_FFX_SDK_DIR="%KYTY_FFX_SDK_DIR%"
cmake -S "%SRC%" -B "%OUT%" -G Ninja ^
  -DCMAKE_BUILD_TYPE=Release ^
  -DCMAKE_C_COMPILER="%LLVM%/clang-cl.exe" -DCMAKE_CXX_COMPILER="%LLVM%/clang-cl.exe" ^
  -DCMAKE_LINKER="%LLVM%/lld-link.exe" -DCMAKE_AR="%LLVM%/llvm-lib.exe" ^
  -DKYTY_BUILD_LAUNCHER=OFF -DKYTY_EMULATOR_IPO=ON -DKYTY_CP_DIAGNOSTICS=OFF ^
  -DKYTY_PGO_USE="%KYTY_PGO_PROFILE%" ^
  %NGX_OPTION% %STREAMLINE_OPTION% %FFX_OPTION% ^
  -DKYTY_BUILD_ORIGIN=Source -DKYTY_MARCH= ^
  -DFETCHCONTENT_FULLY_DISCONNECTED=ON ^
  -DFETCHCONTENT_SOURCE_DIR_OPUS="%DEPS%\opus-src" ^
  -DFETCHCONTENT_SOURCE_DIR_OPENXR="%DEPS%\openxr-src" ^
  -DFETCHCONTENT_SOURCE_DIR_XBYAK="%DEPS%\xbyak-src" ^
  -DFETCHCONTENT_SOURCE_DIR_ZYDIS="%DEPS%\zydis-src" ^
  -DFETCHCONTENT_SOURCE_DIR_ZSTD="%DEPS%\zstd-src" ^
  -DFETCHCONTENT_SOURCE_DIR_ZARCHIVE_SOURCE="%DEPS%\zarchive_source-src" || exit /b 11
if defined KYTY_PGO_PROFILE powershell -NoProfile -Command "$ninja=Get-Content -LiteralPath (Join-Path $env:OUT 'build.ninja') -Raw -ErrorAction SilentlyContinue; foreach($source in @('src\emulator.cpp','src\graphics\guest_gpu\graphicsRun.cpp','src\graphics\host_gpu\renderer\pipeline\pipelineCache.cpp')) { if (-not ($ninja -and $ninja.Contains(('C$:\kyty-src19\' + $source)))) { Write-Warning ('Raw Ninja text did not confirm the canonical source for ' + $source + '. Check the expanded command with ninja -t compdb -x.') } }"
if /i "%~1"=="configure" exit /b 0

:build
cmake --build "%OUT%" --target kyty_emulator --parallel 10 || exit /b 12
exit /b 0
