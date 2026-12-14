@echo off
cd /d "D:\´ó·ÊÓã\deskpet\host"
chcp 65001 >nul
title DeskPet Daemon (auto restart)

:loop
echo.
echo ==========================================
echo  DeskPet daemon  -  %DATE% %TIME%
echo   sources: DSH plugin + ChatGPT desktop log
echo   press Ctrl+C twice to stop
echo ==========================================
py nus_client.py --proxy --dsh --codex --daemon
echo.
echo [daemon exited] restarting in 3 seconds...
timeout /t 3 /nobreak >nul
goto loop