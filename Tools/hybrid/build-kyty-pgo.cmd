@echo off
rem PGO build of kyty_emulator, linked into kyty_gpu.dll by tools\hybrid\build_kyty_gpu.py.
rem "build" refuses a source that is not the pinned Kyty commit plus Source\kyty-hybrid, clears the old DLL and its
rem record, and writes .astrobot-kyty.json beside the DLL once the link succeeds (see record_kyty_build.ps1).
rem Usage: build-kyty-pgo.cmd [configure|build]
rem C:\kyty-src19 must lead to the Kyty checkout with the Source\kyty-hybrid series applied. From any other path
rem part of the PGO profile is lost, so link it there: mklink /J C:\kyty-src19 <checkout>
rem Set these when the other folders are elsewhere:
rem   ASTROHYBRID_KYTY_BUILD     CMake build folder
rem   ASTROHYBRID_KYTY_GPU_OUT   folder that gets kyty_gpu.dll, its PDB and its record
rem   ASTROHYBRID_LLVM_BIN       folder with clang-cl.exe and lld-link.exe
rem   ASTROHYBRID_KYTY_DEPS      Kyty's fetched dependencies; without this folder CMake downloads them
rem   KYTY_NGX_SDK_DIR, KYTY_STREAMLINE_DIR, KYTY_FFX_SDK_DIR, KYTY_GLSLANG_VALIDATOR   passed to CMake when set
setlocal
for %%I in ("%~dp0..\..") do set "ROOT=%%~fI"
if not defined ASTROHYBRID_KYTY_BUILD set "ASTROHYBRID_KYTY_BUILD=E:\AstroHybrid-Work\build\kyty-pgo"
if not defined ASTROHYBRID_KYTY_GPU_OUT set "ASTROHYBRID_KYTY_GPU_OUT=E:\AstroHybrid-Work\build\kyty-gpu-pgo"
if not defined ASTROHYBRID_LLVM_BIN set "ASTROHYBRID_LLVM_BIN=E:\AstroHybrid-Work\tools\LLVM-22.1.3\bin"
if not defined ASTROHYBRID_KYTY_DEPS set "ASTROHYBRID_KYTY_DEPS=%ROOT%\Tools\KytyPS5\_Build\windows\_deps"
set "SRC=C:\kyty-src19"
set "OUT=%ASTROHYBRID_KYTY_BUILD%"
set "GPU=%ASTROHYBRID_KYTY_GPU_OUT%"
set "DEPS=%ASTROHYBRID_KYTY_DEPS:\=/%"
set "LLVM=%ASTROHYBRID_LLVM_BIN:\=/%"
set "PROFILE=%SRC:\=/%/tools/pgo/u59-hybrid139-1.profdata"
set "RECORD=powershell -NoProfile -ExecutionPolicy Bypass -File "%ROOT%\Tools\hybrid\record_kyty_build.ps1""
if not exist "%PROFILE%" (
  echo error: "%PROFILE%" is missing: apply Source\kyty-hybrid to the checkout first
  exit /b 16
)
set "VCVARS64=C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat"
if not exist "%VCVARS64%" set "VCVARS64=C:\Program Files\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat"
call "%VCVARS64%" >nul || exit /b 10
set "PATH=%ASTROHYBRID_LLVM_BIN%;C:\VulkanSDK\1.4.363.0\Bin;%PATH%"
if "%1"=="build" goto build
set OPTIONS=
if defined KYTY_NGX_SDK_DIR set OPTIONS=%OPTIONS% "-DKYTY_NGX_SDK_DIR=%KYTY_NGX_SDK_DIR:\=/%"
if defined KYTY_STREAMLINE_DIR set OPTIONS=%OPTIONS% "-DKYTY_STREAMLINE_DIR=%KYTY_STREAMLINE_DIR:\=/%"
if defined KYTY_FFX_SDK_DIR set OPTIONS=%OPTIONS% "-DKYTY_FFX_SDK_DIR=%KYTY_FFX_SDK_DIR:\=/%"
if defined KYTY_GLSLANG_VALIDATOR set OPTIONS=%OPTIONS% "-DKYTY_GLSLANG_VALIDATOR=%KYTY_GLSLANG_VALIDATOR:\=/%"
if not exist "%DEPS%/opus-src" goto configure
set OPTIONS=%OPTIONS% -DFETCHCONTENT_FULLY_DISCONNECTED=ON
set OPTIONS=%OPTIONS% "-DFETCHCONTENT_SOURCE_DIR_OPUS=%DEPS%/opus-src"
set OPTIONS=%OPTIONS% "-DFETCHCONTENT_SOURCE_DIR_OPENXR=%DEPS%/openxr-src"
set OPTIONS=%OPTIONS% "-DFETCHCONTENT_SOURCE_DIR_XBYAK=%DEPS%/xbyak-src"
set OPTIONS=%OPTIONS% "-DFETCHCONTENT_SOURCE_DIR_ZYDIS=%DEPS%/zydis-src"
set OPTIONS=%OPTIONS% "-DFETCHCONTENT_SOURCE_DIR_ZSTD=%DEPS%/zstd-src"
set OPTIONS=%OPTIONS% "-DFETCHCONTENT_SOURCE_DIR_ZARCHIVE_SOURCE=%DEPS%/zarchive_source-src"
:configure
cmake -S "%SRC%" -B "%OUT%" -G Ninja ^
  -DCMAKE_BUILD_TYPE=Release ^
  -DCMAKE_C_COMPILER="%LLVM%/clang-cl.exe" -DCMAKE_CXX_COMPILER="%LLVM%/clang-cl.exe" ^
  -DCMAKE_LINKER="%LLVM%/lld-link.exe" -DCMAKE_AR="%LLVM%/llvm-lib.exe" ^
  -DKYTY_BUILD_LAUNCHER=OFF -DKYTY_EMULATOR_IPO=ON -DKYTY_CP_DIAGNOSTICS=OFF ^
  "-DKYTY_PGO_USE=%PROFILE%" ^
  -DKYTY_BUILD_ORIGIN=Source -DKYTY_MARCH= %OPTIONS% || exit /b 11
if "%1"=="configure" exit /b 0
:build
%RECORD% -Command Begin -Source "%SRC%" -Out "%GPU%" || exit /b 13
rem A folder configured before the profile changed still names the old one.
cmake "-DKYTY_PGO_USE=%PROFILE%" "%OUT%" || exit /b 11
cmake --build "%OUT%" --target kyty_emulator --parallel 10 || exit /b 12
python -I "%SRC%\tools\hybrid\build_kyty_gpu.py" "%OUT%" "%GPU%" || exit /b 14
%RECORD% -Command Finish -Source "%SRC%" -Out "%GPU%" || exit /b 15
exit /b 0
