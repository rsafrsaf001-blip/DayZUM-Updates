@echo off
setlocal EnableExtensions
set "ROOT=%~dp0"
set "PROJECT=%ROOT%src\DayZUM.V5\DayZUM.V5.csproj"
set "PUBLISH_DIR=%ROOT%publish"
set "APP_EXE=%PUBLISH_DIR%\DayZ Ultimate Manager V5.exe"

cd /d "%ROOT%"
echo.
echo ===============================================
echo   DayZ Ultimate Manager V5.1 - Build & Verify
echo ===============================================
echo.

where dotnet >nul 2>nul
if errorlevel 1 (
  echo [ERROR] .NET SDK 10 is required.
  pause
  exit /b 1
)
where python >nul 2>nul
if errorlevel 1 (
  echo [ERROR] Python 3 is required for source verification.
  pause
  exit /b 1
)

for /f "tokens=1 delims=." %%V in ('dotnet --version') do set "SDK_MAJOR=%%V"
if not "%SDK_MAJOR%"=="10" (
  echo [ERROR] This project requires .NET SDK 10. Detected: %SDK_MAJOR%.
  pause
  exit /b 1
)

powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "if (Get-Process -Name 'DayZ Ultimate Manager V5' -ErrorAction SilentlyContinue) { exit 1 } else { exit 0 }"
if errorlevel 1 (
  echo [ERROR] Close DayZ Ultimate Manager V5 before rebuilding. No process will be terminated automatically.
  pause
  exit /b 1
)

python Scripts\Generate-SourceManifest.py
if errorlevel 1 goto :failed

powershell.exe -NoProfile -ExecutionPolicy Bypass -File Scripts\Check-Source.ps1
if errorlevel 1 goto :failed

echo.
echo [BUILD] Release compilation with warnings treated as errors...
dotnet build "%PROJECT%" -c Release -p:TreatWarningsAsErrors=true
if errorlevel 1 goto :failed

echo.
echo [PUBLISH] Windows x64 self-contained single-file EXE...
dotnet publish "%PROJECT%" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -p:TreatWarningsAsErrors=true -o "%PUBLISH_DIR%"
if errorlevel 1 goto :failed

if not exist "%APP_EXE%" (
  echo [ERROR] Publish completed but the expected EXE was not found:
  echo %APP_EXE%
  goto :failed
)

echo.
echo [SUCCESS] Source verification, tests, Release build and publish completed.
echo Launching the integrated manager...
start "" "%APP_EXE%"
exit /b 0

:failed
echo.
echo [FAILED] The build pipeline stopped. The current publish output was not launched.
pause
exit /b 1
