@echo off
rem Builds MC File Tracker Manager into dist\MCFileTracker.exe (one self-contained file, no .NET install needed to run it).
rem   build.cmd            build into dist\
rem   build.cmd <folder>   build into another folder
rem Needs the .NET 8 SDK (or newer) to build.
setlocal
cd /d "%~dp0"
set "OUT=%~1"
if "%OUT%"=="" set "OUT=dist"

where dotnet >nul 2>&1 || (
  echo BUILD FAILED: the .NET 8 SDK is needed. Install it with:  winget install Microsoft.DotNet.SDK.8
  goto :fail
)
tasklist /FI "IMAGENAME eq MCFileTracker.exe" 2>nul | find /i "MCFileTracker.exe" >nul && (
  echo BUILD FAILED: MC File Tracker Manager is running, so its exe can't be replaced. Close it and run build.cmd again.
  goto :fail
)

echo Building into %OUT%\ ... (the first build downloads packages and takes a minute)
dotnet publish src\McFileTracker.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o "%OUT%" -nologo -v:minimal
if errorlevel 1 (
  echo BUILD FAILED: see the messages above.
  goto :fail
)
echo.
echo Done: %OUT%\MCFileTracker.exe
set "CODE=0"
goto :end

:fail
set "CODE=1"
:end
echo %CMDCMDLINE% | find /i "/c" >nul && pause
exit /b %CODE%
