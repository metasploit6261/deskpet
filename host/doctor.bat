@echo off
cd /d "%~dp0"
chcp 65001 >nul
title DeskPet Doctor
py doctor.py
echo.
echo [done] press any key to close
pause >nul
