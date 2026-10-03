param(
    [string]$SourceAssembly = (Join-Path $PSScriptRoot 'artifacts\Release\GitExtensions.OneC.Ibcmd.dll'),
    [string]$OutputArchive = ''
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath $SourceAssembly -PathType Leaf)) {
    throw 'DLL плагина не найдена. Сначала выполните build-plugin.ps1 -Configuration Release или укажите -SourceAssembly.'
}
$assemblyName = [Reflection.AssemblyName]::GetAssemblyName((Resolve-Path -LiteralPath $SourceAssembly).Path)
if ($assemblyName.Name -ne 'GitExtensions.OneC.Ibcmd') { throw 'Выбрана неверная DLL плагина.' }
$pluginVersion = $assemblyName.Version.ToString(3)
if ([string]::IsNullOrWhiteSpace($OutputArchive)) {
    $OutputArchive = Join-Path $PSScriptRoot "artifacts\GitExtensions.OneC.Ibcmd-v$pluginVersion.zip"
}
$packageFiles = @('install-plugin.bat', 'install-plugin.ps1', 'uninstall-plugin.bat', 'uninstall-plugin.ps1', 'INSTALL.md')
foreach ($name in $packageFiles) {
    if (-not (Test-Path -LiteralPath (Join-Path $PSScriptRoot $name) -PathType Leaf)) {
        throw "Не найден файл пакета: $name"
    }
}
$stagingDirectory = Join-Path $PSScriptRoot 'artifacts\package'
New-Item -ItemType Directory -Force -Path $stagingDirectory | Out-Null
Copy-Item -LiteralPath $SourceAssembly -Destination (Join-Path $stagingDirectory 'GitExtensions.OneC.Ibcmd.dll') -Force
foreach ($name in $packageFiles) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination (Join-Path $stagingDirectory $name) -Force
}
$archiveFiles = @('GitExtensions.OneC.Ibcmd.dll') + $packageFiles |
    ForEach-Object { Join-Path $stagingDirectory $_ }
$archivePath = [IO.Path]::GetFullPath($OutputArchive)
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $archivePath) | Out-Null
Compress-Archive -LiteralPath $archiveFiles -DestinationPath $archivePath -Force
Write-Host "Готовый пакет установки: $archivePath"
