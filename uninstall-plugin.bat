@echo off
chcp 65001 >nul
setlocal

set "SCRIPT_DIR=%~dp0"
set "UNINSTALL_SCRIPT=%SCRIPT_DIR%uninstall-plugin.ps1"

if not exist "%UNINSTALL_SCRIPT%" (
    echo Ошибка: рядом не найден uninstall-plugin.ps1.
    echo Распакуйте весь архив релиза и повторите удаление.
    pause
    exit /b 1
)

powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%UNINSTALL_SCRIPT%" %*
set "EXIT_CODE=%ERRORLEVEL%"
if not "%EXIT_CODE%"=="0" (
    echo.
    echo Удаление не завершено. Причина указана выше.
    pause
    exit /b %EXIT_CODE%
)
pause
exit /b 0
