@echo off
setlocal
set "ROOT=%~dp0"
if exist "%ROOT%RA2Launcher.exe" (
	start "" "%ROOT%RA2Launcher.exe" %*
	exit /b 0
)
if exist "%ROOT%OpenRA.RA2Launcher\bin\Release\net10.0\RA2Launcher.exe" (
	start "" "%ROOT%OpenRA.RA2Launcher\bin\Release\net10.0\RA2Launcher.exe" %*
	exit /b 0
)
if exist "%ROOT%OpenRA.RA2Launcher\bin\Release\net10.0-windows\RA2Launcher.exe" (
	start "" "%ROOT%OpenRA.RA2Launcher\bin\Release\net10.0-windows\RA2Launcher.exe" %*
	exit /b 0
)
echo RA2Launcher.exe not found. Building launcher...
dotnet build "%ROOT%OpenRA.RA2Launcher\OpenRA.RA2Launcher.csproj" -c Release -o "%ROOT%launcher-bin"
if errorlevel 1 pause & exit /b 1
start "" "%ROOT%launcher-bin\RA2Launcher.exe" %*
