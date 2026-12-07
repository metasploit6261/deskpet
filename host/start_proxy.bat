@echo off
chcp 65001 >nul
title DeskPet Token Proxy
cd /d "%~dp0"
set UPSTREAM=https://api.deepseek.com
echo ==========================================
echo  AI usage proxy  -  http://127.0.0.1:8787
echo  Point your client base_url to
echo  http://127.0.0.1:8787/v1
echo ==========================================
echo.
py ai_proxy.py
echo.
echo [exited] press any key to close
pause >nul