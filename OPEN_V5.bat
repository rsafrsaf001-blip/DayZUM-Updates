@echo off
setlocal
set "ROOT=%~dp0"
set "APP_EXE=%ROOT%publish\DayZ Ultimate Manager V5.exe"
if not exist "%APP_EXE%" (
  echo The integrated EXE is not published yet. Run RUN_V5.bat first.
  pause
  exit /b 1
)
start "" "%APP_EXE%"
