@echo off
cd /d "D:\´ó·ÊÓã\deskpet\host"
chcp 65001 >nul
title DeskPet Daemon
echo ==========================================
echo  DeskPet BLE daemon  (DSH aware)
echo   - auto scan / connect / reconnect
echo   - pet types when DSH AI is working
echo   - press KEY on the board for a manual ping
echo  Close this window to stop.
echo ==========================================
echo.
py nus_client.py --proxy --dsh --daemon
echo.
echo [exited] press any key to close
pause >nul