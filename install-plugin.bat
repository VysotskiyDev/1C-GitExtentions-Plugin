@echo off
chcp 65001 >nul
setlocal

set "SCRIPT_DIR=%~dp0"
set "INSTALL_SCRIPT=%SCRIPT_DIR%install-plugin.ps1"

if not exist "%INSTALL_SCRIPT%" (
    echo Ошибка: рядом с установщиком не найден install-plugin.ps1.
    echo Распакуйте весь архив релиза и повторите установку.
    pause
    exit /b 1
)

powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%INSTALL_SCRIPT%" %*
set "EXIT_CODE=%ERRORLEVEL%"

if not "%EXIT_CODE%"=="0" (
    echo.
    echo Установка не завершена. Причина указана выше.
    pause
    exit /b %EXIT_CODE%
)

echo.
pause
exit /b 0
