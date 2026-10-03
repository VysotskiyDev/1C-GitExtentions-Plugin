param(
    [string]$SourceAssembly = (Join-Path $PSScriptRoot '..\artifacts\Debug\GitExtensions.OneC.Ibcmd.dll')
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$testRoot = Join-Path $repoRoot ('artifacts\installer-tests-' + [Guid]::NewGuid().ToString('N'))
$hostDirectory = Join-Path $testRoot 'Portable Git Extensions'
$destination = Join-Path $testRoot 'Папка с пробелами\Plugin'
New-Item -ItemType Directory -Force -Path $hostDirectory | Out-Null
# Discovery only checks these files; no fixture executable is ever started.
foreach ($name in @('GitExtensions.exe', 'GitExtensions.Extensibility.dll', 'GitUIPluginInterfaces.dll')) {
    [IO.File]::WriteAllText((Join-Path $hostDirectory $name), 'host fixture')
}
$source = (Resolve-Path -LiteralPath $SourceAssembly).Path
$pluginFile = Join-Path $destination 'GitExtensions.OneC.Ibcmd.dll'

function Quote-TestArgument([string]$Value) { return "'" + $Value.Replace("'", "''") + "'" }

function Invoke-TestScript {
    param([string]$Script, [hashtable]$Parameters, [switch]$Running)
    # Mock process discovery inside the child only, so tests never close or modify a running app.
    $mock = if ($Running) { "function Get-Process { param(`$Name) [pscustomobject]@{ ProcessName = 'GitExtensions' } }; " }
        else { 'function Get-Process { param($Name) }; ' }
    $command = $mock + '& ' + (Quote-TestArgument (Join-Path $repoRoot $Script))
    foreach ($key in $Parameters.Keys) { $command += ' -' + $key + ' ' + (Quote-TestArgument $Parameters[$key]) }
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))
    $output = & powershell.exe -NoProfile -ExecutionPolicy Bypass -OutputFormat Text -EncodedCommand $encoded 2>&1
    return [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = ($output | Out-String) }
}

function Assert-TestResult($Result, [int]$ExitCode, [string]$Message, [string]$Name) {
    if ($Result.ExitCode -ne $ExitCode -or -not $Result.Output.Contains($Message)) {
        throw "$Name failed: exit=$($Result.ExitCode), output=$($Result.Output)"
    }
    Write-Output "PASS: $Name"
}

$parameters = @{ SourceAssembly = $source; PluginsPath = $destination; GitExtensionsPath = $hostDirectory }
$result = Invoke-TestScript 'install-plugin.ps1' $parameters
Assert-TestResult $result 0 'успешно установлен' 'install into path with spaces and Cyrillic'
if ((Get-FileHash $source).Hash -ne (Get-FileHash $pluginFile).Hash) { throw 'Installed DLL differs from source' }

$sentinel = Join-Path $destination 'keep.txt'
[IO.File]::WriteAllText($sentinel, 'keep this file')
[IO.File]::WriteAllText($pluginFile, 'previous version')
$result = Invoke-TestScript 'install-plugin.ps1' $parameters
Assert-TestResult $result 0 'успешно обновлён' 'update existing plugin'
if ((Get-FileHash $source).Hash -ne (Get-FileHash $pluginFile).Hash) { throw 'Updated DLL differs from source' }

$failureDestination = Join-Path $testRoot 'must-not-be-created'
$failureParameters = @{ SourceAssembly = (Join-Path $testRoot 'missing.dll'); PluginsPath = $failureDestination; GitExtensionsPath = $hostDirectory }
Assert-TestResult (Invoke-TestScript 'install-plugin.ps1' $failureParameters) 1 'не найден. Распакуйте' 'missing DLL'
$badDll = Join-Path $testRoot 'invalid.dll'
[IO.File]::WriteAllText($badDll, 'not a DLL')
$failureParameters.SourceAssembly = $badDll
Assert-TestResult (Invoke-TestScript 'install-plugin.ps1' $failureParameters) 1 'DLL повреждена' 'invalid DLL'
$failureParameters.SourceAssembly = $source
$failureParameters.GitExtensionsPath = Join-Path $testRoot 'missing-host'
Assert-TestResult (Invoke-TestScript 'install-plugin.ps1' $failureParameters) 1 'не найдена полная установка' 'missing Git Extensions'
$failureParameters.GitExtensionsPath = $hostDirectory
Assert-TestResult (Invoke-TestScript 'install-plugin.ps1' $failureParameters -Running) 1 'сейчас запущен' 'running Git Extensions'
if (Test-Path -LiteralPath $failureDestination) { throw 'Preflight failures created the destination directory' }

$lock = [IO.File]::Open($pluginFile, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
try {
    Assert-TestResult (Invoke-TestScript 'install-plugin.ps1' $parameters) 1 'не удалось записать DLL' 'locked DLL'
}
finally { $lock.Dispose() }
if ((Get-FileHash $source).Hash -ne (Get-FileHash $pluginFile).Hash) { throw 'Failed update damaged existing DLL' }
if (Get-ChildItem -LiteralPath $destination -Filter '*.tmp') { throw 'Temporary update file was not removed' }

Assert-TestResult (Invoke-TestScript 'uninstall-plugin.ps1' @{ PluginsPath = $destination } -Running) 1 'сейчас запущен' 'uninstall while Git Extensions runs'
if (-not (Test-Path -LiteralPath $pluginFile)) { throw 'Running-app check did not preserve plugin' }
Assert-TestResult (Invoke-TestScript 'uninstall-plugin.ps1' @{ PluginsPath = $destination }) 0 'успешно удалён' 'uninstall'
if ((Test-Path -LiteralPath $pluginFile) -or -not (Test-Path -LiteralPath $sentinel)) { throw 'Uninstaller removed the wrong files' }
Assert-TestResult (Invoke-TestScript 'uninstall-plugin.ps1' @{ PluginsPath = $destination }) 0 'уже удалён' 'repeat uninstall'

$emptyDestination = Join-Path $testRoot 'empty-after-uninstall'
$parameters.PluginsPath = $emptyDestination
Assert-TestResult (Invoke-TestScript 'install-plugin.ps1' $parameters) 0 'успешно установлен' 'install for empty-directory cleanup'
Assert-TestResult (Invoke-TestScript 'uninstall-plugin.ps1' @{ PluginsPath = $emptyDestination }) 0 'успешно удалён' 'remove empty plugin directory'
if (Test-Path -LiteralPath $emptyDestination) { throw 'Empty plugin directory was left behind' }
Write-Output 'PASS: installer and uninstaller tested using Windows PowerShell 5.1; real installation untouched.'
