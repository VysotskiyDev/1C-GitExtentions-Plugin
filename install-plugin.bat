@echo off
setlocal

set "SCRIPT_DIR=%~dp0"
set "INSTALL_SCRIPT=%SCRIPT_DIR%install-plugin.ps1"

if not exist "%INSTALL_SCRIPT%" (
    echo Cannot find install-plugin.ps1 next to this bat file.
    pause
    exit /b 1
)

powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%INSTALL_SCRIPT%"
set "EXIT_CODE=%ERRORLEVEL%"

if not "%EXIT_CODE%"=="0" (
    echo.
    echo Installation failed. Close Git Extensions and try again.
    pause
    exit /b %EXIT_CODE%
)

echo.
echo Installation completed. Restart Git Extensions.
pause
