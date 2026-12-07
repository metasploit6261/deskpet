@echo off
chcp 65001 >nul
title DeskPet Daemon
cd /d "%~dp0"
echo ==========================================
echo  DeskPet BLE daemon
echo   - auto scan / connect / reconnect
echo   - press KEY on the board to trigger AI
echo  Close this window to stop the service.
echo ==========================================
echo.
py nus_client.py --proxy --daemon
echo.
echo [exited] press any key to close
pause >nul