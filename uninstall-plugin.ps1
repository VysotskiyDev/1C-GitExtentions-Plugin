param(
    [string]$PluginsPath = "$env:LOCALAPPDATA\GitExtensions\UserPlugins\GitExtensions.OneC.Ibcmd"
)

$ErrorActionPreference = 'Stop'
try {
    $destinationDirectory = [IO.Path]::GetFullPath($PluginsPath)
    $pluginFile = Join-Path $destinationDirectory 'GitExtensions.OneC.Ibcmd.dll'
    if (-not (Test-Path -LiteralPath $pluginFile -PathType Leaf)) {
        Write-Host 'Плагин уже удалён или не установлен.'
        exit 0
    }
    if (Get-Process -Name GitExtensions -ErrorAction SilentlyContinue) {
        throw 'Git Extensions сейчас запущен. Закройте все его окна и повторите удаление.'
    }
    # Delete only the plugin DLL; keep settings and any unrelated files.
    Remove-Item -LiteralPath $pluginFile
    if (@(Get-ChildItem -LiteralPath $destinationDirectory -Force).Count -eq 0) {
        Remove-Item -LiteralPath $destinationDirectory
    }
    Write-Host 'Плагин успешно удалён. Можно открыть Git Extensions.' -ForegroundColor Green
    Write-Host 'Сохранённые настройки плагина оставлены для повторной установки.'
}
catch {
    $reason = $_.Exception.GetBaseException()
    if ($reason -is [UnauthorizedAccessException]) {
        Write-Host 'Ошибка удаления: нет доступа к DLL или папке плагина. Проверьте права доступа.' -ForegroundColor Red
    }
    elseif ($reason -is [IO.IOException]) {
        Write-Host "Ошибка удаления: файл занят или недоступен. Причина: $($reason.Message)" -ForegroundColor Red
    }
    else { Write-Host "Ошибка удаления: $($reason.Message)" -ForegroundColor Red }
    exit 1
}
