@echo off
setlocal
REM Launches Astro Bot directly with your saved AstroHybrid settings without opening the launcher UI (#485).
set "ROOT=%~dp0"
if not exist "%ROOT%AstroHybrid.exe" (
    echo AstroHybrid.exe was not found next to Play-AstroBot.bat.
    pause
    exit /b 1
)
"%ROOT%AstroHybrid.exe" --play
exit /b %ERRORLEVEL%
