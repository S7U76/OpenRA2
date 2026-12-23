@echo off
setlocal
cd /d "%~dp0"
for /f "tokens=1,2 delims==" %%A in (mod.config) do set "%%A=%%B"
if exist user.config for /f "tokens=1,2 delims==" %%A in (user.config) do set "%%A=%%B"
set "MOD_SEARCH_PATHS=%~dp0mods,./mods"
cd /d "%ENGINE_DIRECTORY%" || exit /b 1
set "ENGINE_DIR=%CD%"
bin\OpenRA.Utility.exe %MOD_ID% --mod-integrity > "%~dp0multiplayer-integrity.txt" 2>&1
if not "%errorlevel%"=="0" (
    type "%~dp0multiplayer-integrity.txt"
    echo Integrity report failed. Build the updated game first.
    pause
    exit /b 1
)
type "%~dp0multiplayer-integrity.txt"
echo.
echo Report saved to "%~dp0multiplayer-integrity.txt".
echo Run this on both computers and compare the reports.
pause
