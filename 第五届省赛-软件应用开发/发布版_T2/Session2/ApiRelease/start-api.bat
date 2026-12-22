@echo off
chcp 65001 >nul
cd /d "%~dp0"
echo ============================================================
echo  Golden Crust Store Terminal API - Session 2
echo  Health : http://localhost:5080/api/v1/health
echo  Android: http://10.0.2.2:5080
echo  Press Ctrl+C to stop the service.
echo ============================================================
echo.
Session2Api.exe
pause
