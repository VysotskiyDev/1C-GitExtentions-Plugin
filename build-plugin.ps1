param(
    [string]$GitExtensionsPath = $env:GITEXTENSIONS_PATH,
    [string]$Configuration = "Debug"
)

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$projectDir = Join-Path $root "src\GitExtensions.OneC.Ibcmd"
$outputDir = Join-Path $root "artifacts\$Configuration"
$sources = (Get-ChildItem -LiteralPath $projectDir -Filter '*.cs' -File).FullName
$iconResource = Join-Path $projectDir "Resources\Icons\onec-tools-icon.ico"
$importArrowResource = Join-Path $projectDir "Resources\Icons\import-arrow.png"
$exportArrowResource = Join-Path $projectDir "Resources\Icons\export-arrow.png"
$assembly = Join-Path $outputDir "GitExtensions.OneC.Ibcmd.dll"
$project = [xml](Get-Content -LiteralPath (Join-Path $projectDir 'GitExtensions.OneC.Ibcmd.csproj') -Raw)
$pluginVersion = [string]$project.Project.PropertyGroup.Version
if ($pluginVersion -notmatch '^\d+\.\d+\.\d+$') {
    throw 'Set a numeric Major.Minor.Patch version in the plugin project before building.'
}

function Resolve-GitExtensionsPath {
    param([string]$ConfiguredPath)

    $candidates = @()
    if (-not [string]::IsNullOrWhiteSpace($ConfiguredPath)) {
        $candidates += $ConfiguredPath
    }

    $gitExtensionsCommand = Get-Command "GitExtensions.exe" -ErrorAction SilentlyContinue
    if ($gitExtensionsCommand) {
        $candidates += Split-Path -Parent $gitExtensionsCommand.Source
    }

    if (-not [string]::IsNullOrWhiteSpace($env:ProgramFiles)) {
        $candidates += Join-Path $env:ProgramFiles "Git Extensions"
        $candidates += Join-Path $env:ProgramFiles "GitExtensions"
    }

    $programFilesX86 = [Environment]::GetEnvironmentVariable("ProgramFiles(x86)")
    if (-not [string]::IsNullOrWhiteSpace($programFilesX86)) {
        $candidates += Join-Path $programFilesX86 "Git Extensions"
    }

    if (-not [string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
        $candidates += Join-Path $env:LOCALAPPDATA "Programs\Git Extensions"
    }

    foreach ($candidate in $candidates | Select-Object -Unique) {
        if ([string]::IsNullOrWhiteSpace($candidate)) {
            continue
        }

        $extensibilityAssembly = Join-Path $candidate "GitExtensions.Extensibility.dll"
        $pluginInterfacesAssembly = Join-Path $candidate "GitUIPluginInterfaces.dll"
        if ((Test-Path -LiteralPath $extensibilityAssembly) -and
            (Test-Path -LiteralPath $pluginInterfacesAssembly)) {
            return $candidate
        }
    }

    throw "Git Extensions assemblies were not found. Pass -GitExtensionsPath or set GITEXTENSIONS_PATH to the Git Extensions install directory."
}

$resolvedGitExtensionsPath = Resolve-GitExtensionsPath $GitExtensionsPath

function Get-LatestDirectory {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        throw "Directory was not found: $Path"
    }

    $directory = Get-ChildItem -LiteralPath $Path -Directory |
        Sort-Object { [version]($_.Name -replace '-.*$', '') } -Descending |
        Select-Object -First 1

    if (-not $directory) {
        throw "No version directory was found in: $Path"
    }

    return $directory.FullName
}

function Get-TargetRuntimeVersion {
    param([string]$GitExtensionsPath)

    $runtimeConfigPath = Join-Path $GitExtensionsPath "GitExtensions.runtimeconfig.json"
    if (-not (Test-Path -LiteralPath $runtimeConfigPath)) {
        return $null
    }

    $runtimeConfig = Get-Content -LiteralPath $runtimeConfigPath -Raw | ConvertFrom-Json
    $windowsDesktopFramework = $runtimeConfig.runtimeOptions.frameworks |
        Where-Object { $_.name -eq "Microsoft.WindowsDesktop.App" } |
        Select-Object -First 1

    return $windowsDesktopFramework.version
}

function Get-BestMatchingDirectory {
    param(
        [string]$Path,
        [string]$Version
    )

    if ([string]::IsNullOrWhiteSpace($Version)) {
        return Get-LatestDirectory $Path
    }

    $targetVersion = [version]$Version
    $matchingDirectory = Get-ChildItem -LiteralPath $Path -Directory |
        Where-Object {
            $candidateVersion = [version]($_.Name -replace '-.*$', '')
            $candidateVersion.Major -eq $targetVersion.Major -and
                $candidateVersion.Minor -eq $targetVersion.Minor
        } |
        Sort-Object { [version]($_.Name -replace '-.*$', '') } -Descending |
        Select-Object -First 1

    if ($matchingDirectory) {
        return $matchingDirectory.FullName
    }

    return Get-LatestDirectory $Path
}

function Get-ManagedReference {
    param([string]$Path)

    Get-ChildItem -LiteralPath $Path -Filter "*.dll" | Where-Object {
        try {
            [Reflection.AssemblyName]::GetAssemblyName($_.FullName) | Out-Null
            $true
        }
        catch {
            $false
        }
    } | ForEach-Object { "/reference:$($_.FullName)" }
}

$dotnetCommand = Get-Command "dotnet" -ErrorAction Stop
$dotnetRoot = Split-Path -Parent $dotnetCommand.Source
$sdkPath = Get-LatestDirectory (Join-Path $dotnetRoot "sdk")
$targetRuntimeVersion = Get-TargetRuntimeVersion $resolvedGitExtensionsPath
$netRuntime = Get-BestMatchingDirectory (Join-Path $dotnetRoot "shared\Microsoft.NETCore.App") $targetRuntimeVersion
$desktopRuntime = Get-BestMatchingDirectory (Join-Path $dotnetRoot "shared\Microsoft.WindowsDesktop.App") $targetRuntimeVersion
$csc = Join-Path $sdkPath "Roslyn\bincore\csc.dll"

if (-not (Test-Path -LiteralPath $csc)) {
    throw "C# compiler was not found: $csc"
}

New-Item -ItemType Directory -Force -Path $outputDir | Out-Null
$versionSource = Join-Path $outputDir 'AssemblyVersion.g.cs'
$versionAttributes = @"
[assembly: System.Reflection.AssemblyVersion("$pluginVersion.0")]
[assembly: System.Reflection.AssemblyFileVersion("$pluginVersion.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("$pluginVersion")]
"@
[IO.File]::WriteAllText($versionSource, $versionAttributes)

# Compile string-only .resx files into the main DLL, matching the SDK build.
$translations = foreach ($file in Get-ChildItem (Join-Path $projectDir 'Resources\Strings_*.resx')) {
    $resource = Join-Path $outputDir ($file.BaseName + '.resources')
    $writer = [Resources.ResourceWriter]::new($resource)
    try {
        $document = [xml][IO.File]::ReadAllText($file.FullName)
        foreach ($entry in $document.root.data) {
            $writer.AddResource([string]$entry.name, [string]$entry.value)
        }
    }
    finally {
        $writer.Dispose()
    }
    "/resource:$resource,GitExtensions.OneC.Ibcmd.Resources.$($file.BaseName).resources"
}

$refs = @()
$refs += Get-ManagedReference $netRuntime
$refs += Get-ManagedReference $desktopRuntime
$refs += "/reference:$(Join-Path $resolvedGitExtensionsPath 'GitExtensions.Extensibility.dll')"
$refs += "/reference:$(Join-Path $resolvedGitExtensionsPath 'GitUIPluginInterfaces.dll')"
$refs += "/reference:$(Join-Path $resolvedGitExtensionsPath 'System.ComponentModel.Composition.dll')"
$optimizationFlag = if ($Configuration -eq 'Release') { '/optimize+' } else { '/optimize-' }

# Long SDK paths can exceed the Windows command line limit.
$referenceFile = Join-Path $outputDir 'references.rsp'
[IO.File]::WriteAllLines($referenceFile, [string[]]($refs | ForEach-Object { '"' + $_ + '"' }))

& dotnet $csc `
    /target:library `
    /langversion:9 `
    /nullable:enable `
    /nologo `
    $optimizationFlag `
    /out:$assembly `
    "/resource:$iconResource,GitExtensions.OneC.Ibcmd.Resources.Icons.onec-tools-icon.ico" `
    "/resource:$importArrowResource,GitExtensions.OneC.Ibcmd.Resources.Icons.import-arrow.png" `
    "/resource:$exportArrowResource,GitExtensions.OneC.Ibcmd.Resources.Icons.export-arrow.png" `
    "@$referenceFile" `
    $translations `
    $sources `
    $versionSource

if ($LASTEXITCODE -ne 0) {
    throw "Build failed with exit code $LASTEXITCODE"
}

Write-Host "Built: $assembly"
