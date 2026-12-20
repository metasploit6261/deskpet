@echo off
setlocal
chcp 65001 >nul
set "ROOT=%~dp0"
if "%ROOT:~-1%"=="\" set "ROOT=%ROOT:~0,-1%"

rem 1) PC daemon (DSH plugin + ChatGPT log -> BLE)
powershell -NoProfile -ExecutionPolicy Bypass -File "%ROOT%\host\daemon_running.ps1" >nul 2>&1
if errorlevel 1 (
  echo [1/2] starting PC daemon ...
  start "DeskPet Daemon" /min "%ROOT%\host\deskpet_daemon_anywhere.bat"
) else (
  echo [1/2] PC daemon already running
)

rem 2) desktop pet
echo [2/2] starting desktop pet ...
start "" "%ROOT%\desktop-wpf\publish\win-x64\SEU_Token_Guard.exe"

exit /b 0
