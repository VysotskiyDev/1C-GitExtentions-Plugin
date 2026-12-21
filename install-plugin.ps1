param(
    [string]$SourceAssembly = "",
    [string]$PluginsPath = "$env:LOCALAPPDATA\GitExtensions\UserPlugins\GitExtensions.OneC.Ibcmd",
    [string]$GitExtensionsPath = $env:GITEXTENSIONS_PATH
)

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path

function Test-GitExtensionsDirectory {
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) { return $false }
    foreach ($name in @('GitExtensions.exe', 'GitExtensions.Extensibility.dll', 'GitUIPluginInterfaces.dll')) {
        if (-not (Test-Path -LiteralPath (Join-Path $Path $name) -PathType Leaf)) { return $false }
    }
    return $true
}

function Resolve-GitExtensionsDirectory {
    param([string]$ConfiguredPath)
    if (-not [string]::IsNullOrWhiteSpace($ConfiguredPath)) {
        if (Test-Path -LiteralPath $ConfiguredPath -PathType Leaf) {
            $ConfiguredPath = Split-Path -Parent $ConfiguredPath
        }
        if (-not (Test-GitExtensionsDirectory $ConfiguredPath)) {
            throw "По указанному пути не найдена полная установка Git Extensions: $ConfiguredPath"
        }
        return (Resolve-Path -LiteralPath $ConfiguredPath).Path
    }

    $candidates = @()
    $command = Get-Command GitExtensions.exe -CommandType Application -ErrorAction SilentlyContinue
    if ($command) { $candidates += Split-Path -Parent $command.Source }
    foreach ($basePath in @($env:ProgramFiles, ${env:ProgramFiles(x86)})) {
        if ($basePath) {
            $candidates += Join-Path $basePath 'Git Extensions'
            $candidates += Join-Path $basePath 'GitExtensions'
        }
    }
    $candidates += Join-Path $env:LOCALAPPDATA 'Programs\Git Extensions'
    foreach ($registryPath in @(
        'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall',
        'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall',
        'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall'
    )) {
        foreach ($key in (Get-ChildItem -LiteralPath $registryPath -ErrorAction SilentlyContinue)) {
            $entry = Get-ItemProperty -LiteralPath $key.PSPath -ErrorAction SilentlyContinue
            if ($entry.DisplayName -like '*Git Extensions*' -and $entry.InstallLocation) {
                $candidates += [Environment]::ExpandEnvironmentVariables($entry.InstallLocation.Trim('"'))
            }
        }
    }
    foreach ($candidate in ($candidates | Select-Object -Unique)) {
        if (Test-GitExtensionsDirectory $candidate) { return $candidate }
    }
    throw 'Git Extensions не найден. Установите программу. Для переносной или нестандартной установки запустите install-plugin.ps1 с параметром -GitExtensionsPath и путём к папке программы.'
}

$temporaryFile = $null
try {
    if ([string]::IsNullOrWhiteSpace($SourceAssembly)) {
        $SourceAssembly = Join-Path $root 'GitExtensions.OneC.Ibcmd.dll'
        if (-not (Test-Path -LiteralPath $SourceAssembly -PathType Leaf)) {
            $SourceAssembly = Join-Path $root 'artifacts\Debug\GitExtensions.OneC.Ibcmd.dll'
        }
    }
    if (-not (Test-Path -LiteralPath $SourceAssembly -PathType Leaf)) {
        throw 'Файл GitExtensions.OneC.Ibcmd.dll не найден. Распакуйте весь архив релиза и положите DLL рядом с установщиком. При установке из исходников сначала выполните build-plugin.ps1.'
    }
    $resolvedSource = (Resolve-Path -LiteralPath $SourceAssembly).Path
    try { $assemblyName = [Reflection.AssemblyName]::GetAssemblyName($resolvedSource) }
    catch { throw 'DLL повреждена или не является сборкой .NET. Скачайте архив плагина заново.' }
    if ($assemblyName.Name -ne 'GitExtensions.OneC.Ibcmd') {
        throw 'Выбранная DLL не является плагином GitExtensions.OneC.Ibcmd.'
    }

    $resolvedGitExtensionsPath = Resolve-GitExtensionsDirectory $GitExtensionsPath
    if (Get-Process -Name GitExtensions -ErrorAction SilentlyContinue) {
        throw 'Git Extensions сейчас запущен. Закройте все его окна и повторите установку.'
    }
    $destinationDirectory = [IO.Path]::GetFullPath($PluginsPath)
    $destination = Join-Path $destinationDirectory 'GitExtensions.OneC.Ibcmd.dll'
    if ([string]::Equals($resolvedSource, $destination, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Исходная DLL уже находится в папке установки. Запустите установщик из распакованного архива релиза.'
    }
    $updating = Test-Path -LiteralPath $destination -PathType Leaf
    Write-Host "Git Extensions: $resolvedGitExtensionsPath"
    Write-Host $(if ($updating) { 'Обновление плагина...' } else { 'Установка плагина...' })
    New-Item -ItemType Directory -Force -Path $destinationDirectory | Out-Null
    $temporaryFile = Join-Path $destinationDirectory ([Guid]::NewGuid().ToString('N') + '.tmp')
    Copy-Item -LiteralPath $resolvedSource -Destination $temporaryFile
    Unblock-File -LiteralPath $temporaryFile
    # Replace the DLL only after the new file is fully copied; a failed update preserves the old file.
    if ($updating) { [IO.File]::Replace($temporaryFile, $destination, [NullString]::Value) }
    else { [IO.File]::Move($temporaryFile, $destination) }
    Write-Host $(if ($updating) { 'Плагин успешно обновлён.' } else { 'Плагин успешно установлен.' }) -ForegroundColor Green
    Write-Host "Папка плагина: $destinationDirectory"
    Write-Host 'Откройте меню плагинов Git Extensions и выберите «Инструменты 1С» или «1C tools».'
}
catch {
    $reason = $_.Exception.GetBaseException()
    if ($reason -is [UnauthorizedAccessException]) {
        Write-Host 'Ошибка установки: нет доступа к файлу или папке. Проверьте права доступа к исходной DLL и папке плагинов.' -ForegroundColor Red
    }
    elseif ($reason -is [IO.IOException]) {
        Write-Host "Ошибка установки: не удалось записать DLL. Возможно, файл занят другой программой или недоступен диск. Причина: $($reason.Message)" -ForegroundColor Red
    }
    else { Write-Host "Ошибка установки: $($reason.Message)" -ForegroundColor Red }
    exit 1
}
finally {
    if ($temporaryFile -and (Test-Path -LiteralPath $temporaryFile -PathType Leaf)) {
        Remove-Item -LiteralPath $temporaryFile -ErrorAction SilentlyContinue
    }
}
