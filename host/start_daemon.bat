@echo off
cd /d "%~dp0"
chcp 65001 >nul
title DeskPet Daemon (auto restart)

:loop
echo.
echo ==========================================
echo  DeskPet daemon  -  %DATE% %TIME%
echo ==========================================
py nus_client.py --proxy --dsh --daemon
echo.
echo [daemon exited] restarting in 3 seconds...
timeout /t 3 /nobreak >nul
goto loop