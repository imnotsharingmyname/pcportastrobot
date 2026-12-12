@echo off
rem Run from an x64 Native Tools prompt with KYTY_LLVM_BIN set to the project's pinned LLVM bin directory.
rem Usage: build-kyty-pgo.cmd [configure|build]
setlocal
for %%F in ("%~dp0..\..") do set "ROOT=%%~fF"
if not defined KYTY_SOURCE_DIR set "KYTY_SOURCE_DIR=%ROOT%\Tools\KytyPS5-jetsku"
if not defined KYTY_BUILD_DIR set "KYTY_BUILD_DIR=%ROOT%\Build\kyty-pgo"
if not defined KYTY_GPU_DIR set "KYTY_GPU_DIR=%ROOT%\Build\kyty-gpu-pgo"
if not defined KYTY_DEPS_DIR set "KYTY_DEPS_DIR=%ROOT%\Tools\KytyPS5\_Build\windows\_deps"
for %%F in ("%KYTY_SOURCE_DIR%") do set "SRC=%%~fF"
for %%F in ("%KYTY_BUILD_DIR%") do set "OUT=%%~fF"
for %%F in ("%KYTY_GPU_DIR%") do set "GPU=%%~fF"
set "RECORD=powershell -NoProfile -ExecutionPolicy Bypass -File "%ROOT%\Tools\hybrid\record_kyty_build.ps1""
set "DEPS=%KYTY_DEPS_DIR%"
if not defined KYTY_LLVM_BIN (
  >&2 echo Set KYTY_LLVM_BIN to the project's pinned LLVM bin directory.
  exit /b 10
)
for %%F in ("%KYTY_LLVM_BIN%") do set "LLVM=%%~fF"
if not exist "%LLVM%\clang-cl.exe" exit /b 10
if not exist "%LLVM%\llvm-profdata.exe" exit /b 10
set "PATH=%LLVM%;%PATH%"
if "%1"=="build" goto build
set "PGO_DATA=%SRC%\tools\pgo\u59-int21-1.profdata"
if defined KYTY_WINDOWS_PGO_PROFILE (
  if not defined KYTY_WINDOWS_PGO_FROM (
    >&2 echo Set KYTY_WINDOWS_PGO_FROM to the source root that recorded the profile.
    exit /b 16
  )
  if not exist "%KYTY_WINDOWS_PGO_PROFILE%" exit /b 16
  for %%F in ("%KYTY_WINDOWS_PGO_PROFILE%") do set "PGO_DATA=%OUT%\%%~nF-repathed.profdata"
)
cmake -S "%SRC%" -B "%OUT%" -G Ninja ^
  -DCMAKE_BUILD_TYPE=Release ^
  -DCMAKE_C_COMPILER="%LLVM%/clang-cl.exe" -DCMAKE_CXX_COMPILER="%LLVM%/clang-cl.exe" ^
  -DCMAKE_LINKER="%LLVM%/lld-link.exe" -DCMAKE_AR="%LLVM%/llvm-lib.exe" ^
  -DKYTY_BUILD_LAUNCHER=OFF -DKYTY_EMULATOR_IPO=ON -DKYTY_CP_DIAGNOSTICS=OFF ^
  -DKYTY_PGO_USE="%PGO_DATA%" ^
  -DKYTY_BUILD_ORIGIN=Source -DKYTY_MARCH= ^
  -DFETCHCONTENT_FULLY_DISCONNECTED=ON ^
  -DFETCHCONTENT_SOURCE_DIR_OPUS="%DEPS%\opus-src" ^
  -DFETCHCONTENT_SOURCE_DIR_OPENXR="%DEPS%\openxr-src" ^
  -DFETCHCONTENT_SOURCE_DIR_XBYAK="%DEPS%\xbyak-src" ^
  -DFETCHCONTENT_SOURCE_DIR_ZYDIS="%DEPS%\zydis-src" ^
  -DFETCHCONTENT_SOURCE_DIR_ZSTD="%DEPS%\zstd-src" ^
  -DFETCHCONTENT_SOURCE_DIR_ZARCHIVE_SOURCE="%DEPS%\zarchive_source-src" || exit /b 11
if defined KYTY_WINDOWS_PGO_PROFILE (
  python -I "%~dp0pgo\repath_profile.py" "%KYTY_WINDOWS_PGO_PROFILE%" "%OUT%\profile-repathed.proftext" ^
    --from "%KYTY_WINDOWS_PGO_FROM%" --to "%SRC%" --ninja-root "%SRC%" --ninja "%OUT%\build.ninja" --llvm "%LLVM%" || exit /b 16
  "%LLVM%\llvm-profdata.exe" merge -o "%PGO_DATA%" "%OUT%\profile-repathed.proftext" || exit /b 16
)
if "%1"=="configure" exit /b 0
:build
%RECORD% -Command Begin -Source "%SRC%" -Out "%GPU%" -Build "%OUT%" || exit /b 13
cmake --build "%OUT%" --target kyty_emulator --parallel 10 || exit /b 12
python -I "%SRC%\tools\hybrid\build_kyty_gpu.py" "%OUT%" "%GPU%" || exit /b 14
%RECORD% -Command Finish -Source "%SRC%" -Out "%GPU%" -Build "%OUT%" || exit /b 15
exit /b 0
