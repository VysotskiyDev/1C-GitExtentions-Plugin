param(
    [string]$SourceAssembly = "",
    [string]$PluginsPath = "$env:LOCALAPPDATA\GitExtensions\UserPlugins\GitExtensions.OneC.Ibcmd"
)

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path

if ([string]::IsNullOrWhiteSpace($SourceAssembly)) {
    $localAssembly = Join-Path $root "GitExtensions.OneC.Ibcmd.dll"
    $builtAssembly = Join-Path $root "artifacts\Debug\GitExtensions.OneC.Ibcmd.dll"

    if (Test-Path -LiteralPath $localAssembly) {
        $SourceAssembly = $localAssembly
    }
    else {
        $SourceAssembly = $builtAssembly
    }
}

$resolvedSource = Resolve-Path -LiteralPath $SourceAssembly
New-Item -ItemType Directory -Force -Path $PluginsPath | Out-Null

try {
    Copy-Item -LiteralPath $resolvedSource -Destination $PluginsPath -Force
}
catch [System.IO.IOException] {
    Write-Error "Cannot replace plugin DLL. Close Git Extensions completely and run .\install-plugin.ps1 again."
    throw
}

Write-Host "Installed to: $PluginsPath"
Write-Host "Restart Git Extensions, then open Plugins -> 1C tools."
