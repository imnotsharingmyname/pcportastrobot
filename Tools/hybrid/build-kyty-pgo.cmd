@echo off
rem Recreated 2026-11-12 from Tools\hybrid\build_gpu_v3.cmd (the original was deleted with E:\AstroHybrid-Work).
rem PGO build of kyty_emulator from the hybrid worktree, linked into kyty_gpu.dll by tools\hybrid\build_kyty_gpu.py.
rem "build" refuses a source that is not the pinned Kyty commit plus Source\kyty-hybrid, clears the old DLL and its
rem record, and writes .astrobot-kyty.json beside the DLL once the link succeeds (see record_kyty_build.ps1).
rem Usage: build-kyty-pgo.cmd [configure|build]
setlocal
set "ROOT=C:\Users\GAMING PC\Desktop\AstroBot-PC-Port"
set "SRC=C:\kyty-src19"
set "OUT=E:\AstroHybrid-Work\build\kyty-pgo"
set "GPU=E:\AstroHybrid-Work\build\kyty-gpu-pgo"
set "RECORD=powershell -NoProfile -ExecutionPolicy Bypass -File "%ROOT%\Tools\hybrid\record_kyty_build.ps1""
set "DEPS=%ROOT%\Tools\KytyPS5\_Build\windows\_deps"
set "LLVM=E:/AstroHybrid-Work/tools/LLVM-22.1.3/bin"
rem PGO profile: Tools\hybrid\pgo\<name>.proftext, recorded from C:\kyty-src19 (see Tools\hybrid\pgo\README.md).
rem It is kept in llvm-profdata's text format and converted here, with the LLVM that builds; a new profile
rem gets a new name, so the flags change and everything rebuilds. KYTY_PGO_PROFILE=<.proftext or .profdata>
rem builds with another profile, e.g. the former C:\kyty-src19\tools\pgo\u59-int21-1.profdata.
set "PGO_TEXT=%ROOT%\Tools\hybrid\pgo\kyty-wide-views-1.proftext"
if defined KYTY_PGO_PROFILE set "PGO_TEXT=%KYTY_PGO_PROFILE%"
for %%F in ("%PGO_TEXT%") do set "PGO_NAME=%%~nF"
set "PGO_DIR=E:\AstroHybrid-Work\build\kyty-pgo-profile"
set "PGO_DATA=E:/AstroHybrid-Work/build/kyty-pgo-profile/%PGO_NAME%.profdata"
call "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 10
set "PATH=E:\AstroHybrid-Work\tools\LLVM-22.1.3\bin;C:\VulkanSDK\1.4.363.0\Bin;%PATH%"
if "%1"=="build" goto build
if not exist "%PGO_DIR%" mkdir "%PGO_DIR%" || exit /b 16
llvm-profdata merge -o "%PGO_DATA%" "%PGO_TEXT%" || exit /b 16
cmake -S "%SRC%" -B "%OUT%" -G Ninja ^
  -DCMAKE_BUILD_TYPE=Release ^
  -DCMAKE_C_COMPILER="%LLVM%/clang-cl.exe" -DCMAKE_CXX_COMPILER="%LLVM%/clang-cl.exe" ^
  -DCMAKE_LINKER="%LLVM%/lld-link.exe" -DCMAKE_AR="%LLVM%/llvm-lib.exe" ^
  -DKYTY_BUILD_LAUNCHER=OFF -DKYTY_EMULATOR_IPO=ON -DKYTY_CP_DIAGNOSTICS=OFF ^
  -DKYTY_PGO_USE=%PGO_DATA% ^
  -DKYTY_BUILD_ORIGIN=Source -DKYTY_MARCH= ^
  -DFETCHCONTENT_FULLY_DISCONNECTED=ON ^
  -DFETCHCONTENT_SOURCE_DIR_OPUS="%DEPS%\opus-src" ^
  -DFETCHCONTENT_SOURCE_DIR_OPENXR="%DEPS%\openxr-src" ^
  -DFETCHCONTENT_SOURCE_DIR_XBYAK="%DEPS%\xbyak-src" ^
  -DFETCHCONTENT_SOURCE_DIR_ZYDIS="%DEPS%\zydis-src" ^
  -DFETCHCONTENT_SOURCE_DIR_ZSTD="%DEPS%\zstd-src" ^
  -DFETCHCONTENT_SOURCE_DIR_ZARCHIVE_SOURCE="%DEPS%\zarchive_source-src" || exit /b 11
if "%1"=="configure" exit /b 0
:build
%RECORD% -Command Begin -Source "%SRC%" -Out "%GPU%" || exit /b 13
cmake --build "%OUT%" --target kyty_emulator --parallel 10 || exit /b 12
python -I "%SRC%\tools\hybrid\build_kyty_gpu.py" "%OUT%" "%GPU%" || exit /b 14
%RECORD% -Command Finish -Source "%SRC%" -Out "%GPU%" || exit /b 15
exit /b 0
