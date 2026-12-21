using namespace System.Windows.Forms

param(
    [string]$PluginAssembly = (Join-Path $PSScriptRoot '..\artifacts\Debug\GitExtensions.OneC.Ibcmd.dll'),
    [string]$GitExtensionsPath = $env:GITEXTENSIONS_PATH
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
foreach ($dependency in 'GitExtensions.Extensibility', 'GitUIPluginInterfaces', 'System.ComponentModel.Composition') {
    [void][Reflection.Assembly]::LoadFrom((Join-Path $GitExtensionsPath "$dependency.dll"))
}
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $PluginAssembly).Path)
$plugin = $assembly.GetType('GitExtensions.OneC.Ibcmd.OneCIbcmdPlugin', $true)
$localization = $assembly.GetType('GitExtensions.OneC.Ibcmd.Localization', $true)
$settingType = $assembly.GetType('GitExtensions.OneC.Ibcmd.LanguageSetting', $true)
$flags = [Reflection.BindingFlags]'NonPublic,Instance'
$constructor = $localization.GetConstructors($flags)[0]
$preference = Join-Path ([IO.Path]::GetTempPath()) ("language-" + [guid]::NewGuid() + ".txt")

# Exercise the real settings control, including reopening it after each save.
try {
    $expected = 'system'
    foreach ($next in 'en', 'ru', 'system') {
        $setting = $settingType.GetConstructors($flags)[0].Invoke(@([string]$preference))
        $binding = $setting.CreateControlBinding()
        $control = $binding.GetControl()
        try {
            $binding.LoadSetting($null)
            if ($control.SelectedItem.Code -cne $expected) { throw "Expected saved choice $expected" }
            if ($control.DropDownStyle -ne 'DropDownList') { throw 'Language must be a fixed choice' }
            $control.SelectedItem = $control.Items | Where-Object Code -eq $next
            $binding.SaveSetting($null)
            if ([IO.File]::ReadAllText($preference) -cne $next) { throw "Choice not saved: $next" }
            $expected = $next
        }
        finally { $control.Dispose() }
    }
    foreach ($invalid in '', '   ', 'unknown-language') {
        [IO.File]::WriteAllText($preference, $invalid)
        $read = $localization.GetMethod('ReadPreference', [Reflection.BindingFlags]'NonPublic,Static')
        if ($read.Invoke($null, @([string]$preference)) -cne 'system') { throw "Invalid preference '$invalid' must reset to System" }
    }
}
finally {
    if (Test-Path -LiteralPath $preference) { Remove-Item -LiteralPath $preference }
}

foreach ($case in @(
    @('system', 'en-GB', 'Import and apply'),
    @('system', 'ru-RU', 'Загрузить и применить'),
    @('system', '', 'Загрузить и применить'),
    @('ru', 'en-US', 'Загрузить и применить'),
    @('en', 'ru-RU', 'Import and apply')
)) {
    $ui = $constructor.Invoke(@($case[0], [Globalization.CultureInfo]::GetCultureInfo($case[1])))
    $title = $localization.GetProperty('Item', $flags).GetValue($ui, @('ImportTitle'))
    if ($title -cne $case[2]) { throw "Incorrect title for $case" }
}

# Inspect controls in the compiled plugin without opening a repository or executing commands.
function Get-ChildControls([Control]$Parent) {
    foreach ($child in $Parent.Controls) {
        $child
        Get-ChildControls $child
    }
}

function New-PluginFixture([string]$TypeName, [object[]]$Arguments) {
    $type = $plugin.GetNestedType($TypeName, [Reflection.BindingFlags]::NonPublic)
    [Activator]::CreateInstance($type, $Arguments)
}

$configuration = New-PluginFixture OneCConfiguration @('C:\Demo', 'C:\Repo\src', 'C:\1C', '', '', 'C:\Repo')
$filter = New-PluginFixture RepositoryInfobaseFilter @($false, '')
$saved = [Collections.Generic.Dictionary[string,string]]::new()
$getOperation = $plugin.GetMethod('GetOperation', [Reflection.BindingFlags]'NonPublic,Static')
$commands = @{}

function Test-OperationPicker($Ui, $Strings, [string]$Kind, [bool]$Empty) {
    $bases = [Array]::CreateInstance($plugin.GetNestedType('OneCInfobase', 'NonPublic'), [int](!$Empty))
    if (!$Empty) {
        $bases[0] = New-PluginFixture OneCInfobase @('Demo', $configuration.DatabasePath, '/')
    }
    $branches = New-PluginFixture GitBranches @('', [string[]]@())
    $picker = New-PluginFixture OperationPickerForm @($Ui, $configuration, $bases, $branches, $saved, $saved, $filter)
    try {
        $picker.Opacity = 0
        $picker.Show()
        $picker.Width = $picker.MinimumSize.Width
        $tabs = $picker.Controls | Where-Object { $_ -is [TabControl] }
        $tabs.SelectedIndex = if ($Kind -eq 'Import') { 0 } else { 1 }
        $page = $tabs.SelectedTab
        $controls = @(Get-ChildControls $page)
        $button = $controls | Where-Object { $_ -is [Button] }
        if ($picker.Text -cne $Strings.PluginName -or $page.Text -cne $Strings["${Kind}Tab"] -or
            $button.Text -cne $Strings["${Kind}Button"] -or $button.Enabled -eq $Empty) {
            throw "$Kind picker has incorrect captions or button state (empty: $Empty)"
        }
        $directions = if ($Kind -eq 'Import') { 'FromBranch', 'ToBase' } else { 'FromBase', 'ToBranch' }
        foreach ($key in $directions + @("${Kind}Settings", 'Repository', 'CurrentBranch', 'GroupFilter', 'User', 'Password', 'Authorization')) {
            if ($controls.Text -cnotcontains $Strings[$key]) { throw "$Kind missing caption: $key" }
        }
        if ($Empty) {
            $placeholder = $controls | Where-Object { $_ -is [ComboBox] -and $_.Text -ceq $Strings.NoInfobases }
            if (!$placeholder -or $placeholder.Enabled) { throw "$Kind missing disabled infobase placeholder" }
            $textWidth = [TextRenderer]::MeasureText($placeholder.Text, $placeholder.Font).Width
            if ($textWidth + [SystemInformation]::VerticalScrollBarWidth -gt $placeholder.Width) {
                throw "$Kind infobase placeholder is clipped at minimum width"
            }
            return
        }

        # A click only confirms the selection. Never call Execute or start 1C.
        $button.PerformClick()
        if ($picker.SelectedOperation.ToString() -cne $Kind -or $null -ne $picker.SelectedBranch) {
            throw "$Kind selected the wrong operation or used the placeholder as a branch"
        }
        $operation = $getOperation.Invoke($null, @($configuration, $picker.SelectedOperation, $Ui))
        if ($operation.Title -cne $Strings["${Kind}Title"] -or $operation.Steps[0].Title -cne $Strings["${Kind}Step"]) {
            throw "$Kind has an incorrect operation or step title"
        }
        if ($operation.Steps[0].Arguments -notlike "infobase config $Kind *") { throw "Unexpected command for $Kind" }
        $plan = @($operation.Steps | ForEach-Object { "$($_.Command) $($_.Arguments)" })
        if ($commands.ContainsKey($Kind) -and (Compare-Object $commands[$Kind] $plan -SyncWindow 0 -CaseSensitive)) {
            throw "$Kind commands changed with the language"
        }
        $commands[$Kind] = $plan
    }
    finally { $picker.Dispose() }
}

function Test-ResultWindow($Ui, $Strings) {
    # Simulate completion with no executable steps or real processes.
    $steps = [Array]::CreateInstance($plugin.GetNestedType('CommandStep', 'NonPublic'), 0)
    $form = New-PluginFixture CommandResultForm @($Ui, $Strings.ImportTitle, $steps, $configuration.WorkingDirectory)
    try {
        $controls = @(Get-ChildControls $form)
        $output = $controls | Where-Object { $_ -is [TextBox] }
        if (!$form.Text.Contains($Strings.ImportTitle) -or !$form.Text.EndsWith($Strings.Running) -or
            $controls.Text -cnotcontains $Strings.Stop -or $controls.Text -cnotcontains $Strings.Close) {
            throw 'Unexpected result window captions'
        }
        if ($output.Lines[0] -cne ($Strings.WorkingDirectory -f $configuration.WorkingDirectory)) {
            throw 'Incorrect working directory in the output'
        }
        $finish = $form.GetType().GetMethod('MarkFinished', $flags)
        foreach ($code in 0, 17) {
            $status = if ($code -eq 0) { $Strings.Success } else { $Strings.Error }
            $output.Clear()
            $finish.Invoke($form, @($code))
            if (!$form.Text.EndsWith($status) -or $output.Lines -cnotcontains ($Strings.ExitCode -f $code)) {
                throw "Incorrect status or exit message for code $code"
            }
        }
    }
    finally { $form.Dispose() }
}

# Check the compiled resources so both build paths can be tested.
$reference = $null
foreach ($language in $localization.GetField('Languages', [Reflection.BindingFlags]'NonPublic,Static').GetValue($null)) {
    if ($language.Code -eq 'system') { continue }
    $name = "GitExtensions.OneC.Ibcmd.Resources.Strings_$($language.Code).resources"
    $reader = [Resources.ResourceReader]::new($assembly.GetManifestResourceStream($name))
    $strings = @{}
    try {
        $signature = foreach ($entry in $reader.GetEnumerator()) {
            if ([string]::IsNullOrWhiteSpace($entry.Value)) { throw "Empty translation: $($entry.Key)" }
            $strings[$entry.Key] = $entry.Value
            $entry.Key + '=' + (([regex]::Matches($entry.Value, '\{\d+\}').Value | Sort-Object) -join ',')
        }
        if ($null -eq $reference) { $reference = $signature }
        elseif (Compare-Object $reference $signature -CaseSensitive) { throw "Keys or placeholders differ in $name" }
    }
    finally { $reader.Dispose() }
    $ui = $constructor.Invoke(@($language.Code, [Globalization.CultureInfo]::InvariantCulture))
    foreach ($kind in 'Import', 'Export') {
        Test-OperationPicker $ui $strings $kind $true
        Test-OperationPicker $ui $strings $kind $false
    }
    Test-ResultWindow $ui $strings
    Write-Output "PASS: $($language.Code) import and export with and without infobases, success and error messages."
}
Write-Output "PASS: language preferences, regional fallback and $($reference.Count) translation keys."
