@echo off
setlocal
echo ========================================
echo Inventor Assembly Generator - Installer
echo ========================================
echo.

powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install-addin.ps1"
if errorlevel 1 (
    echo.
    echo Installation failed. Review the error above.
    pause
    exit /b 1
)

echo.
pause
exit /b 0
