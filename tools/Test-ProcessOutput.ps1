param(
    [string]$PluginAssembly = (Join-Path $PSScriptRoot '..\artifacts\Debug\GitExtensions.OneC.Ibcmd.dll'),
    [string]$GitExtensionsPath = (Split-Path -Parent (Get-Command GitExtensions.exe -ErrorAction Stop).Source)
)

$ErrorActionPreference = 'Stop'

# Run under PowerShell 7 using the same .NET major version as Git Extensions.
$taskDesktop = Get-ChildItem (Join-Path (Split-Path -Parent (Get-Command dotnet).Source) 'shared\Microsoft.WindowsDesktop.App') -Directory |
    Where-Object { ([version]$_.Name).Major -eq [Environment]::Version.Major } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if ($taskDesktop) {
    Add-Type -Path (Join-Path $taskDesktop.FullName 'System.Windows.Forms.dll')
} else {
    Add-Type -AssemblyName System.Windows.Forms
}
foreach ($taskDependency in @('GitExtensions.Extensibility', 'GitUIPluginInterfaces', 'System.ComponentModel.Composition')) {
    [Reflection.Assembly]::LoadFrom((Join-Path $GitExtensionsPath "$taskDependency.dll")) | Out-Null
}
$taskAssembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $PluginAssembly).Path)
$taskPlugin = $taskAssembly.GetType('GitExtensions.OneC.Ibcmd.OneCIbcmdPlugin')
$taskFlags = [Reflection.BindingFlags]'NonPublic,Static'
$taskLocalization = $taskAssembly.GetType('GitExtensions.OneC.Ibcmd.Localization')
$taskUi = $taskLocalization.GetMethod('Load', $taskFlags).Invoke($null, @())
$taskDecoder = $taskPlugin.GetNestedType('ProcessOutputDecoder', [Reflection.BindingFlags]::NonPublic)
$taskCodePages = @(65001)
foreach ($taskField in @('OemEncoding', 'AnsiEncoding')) {
    $taskCodePages += $taskDecoder.GetField($taskField, $taskFlags).GetValue($null).CodePage
}
$taskResultType = $taskPlugin.GetNestedType('CommandResultForm', [Reflection.BindingFlags]::NonPublic)
$taskSteps = [Array]::CreateInstance($taskPlugin.GetNestedType('CommandStep', [Reflection.BindingFlags]::NonPublic), 0)
$taskSamples = @(
    'Ошибка открытия информационной базы.',
    'Требуется аутентификация',
    'Пользователь Администратор не найден.',
    'Не удалось открыть файл C:\Базы\Узбекистан\1Cv8.1CD',
    'ERROR: ФАЙЛ НЕ НАЙДЕН',
    'Process finished: exit code -1',
    '',
    'Ошибка: ёж ЁЖ',
    ('Длинная ошибка: ' + ('русский текст ' * 200))
)
$taskCount = 0
foreach ($taskCodePage in ($taskCodePages | Select-Object -Unique)) {
    $taskEncoding = if ($taskCodePage -eq 65001) { [Text.Encoding]::UTF8 }
        else { [Text.CodePagesEncodingProvider]::Instance.GetEncoding($taskCodePage) }
    foreach ($taskSample in $taskSamples) {
        # Validate against what this code page can actually represent on this machine.
        $taskExpected = $taskEncoding.GetString($taskEncoding.GetBytes($taskSample))
        foreach ($taskLineEnding in @("`r`n", "`n", '')) {
            $taskForm = [Activator]::CreateInstance($taskResultType, [object[]]@($taskUi, 'Test', $taskSteps, $PWD.Path))
            try {
                $taskOutput = $taskResultType.GetField('_outputTextBox', [Reflection.BindingFlags]'NonPublic,Instance').GetValue($taskForm)
                $taskOutput.Clear()
                $taskBytes = $taskEncoding.GetBytes($taskExpected + $taskLineEnding)
                if ($taskCodePage -eq 65001 -and $taskSample -eq $taskSamples[0]) {
                    $taskBytes = [byte[]](239, 187, 191) + $taskBytes
                }
                $taskStream = [IO.MemoryStream]::new([byte[]]$taskBytes)
                try {
                    $taskRead = $taskResultType.GetMethod('ReadProcessOutputAsync', [Reflection.BindingFlags]'NonPublic,Instance').Invoke($taskForm, @($taskStream))
                    $taskRead.GetAwaiter().GetResult() | Out-Null
                }
                finally { $taskStream.Dispose() }
                $taskWanted = if ($taskExpected -eq '' -and $taskLineEnding -eq '') { '' }
                    else { $taskExpected + [Environment]::NewLine }
                if ($taskOutput.Text -cne $taskWanted -and
                    ($taskSample -ne 'Требуется аутентификация' -or $taskExpected -ne $taskSample)) {
                    throw "Incorrect output for code page $taskCodePage : $taskSample"
                }
                if ($taskSample -eq 'Требуется аутентификация' -and $taskExpected -eq $taskSample) {
                    $taskDetected = $taskResultType.GetField('_authenticationPromptDetected', [Reflection.BindingFlags]'NonPublic,Instance').GetValue($taskForm)
                    if (-not $taskDetected -or -not $taskOutput.Text.StartsWith($taskExpected)) {
                        throw "Authentication prompt not recognized for code page $taskCodePage"
                    }
                }
                $taskCount++
            }
            finally { $taskForm.Dispose() }
        }
    }
}

# A UTF-8 BOM must not cause the raw reader to decode early and lose the original bytes.
$taskRawBom = [Text.Encoding]::Latin1.GetString([byte[]](239, 187, 191) + [Text.Encoding]::UTF8.GetBytes('Ошибка открытия базы.'))
$taskBomText = $taskDecoder.GetMethod('DecodeLine').Invoke($null, @($taskRawBom))
if ($taskBomText -cne 'Ошибка открытия базы.') { throw 'UTF-8 BOM decoding failed' }
Write-Output "PASS: $taskCount stream cases and UTF-8 BOM; code pages: $($taskCodePages -join ', ')"
