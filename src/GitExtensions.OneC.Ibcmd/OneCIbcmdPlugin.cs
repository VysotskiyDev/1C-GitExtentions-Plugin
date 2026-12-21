using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Plugins;
using GitExtensions.Extensibility.Settings;

namespace GitExtensions.OneC.Ibcmd
{

[Export(typeof(IGitPlugin))]
public sealed class OneCIbcmdPlugin : GitPluginBase, IGitPluginForRepository
{
    private const string PluginIconResourceName = "GitExtensions.OneC.Ibcmd.Resources.Icons.onec-tools-icon.ico";
    private const string ImportArrowResourceName = "GitExtensions.OneC.Ibcmd.Resources.Icons.import-arrow.png";
    private const string ExportArrowResourceName = "GitExtensions.OneC.Ibcmd.Resources.Icons.export-arrow.png";

    private const string PlatformBinPathKey = "onec.platform.bin.path";
    private const string ConfigurationFilePathKey = "onec.configuration.file.path";

    public OneCIbcmdPlugin()
        : base(hasSettings: true)
    {
        Id = new Guid("D54F3A5B-4165-43C9-97B8-211887B3E671");
        UpdateMetadata(Localization.Load());
        Icon = LoadPluginMenuImage();
    }

    private void UpdateMetadata(Localization ui)
    {
        Name = ui["PluginName"];
        Description = ui["Description"];
    }

    public override IEnumerable<ISetting> GetSettings()
    {
        var ui = Localization.Load();
        UpdateMetadata(ui);
        yield return new LanguageSetting(Localization.PreferencePath);
        yield return new StringSetting(PlatformBinPathKey, ui["PlatformPath"], string.Empty);
        yield return new StringSetting(ConfigurationFilePathKey, ui["ConfigurationPath"], string.Empty);
    }

    public override bool Execute(GitUIEventArgs args)
    {
        var ui = Localization.Load();
        UpdateMetadata(ui);
        var repositoryPath = args.GitModule?.WorkingDir ?? string.Empty;
        var configuration = GetConfiguration(repositoryPath);
        var discoveredInfobases = DiscoverFileInfobases();
        var branches = DiscoverGitBranches(configuration.WorkingDirectory);
        var savedUserNames = LoadSavedUserNames();
        var savedBranchInfobases = LoadSavedBranchInfobases();
        var repositoryInfobaseFilters = LoadRepositoryInfobaseFilters();
        var repositoryFilter = GetRepositoryInfobaseFilter(configuration.WorkingDirectory, repositoryInfobaseFilters);

        using var picker = new OperationPickerForm(ui, configuration, discoveredInfobases, branches, savedUserNames, savedBranchInfobases, repositoryFilter);
        if (picker.ShowDialog(args.OwnerForm) != DialogResult.OK || picker.SelectedOperation is null)
        {
            return false;
        }

        SaveInfobaseUserName(picker.SelectedDatabasePath ?? configuration.DatabasePath, picker.SelectedUserName ?? string.Empty);
        SaveBranchInfobase(picker.SelectedBranch, picker.SelectedDatabasePath ?? configuration.DatabasePath);
        SaveRepositoryInfobaseFilter(
            configuration.WorkingDirectory,
            new RepositoryInfobaseFilter(picker.GroupFilterEnabled, picker.SelectedGroupPath ?? string.Empty));

        configuration = new OneCConfiguration(
            picker.SelectedDatabasePath ?? configuration.DatabasePath,
            configuration.SourcePath,
            configuration.PlatformBinPath,
            picker.SelectedUserName ?? string.Empty,
            picker.SelectedPassword ?? string.Empty,
            configuration.WorkingDirectory);
        var operation = GetOperation(configuration, picker.SelectedOperation.Value, ui);
        operation = AddBranchCheckoutIfNeeded(operation, branches.CurrentBranch, picker.SelectedBranch, ui);

        try
        {
            using var form = new CommandResultForm(ui, operation.Title, operation.Steps, configuration.WorkingDirectory);
            form.ShowDialog(args.OwnerForm);
            return form.ExitCode == 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show(args.OwnerForm, ex.Message, Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private enum OperationKind { Import, Export }

    private static OneCOperation AddBranchCheckoutIfNeeded(OneCOperation operation, string currentBranch, string? selectedBranch, Localization ui)
    {
        if (string.IsNullOrWhiteSpace(selectedBranch) ||
            string.IsNullOrWhiteSpace(currentBranch) ||
            string.Equals(selectedBranch, currentBranch, StringComparison.Ordinal))
        {
            return operation;
        }

        var steps = new List<CommandStep>
        {
            new CommandStep(ui.Format("Checkout", selectedBranch), "git", $"checkout {Quote(selectedBranch)}")
        };
        steps.AddRange(operation.Steps);

        return operation with { Steps = steps };
    }

    private OneCConfiguration GetConfiguration(string repositoryPath)
    {
        var settings = Settings;
        var workingDirectory = Directory.Exists(repositoryPath) ? repositoryPath : Environment.CurrentDirectory;
        var configuredPlatformBinPath = ExpandPath(settings.GetString(PlatformBinPathKey, string.Empty), repositoryPath);
        var configuredConfigurationFilePath = settings.GetString(ConfigurationFilePathKey, string.Empty);
        return new OneCConfiguration(
            string.Empty,
            ResolveConfigurationSourcePath(workingDirectory, configuredConfigurationFilePath),
            ResolvePlatformBinPath(configuredPlatformBinPath),
            string.Empty,
            string.Empty,
            workingDirectory);
    }

    private static OneCOperation GetOperation(OneCConfiguration configuration, OperationKind kind, Localization ui)
    {
        var ibcmdAuthArguments = BuildIbcmdAuthArguments(configuration);
        var designerAuthArguments = BuildDesignerAuthArguments(configuration);
        var ibcmdPath = ResolvePlatformExecutablePath(configuration.PlatformBinPath, "ibcmd.exe");
        var designerPath = ResolvePlatformExecutablePath(configuration.PlatformBinPath, "1cv8.exe");
        if (kind == OperationKind.Export)
        {
            return new OneCOperation(
                ui["ExportTitle"],
                ui["ExportDescription"],
                new[]
                {
                    new CommandStep(
                        ui["ExportStep"],
                        ibcmdPath,
                        $"infobase config export --database-path {Quote(configuration.DatabasePath)} --sync --force {ibcmdAuthArguments} {Quote(configuration.SourcePath)}")
                });
        }

        return new OneCOperation(
            ui["ImportTitle"],
            ui["ImportDescription"],
            new[]
            {
                new CommandStep(
                    ui["ImportStep"],
                    ibcmdPath,
                    $"infobase config import --database-path {Quote(configuration.DatabasePath)} {ibcmdAuthArguments} {Quote(configuration.SourcePath)}"),
                new CommandStep(
                    ui["ApplyStep"],
                    ibcmdPath,
                    $"infobase config apply --database-path {Quote(configuration.DatabasePath)} {ibcmdAuthArguments} --force --session-terminate \"force\""),
                new CommandStep(
                    ui["DesignerStep"],
                    designerPath,
                    $"DESIGNER /F {Quote(configuration.DatabasePath)} {designerAuthArguments}",
                    WaitForExit: false)
            });
    }

    private static string BuildIbcmdAuthArguments(OneCConfiguration configuration)
    {
        if (string.IsNullOrWhiteSpace(configuration.UserName))
        {
            return string.Empty;
        }

        return $"-u {Quote(configuration.UserName)} -P {Quote(configuration.Password)}";
    }

    private static string BuildDesignerAuthArguments(OneCConfiguration configuration)
    {
        if (string.IsNullOrWhiteSpace(configuration.UserName))
        {
            return string.Empty;
        }

        return $"--user {Quote(configuration.UserName)} --password {Quote(configuration.Password)}";
    }

    private static string ExpandPath(string value, string repositoryPath)
    {
        return value.Replace("{repo}", repositoryPath.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveConfigurationSourcePath(string workingDirectory, string configuredConfigurationFilePath)
    {
        if (string.IsNullOrWhiteSpace(configuredConfigurationFilePath))
        {
            return workingDirectory;
        }

        var configuredPath = ExpandPath(configuredConfigurationFilePath.Trim(), workingDirectory);
        var resolvedPath = Path.IsPathRooted(configuredPath)
            ? configuredPath
            : Path.Combine(workingDirectory, configuredPath);

        if (Directory.Exists(resolvedPath))
        {
            return resolvedPath;
        }

        return string.Equals(Path.GetFileName(resolvedPath), "configuration.xml", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(resolvedPath) ?? workingDirectory
            : resolvedPath;
    }

    private static string ResolvePlatformExecutablePath(string platformBinPath, string executableName)
    {
        if (!string.IsNullOrWhiteSpace(platformBinPath))
        {
            return Path.Combine(platformBinPath.Trim().TrimEnd('\\', '/'), executableName);
        }

        return FindExecutablePathInPath(executableName) ?? executableName;
    }

    private static string ResolvePlatformBinPath(string configuredPlatformBinPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPlatformBinPath))
        {
            return configuredPlatformBinPath;
        }

        return FindExecutableDirectoryInPath("ibcmd.exe")
            ?? FindExecutableDirectoryInPath("1cv8.exe")
            ?? string.Empty;
    }

    private static string? FindExecutableDirectoryInPath(string executableName)
    {
        var executablePath = FindExecutablePathInPath(executableName);
        return string.IsNullOrWhiteSpace(executablePath) ? null : Path.GetDirectoryName(executablePath);
    }

    private static string? FindExecutablePathInPath(string executableName)
    {
        foreach (var pathEnvironmentVariable in GetPathEnvironmentVariables())
        {
            if (string.IsNullOrWhiteSpace(pathEnvironmentVariable))
            {
                continue;
            }

            foreach (var rawDirectory in pathEnvironmentVariable.Split(Path.PathSeparator))
            {
                var directory = Environment.ExpandEnvironmentVariables(rawDirectory.Trim().Trim('"'));
                if (string.IsNullOrWhiteSpace(directory))
                {
                    continue;
                }

                try
                {
                    var executablePath = Path.Combine(directory, executableName);
                    if (File.Exists(executablePath))
                    {
                        return executablePath;
                    }
                }
                catch
                {
                    // Ignore malformed PATH entries.
                }
            }
        }

        return null;
    }

    private static IEnumerable<string?> GetPathEnvironmentVariables()
    {
        yield return Environment.GetEnvironmentVariable("PATH");
        yield return Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User);
        yield return Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine);
    }

    private static string Quote(string value)
    {
        return string.IsNullOrEmpty(value) ? "\"\"" : $"\"{value.Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
    }

    private static void ApplyPluginIcon(Form form)
    {
        var icon = LoadPluginIcon();
        if (icon is null)
        {
            return;
        }

        form.Icon = icon;
        form.ShowIcon = true;
    }

    private static Icon? LoadPluginIcon()
    {
        var assembly = typeof(OneCIbcmdPlugin).Assembly;
        using var stream = assembly.GetManifestResourceStream(PluginIconResourceName);
        if (stream is null)
        {
            return null;
        }

        using var icon = new Icon(stream);
        return (Icon)icon.Clone();
    }

    private static Image? LoadPluginMenuImage()
    {
        var assembly = typeof(OneCIbcmdPlugin).Assembly;
        using var stream = assembly.GetManifestResourceStream(PluginIconResourceName);
        if (stream is null)
        {
            return null;
        }

        using var icon = new Icon(stream, 16, 16);
        return icon.ToBitmap();
    }

    private static Image? LoadEmbeddedImage(string resourceName)
    {
        var assembly = typeof(OneCIbcmdPlugin).Assembly;
        using var stream = assembly.GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            return null;
        }

        using var image = Image.FromStream(stream);
        return (Image)image.Clone();
    }

    private static Dictionary<string, string> LoadSavedUserNames()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var path = GetSavedUserNamesPath();
        if (!File.Exists(path))
        {
            return result;
        }

        foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
        {
            var parts = line.Split(new[] { '\t' }, 2);
            if (parts.Length != 2)
            {
                continue;
            }

            var databasePath = DecodeSettingValue(parts[0]);
            var userName = DecodeSettingValue(parts[1]);
            if (!string.IsNullOrWhiteSpace(databasePath))
            {
                result[NormalizeDatabasePath(databasePath)] = userName;
            }
        }

        return result;
    }

    private static void SaveInfobaseUserName(string databasePath, string userName)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            return;
        }

        var savedUserNames = LoadSavedUserNames();
        var normalizedDatabasePath = NormalizeDatabasePath(databasePath);
        if (string.IsNullOrWhiteSpace(userName))
        {
            savedUserNames.Remove(normalizedDatabasePath);
        }
        else
        {
            savedUserNames[normalizedDatabasePath] = userName;
        }

        var path = GetSavedUserNamesPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? string.Empty);
        var lines = new List<string>();
        foreach (var savedUserName in savedUserNames)
        {
            lines.Add($"{EncodeSettingValue(savedUserName.Key)}\t{EncodeSettingValue(savedUserName.Value)}");
        }

        File.WriteAllLines(path, lines, Encoding.UTF8);
    }

    private static string GetSavedUserNamesPath()
    {
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "GitExtensions.OneC.Ibcmd",
            "infobase-users.txt");
    }

    private static Dictionary<string, string> LoadSavedBranchInfobases()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var path = GetSavedBranchInfobasesPath();
        if (!File.Exists(path))
        {
            return result;
        }

        foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
        {
            var parts = line.Split(new[] { '\t' }, 2);
            if (parts.Length != 2)
            {
                continue;
            }

            var branch = DecodeSettingValue(parts[0]);
            var databasePath = DecodeSettingValue(parts[1]);
            if (!string.IsNullOrWhiteSpace(branch) && !string.IsNullOrWhiteSpace(databasePath))
            {
                result[branch] = NormalizeDatabasePath(databasePath);
            }
        }

        return result;
    }

    private static void SaveBranchInfobase(string? branch, string databasePath)
    {
        if (string.IsNullOrWhiteSpace(branch) ||
            string.IsNullOrWhiteSpace(databasePath))
        {
            return;
        }

        var savedBranchInfobases = LoadSavedBranchInfobases();
        savedBranchInfobases[branch] = NormalizeDatabasePath(databasePath);

        var path = GetSavedBranchInfobasesPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? string.Empty);
        var lines = new List<string>();
        foreach (var savedBranchInfobase in savedBranchInfobases)
        {
            lines.Add($"{EncodeSettingValue(savedBranchInfobase.Key)}\t{EncodeSettingValue(savedBranchInfobase.Value)}");
        }

        File.WriteAllLines(path, lines, Encoding.UTF8);
    }

    private static string GetSavedBranchInfobasesPath()
    {
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "GitExtensions.OneC.Ibcmd",
            "branch-infobases.txt");
    }

    private static Dictionary<string, RepositoryInfobaseFilter> LoadRepositoryInfobaseFilters()
    {
        var result = new Dictionary<string, RepositoryInfobaseFilter>(StringComparer.OrdinalIgnoreCase);
        var path = GetRepositoryInfobaseFiltersPath();
        if (!File.Exists(path))
        {
            return result;
        }

        foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
        {
            var parts = line.Split(new[] { '\t' }, 3);
            if (parts.Length != 3)
            {
                continue;
            }

            var repositoryPath = DecodeSettingValue(parts[0]);
            var enabled = string.Equals(DecodeSettingValue(parts[1]), "1", StringComparison.Ordinal);
            var groupPath = DecodeSettingValue(parts[2]);
            if (!string.IsNullOrWhiteSpace(repositoryPath))
            {
                result[NormalizeRepositoryPath(repositoryPath)] = new RepositoryInfobaseFilter(enabled, groupPath);
            }
        }

        return result;
    }

    private static RepositoryInfobaseFilter GetRepositoryInfobaseFilter(
        string repositoryPath,
        IReadOnlyDictionary<string, RepositoryInfobaseFilter> repositoryInfobaseFilters)
    {
        return repositoryInfobaseFilters.TryGetValue(NormalizeRepositoryPath(repositoryPath), out var filter)
            ? filter
            : new RepositoryInfobaseFilter(false, string.Empty);
    }

    private static void SaveRepositoryInfobaseFilter(string repositoryPath, RepositoryInfobaseFilter filter)
    {
        if (string.IsNullOrWhiteSpace(repositoryPath))
        {
            return;
        }

        var repositoryInfobaseFilters = LoadRepositoryInfobaseFilters();
        repositoryInfobaseFilters[NormalizeRepositoryPath(repositoryPath)] = filter;

        var path = GetRepositoryInfobaseFiltersPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? string.Empty);
        var lines = new List<string>();
        foreach (var repositoryInfobaseFilter in repositoryInfobaseFilters)
        {
            lines.Add(
                $"{EncodeSettingValue(repositoryInfobaseFilter.Key)}\t" +
                $"{EncodeSettingValue(repositoryInfobaseFilter.Value.Enabled ? "1" : "0")}\t" +
                $"{EncodeSettingValue(repositoryInfobaseFilter.Value.GroupPath)}");
        }

        File.WriteAllLines(path, lines, Encoding.UTF8);
    }

    private static string GetRepositoryInfobaseFiltersPath()
    {
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "GitExtensions.OneC.Ibcmd",
            "repository-infobase-filters.txt");
    }

    private static string NormalizeDatabasePath(string databasePath)
    {
        try
        {
            return Path.GetFullPath(databasePath).TrimEnd('\\', '/');
        }
        catch
        {
            return databasePath.Trim().TrimEnd('\\', '/');
        }
    }

    private static string NormalizeRepositoryPath(string repositoryPath)
    {
        return NormalizeDatabasePath(repositoryPath);
    }

    private static string NormalizeGroupPath(string groupPath)
    {
        return string.IsNullOrWhiteSpace(groupPath) || groupPath.Trim() == "/"
            ? string.Empty
            : groupPath.Trim().Trim('/').Replace('\\', '/');
    }

    private static string EncodeSettingValue(string value)
    {
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
    }

    private static string DecodeSettingValue(string value)
    {
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(value));
        }
        catch
        {
            return string.Empty;
        }
    }

    private static IReadOnlyList<OneCInfobase> DiscoverFileInfobases()
    {
        var result = new List<OneCInfobase>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData))
        {
            return result;
        }

        var oneCRoot = Path.Combine(appData, "1C");
        if (!Directory.Exists(oneCRoot))
        {
            return result;
        }

        foreach (var file in Directory.GetFiles(oneCRoot, "*.v8i", SearchOption.AllDirectories))
        {
            ParseFileInfobasesV8i(file, result, seenPaths);
        }

        return result;
    }

    private static void ParseFileInfobasesV8i(string filePath, List<OneCInfobase> result, HashSet<string> seenPaths)
    {
        string? currentName = null;
        string? currentDatabasePath = null;
        var currentFolderPath = "/";

        foreach (var rawLine in File.ReadAllLines(filePath, Encoding.UTF8))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith("[", StringComparison.Ordinal) && line.EndsWith("]", StringComparison.Ordinal))
            {
                AddCurrentFileInfobase();
                currentName = line.Substring(1, line.Length - 2);
                currentDatabasePath = null;
                currentFolderPath = "/";
                continue;
            }

            if (currentName is null)
            {
                continue;
            }

            if (line.StartsWith("Connect=", StringComparison.OrdinalIgnoreCase))
            {
                if (TryExtractFileDatabasePath(line, out var databasePath))
                {
                    currentDatabasePath = databasePath;
                }

                continue;
            }

            if (line.StartsWith("Folder=", StringComparison.OrdinalIgnoreCase))
            {
                currentFolderPath = line.Substring("Folder=".Length).Trim();
            }
        }

        AddCurrentFileInfobase();

        void AddCurrentFileInfobase()
        {
            if (currentName is null || string.IsNullOrWhiteSpace(currentDatabasePath))
            {
                return;
            }

            if (seenPaths.Add(currentDatabasePath))
            {
                result.Add(new OneCInfobase(currentName, currentDatabasePath, currentFolderPath));
            }
        }
    }

    private static bool TryExtractFileDatabasePath(string connectLine, out string databasePath)
    {
        databasePath = string.Empty;
        const string marker = "File=\"";
        var start = connectLine.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
        {
            return false;
        }

        start += marker.Length;
        var end = connectLine.IndexOf('"', start);
        if (end < 0)
        {
            return false;
        }

        databasePath = connectLine.Substring(start, end - start).Trim();
        return !string.IsNullOrWhiteSpace(databasePath);
    }

    private static GitBranches DiscoverGitBranches(string workingDirectory)
    {
        var currentBranch = RunGitCommand(workingDirectory, "branch --show-current").Trim();
        var branchesOutput = RunGitCommand(workingDirectory, "branch --format=%(refname:short)");
        var branches = new List<string>();
        var seenBranches = new HashSet<string>(StringComparer.Ordinal);

        foreach (var rawBranch in branchesOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var branch = rawBranch.Trim();
            if (branch.Length > 0 && seenBranches.Add(branch))
            {
                branches.Add(branch);
            }
        }

        if (!string.IsNullOrWhiteSpace(currentBranch) && seenBranches.Add(currentBranch))
        {
            branches.Insert(0, currentBranch);
        }

        return new GitBranches(currentBranch, branches);
    }

    private static string RunGitCommand(string workingDirectory, string arguments)
    {
        if (!Directory.Exists(workingDirectory))
        {
            return string.Empty;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "git",
                Arguments = arguments,
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return string.Empty;
            }

            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0 ? output : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private sealed record OneCConfiguration(
        string DatabasePath,
        string SourcePath,
        string PlatformBinPath,
        string UserName,
        string Password,
        string WorkingDirectory);

    private sealed record OneCInfobase(string Name, string DatabasePath, string FolderPath)
    {
        public string DisplayName
        {
            get { return string.IsNullOrEmpty(DatabasePath) ? Name : $"{Name} ({DatabasePath})"; }
        }

        public override string ToString()
        {
            return DisplayName;
        }
    }

    private sealed record OneCGroup(string Path)
    {
        public string DisplayName
        {
            get { return Path.Replace("/", " / ", StringComparison.Ordinal); }
        }

        public override string ToString()
        {
            return DisplayName;
        }
    }

    private sealed record GitBranches(string CurrentBranch, IReadOnlyList<string> Branches);

    private sealed record RepositoryInfobaseFilter(bool Enabled, string GroupPath);

    private sealed record CommandStep(string Title, string Command, string Arguments, bool WaitForExit = true);

    private sealed record OneCOperation(string Title, string Description, IReadOnlyList<CommandStep> Steps);

    private static class ProcessOutputDecoder
    {
        private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private static readonly Encoding OemEncoding = GetWindowsEncoding(GetOEMCP());
        private static readonly Encoding AnsiEncoding = GetWindowsEncoding(GetACP());

        [DllImport("kernel32.dll")]
        private static extern uint GetOEMCP();

        [DllImport("kernel32.dll")]
        private static extern uint GetACP();

        private static Encoding GetWindowsEncoding(uint codePage)
        {
            return CodePagesEncodingProvider.Instance.GetEncoding((int)codePage) ?? Encoding.UTF8;
        }

        public static string DecodeLine(string rawLine)
        {
            // Latin-1 preserves every byte while the asynchronous process reader splits lines.
            var bytes = Encoding.Latin1.GetBytes(rawLine);
            try
            {
                return StrictUtf8.GetString(bytes).TrimStart('\uFEFF');
            }
            catch (DecoderFallbackException)
            {
                var oemText = OemEncoding.GetString(bytes);
                var ansiText = AnsiEncoding.GetString(bytes);
                // Russian Windows programs can use either console CP866 or ANSI CP1251.
                // Prefer the console code page unless the other decoding has fewer artifacts.
                if (OemEncoding.CodePage == 866 || AnsiEncoding.CodePage == 1251)
                {
                    return GetRussianTextPenalty(ansiText) < GetRussianTextPenalty(oemText)
                        ? ansiText : oemText;
                }

                return oemText;
            }
        }

        private static int GetRussianTextPenalty(string text)
        {
            var penalty = 0;
            foreach (var character in text)
            {
                if (character == '\uFFFD' || (character >= '\u2500' && character <= '\u259F'))
                {
                    penalty += 10;
                }
                else if (character > 127 &&
                    !((character >= 'А' && character <= 'я') || character == 'Ё' || character == 'ё'))
                {
                    penalty += 2;
                }
            }

            return penalty;
        }
    }

    private sealed class OperationPickerForm : Form
    {
        private const int FormWidth = 800;
        private const int FormHeight = 420;

        private readonly Localization _ui;

        public OperationKind? SelectedOperation { get; private set; }
        public string? SelectedDatabasePath { get; private set; }
        public string? SelectedBranch { get; private set; }
        public string? SelectedUserName { get; private set; }
        public string? SelectedPassword { get; private set; }
        public bool GroupFilterEnabled { get; private set; }
        public string? SelectedGroupPath { get; private set; }

        public OperationPickerForm(
            Localization ui,
            OneCConfiguration configuration,
            IReadOnlyList<OneCInfobase> discoveredInfobases,
            GitBranches branches,
            IReadOnlyDictionary<string, string> savedUserNames,
            IReadOnlyDictionary<string, string> savedBranchInfobases,
            RepositoryInfobaseFilter repositoryFilter)
        {
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            _ui = ui;
            Text = ui["PluginName"];
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowIcon = false;
            ShowInTaskbar = false;
            ApplyPluginIcon(this);
            ClientSize = new Size(FormWidth, FormHeight);
            MinimumSize = new Size(650, 200);

            var tabControl = new TabControl
            {
                Dock = DockStyle.Fill,
                Padding = new Point(12, 4)
            };

            tabControl.TabPages.Add(CreateImportPage(configuration, discoveredInfobases, branches, savedUserNames, savedBranchInfobases, repositoryFilter));
            tabControl.TabPages.Add(CreateExportPage(configuration, discoveredInfobases, branches, savedUserNames, savedBranchInfobases, repositoryFilter));
            Controls.Add(tabControl);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            var tabs = (TabControl)Controls[0];
            // Both columns have equal width. Reserve room for the drop-down arrows,
            // the group margins and a vertical scrollbar when the window is short.
            var messageWidth = TextRenderer.MeasureText(_ui["NoInfobases"], Font).Width;
            var scrollWidth = SystemInformation.VerticalScrollBarWidth;
            var minimumWidth = 2 * messageWidth + 3 * scrollWidth + LogicalToDeviceUnits(100);
            var workArea = Screen.FromControl(this).WorkingArea;
            MinimumSize = new Size(Math.Min(workArea.Width, Math.Max(MinimumSize.Width, minimumWidth)), MinimumSize.Height);
            var contentHeight = 0;
            foreach (TabPage page in tabs.TabPages)
            {
                var layout = GetPageLayout(page);
                contentHeight = Math.Max(contentHeight,
                    layout.GetPreferredSize(new Size(tabs.DisplayRectangle.Width, 0)).Height);
            }

            var tabFrameHeight = tabs.Height - tabs.DisplayRectangle.Height;
            var windowFrameHeight = Height - ClientSize.Height;
            var availableHeight = workArea.Height - windowFrameHeight;
            var availableWidth = workArea.Width - (Width - ClientSize.Width);
            ClientSize = new Size(Math.Min(ClientSize.Width, availableWidth), Math.Min(contentHeight + tabFrameHeight, availableHeight));
        }

        private TabPage CreateExportPage(
            OneCConfiguration configuration,
            IReadOnlyList<OneCInfobase> discoveredInfobases,
            GitBranches branches,
            IReadOnlyDictionary<string, string> savedUserNames,
            IReadOnlyDictionary<string, string> savedBranchInfobases,
            RepositoryInfobaseFilter repositoryFilter)
        {
            var page = CreateTabPage(_ui["ExportTab"]);
            var settingsGroupBox = AddSettingsGroupBox(page, _ui["ExportSettings"]);
            var branchComboBox = CreateBranchComboBox(branches);
            var groupComboBox = CreateGroupComboBox(discoveredInfobases, repositoryFilter.GroupPath);
            var baseComboBox = CreateInfobaseComboBox(
                discoveredInfobases,
                GetPreferredDatabasePath(configuration.DatabasePath, branchComboBox, savedBranchInfobases),
                repositoryFilter.Enabled,
                GetSelectedGroupPath(groupComboBox));
            AddGroupFilterRow(settingsGroupBox, repositoryFilter.Enabled, groupComboBox, alignWithFromField: true, out var groupFilterCheckBox);
            AddAuthRow(page, GetSavedUserName(baseComboBox, savedUserNames), out var userNameTextBox, out var passwordTextBox);
            baseComboBox.SelectedIndexChanged += (_, _) => userNameTextBox.Text = GetSavedUserName(baseComboBox, savedUserNames);
            branchComboBox.SelectedIndexChanged += (_, _) => SelectSavedInfobaseForBranch(baseComboBox, branchComboBox, savedBranchInfobases);
            groupFilterCheckBox.CheckedChanged += (_, _) => RebuildInfobaseComboBox(baseComboBox, discoveredInfobases, baseComboBox.SelectedItem as OneCInfobase, groupFilterCheckBox, groupComboBox);
            groupComboBox.SelectedIndexChanged += (_, _) => RebuildInfobaseComboBox(baseComboBox, discoveredInfobases, baseComboBox.SelectedItem as OneCInfobase, groupFilterCheckBox, groupComboBox);
            AddRepositoryRow(settingsGroupBox, configuration.WorkingDirectory);
            AddFromToRow(settingsGroupBox, _ui["FromBase"], baseComboBox, _ui["ToBranch"], branchComboBox);
            AddCommandButtons(page, OperationKind.Export, baseComboBox, branchComboBox, userNameTextBox, passwordTextBox, groupFilterCheckBox, groupComboBox);
            return page;
        }

        private TabPage CreateImportPage(
            OneCConfiguration configuration,
            IReadOnlyList<OneCInfobase> discoveredInfobases,
            GitBranches branches,
            IReadOnlyDictionary<string, string> savedUserNames,
            IReadOnlyDictionary<string, string> savedBranchInfobases,
            RepositoryInfobaseFilter repositoryFilter)
        {
            var page = CreateTabPage(_ui["ImportTab"]);
            var settingsGroupBox = AddSettingsGroupBox(page, _ui["ImportSettings"]);
            var branchComboBox = CreateBranchComboBox(branches);
            var groupComboBox = CreateGroupComboBox(discoveredInfobases, repositoryFilter.GroupPath);
            var baseComboBox = CreateInfobaseComboBox(
                discoveredInfobases,
                GetPreferredDatabasePath(configuration.DatabasePath, branchComboBox, savedBranchInfobases),
                repositoryFilter.Enabled,
                GetSelectedGroupPath(groupComboBox));
            AddGroupFilterRow(settingsGroupBox, repositoryFilter.Enabled, groupComboBox, alignWithFromField: false, out var groupFilterCheckBox);
            AddAuthRow(page, GetSavedUserName(baseComboBox, savedUserNames), out var userNameTextBox, out var passwordTextBox);
            baseComboBox.SelectedIndexChanged += (_, _) => userNameTextBox.Text = GetSavedUserName(baseComboBox, savedUserNames);
            branchComboBox.SelectedIndexChanged += (_, _) => SelectSavedInfobaseForBranch(baseComboBox, branchComboBox, savedBranchInfobases);
            groupFilterCheckBox.CheckedChanged += (_, _) => RebuildInfobaseComboBox(baseComboBox, discoveredInfobases, baseComboBox.SelectedItem as OneCInfobase, groupFilterCheckBox, groupComboBox);
            groupComboBox.SelectedIndexChanged += (_, _) => RebuildInfobaseComboBox(baseComboBox, discoveredInfobases, baseComboBox.SelectedItem as OneCInfobase, groupFilterCheckBox, groupComboBox);
            AddRepositoryRow(settingsGroupBox, configuration.WorkingDirectory);
            AddFromToRow(settingsGroupBox, _ui["FromBranch"], branchComboBox, _ui["ToBase"], baseComboBox);
            AddCommandButtons(page, OperationKind.Import, baseComboBox, branchComboBox, userNameTextBox, passwordTextBox, groupFilterCheckBox, groupComboBox);
            return page;
        }

        private static TabPage CreateTabPage(string text)
        {
            var page = new TabPage(text)
            {
                BackColor = SystemColors.Control,
                AutoScroll = true
            };
            var layout = CreateLayout(1, 3);
            layout.Dock = DockStyle.Top;
            layout.Padding = new Padding(10, 6, 10, 4);
            page.Controls.Add(layout);
            return page;
        }

        private static TableLayoutPanel CreateLayout(int columns, int rows)
        {
            var layout = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                ColumnCount = columns,
                RowCount = rows,
                Margin = Padding.Empty
            };
            for (var column = 0; column < columns; column++)
            {
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
            }
            for (var row = 0; row < rows; row++)
            {
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            }
            return layout;
        }

        private static TableLayoutPanel GetPageLayout(Control page)
        {
            return (TableLayoutPanel)page.Controls[0];
        }

        private static TableLayoutPanel GetSettingsLayout(Control groupBox)
        {
            return (TableLayoutPanel)groupBox.Controls[0];
        }

        private static GroupBox AddSettingsGroupBox(Control parent, string text)
        {
            var groupBox = new GroupBox
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Padding = new Padding(12, 4, 12, 6),
                Margin = new Padding(0, 0, 0, 6),
                Text = text
            };
            groupBox.Controls.Add(CreateLayout(1, 3));
            GetPageLayout(parent).Controls.Add(groupBox, 0, 0);
            return groupBox;
        }

        private static Label CreateCaption(string text)
        {
            return new Label
            {
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(3, 3, 3, 4),
                Text = text
            };
        }

        private static Panel PrepareInput(Control input)
        {
            // ComboBox ignores MinimumSize.Height; reserve its preferred height in the container.
            var container = new Panel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Margin = new Padding(3)
            };
            input.Dock = DockStyle.Top;
            input.Margin = Padding.Empty;
            container.Controls.Add(input);
            void UpdateMinimumHeight()
            {
                var height = input is ComboBox comboBox ? comboBox.PreferredHeight
                    : input is TextBox textBox ? textBox.PreferredHeight
                    : input.GetPreferredSize(Size.Empty).Height;
                container.MinimumSize = new Size(100, height);
            }
            input.FontChanged += (_, _) => UpdateMinimumHeight();
            input.SizeChanged += (_, _) => UpdateMinimumHeight();
            UpdateMinimumHeight();
            return container;
        }

        private void AddRepositoryRow(Control parent, string repositoryPath)
        {
            var row = CreateLayout(2, 1);
            row.ColumnStyles[0] = new ColumnStyle(SizeType.AutoSize);
            row.ColumnStyles[1] = new ColumnStyle(SizeType.Percent, 100);
            row.Margin = new Padding(0, 0, 0, 4);
            var label = CreateCaption(_ui["Repository"]);
            label.ForeColor = SystemColors.GrayText;
            row.Controls.Add(label, 0, 0);
            var comboBox = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Dock = DockStyle.Fill,
                Enabled = false
            };
            comboBox.Items.Add(repositoryPath);
            comboBox.SelectedIndex = 0;
            row.Controls.Add(PrepareInput(comboBox), 1, 0);
            GetSettingsLayout(parent).Controls.Add(row, 0, 0);
        }

        private static void AddFromToRow(
            Control parent,
            string fromLabel,
            ComboBox fromComboBox,
            string toLabel,
            ComboBox toComboBox)
        {
            var row = CreateLayout(2, 1);
            row.Margin = new Padding(0, 0, 0, 4);
            row.Controls.Add(CreateDirectionField(fromLabel, fromComboBox), 0, 0);
            row.Controls.Add(CreateDirectionField(toLabel, toComboBox), 1, 0);
            GetSettingsLayout(parent).Controls.Add(row, 0, 1);
        }

        private static TableLayoutPanel CreateDirectionField(string caption, ComboBox comboBox)
        {
            var field = CreateLayout(1, 2);
            field.Controls.Add(CreateCaption(caption), 0, 0);
            field.Controls.Add(PrepareInput(comboBox), 0, 1);
            return field;
        }

        private static TableLayoutPanel CreateLabeledField(string caption, Control input)
        {
            var field = CreateLayout(2, 1);
            field.ColumnStyles[0] = new ColumnStyle(SizeType.AutoSize);
            field.ColumnStyles[1] = new ColumnStyle(SizeType.Percent, 100);
            field.Controls.Add(CreateCaption(caption), 0, 0);
            field.Controls.Add(PrepareInput(input), 1, 0);
            return field;
        }

        private void AddGroupFilterRow(
            Control parent,
            bool enabled,
            ComboBox groupComboBox,
            bool alignWithFromField,
            out CheckBox groupFilterCheckBox)
        {
            var row = CreateLayout(2, 1);
            var filter = CreateLayout(2, 1);
            filter.ColumnStyles[0] = new ColumnStyle(SizeType.AutoSize);
            filter.ColumnStyles[1] = new ColumnStyle(SizeType.Percent, 100);
            var checkBox = new CheckBox
            {
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Text = _ui["GroupFilter"],
                Checked = enabled
            };
            groupFilterCheckBox = checkBox;
            groupComboBox.Enabled = enabled && groupComboBox.Items.Count > 0;
            checkBox.CheckedChanged += (_, _) => groupComboBox.Enabled = checkBox.Checked && groupComboBox.Items.Count > 0;
            filter.Controls.Add(checkBox, 0, 0);
            filter.Controls.Add(PrepareInput(groupComboBox), 1, 0);
            row.Controls.Add(filter, alignWithFromField ? 0 : 1, 0);
            GetSettingsLayout(parent).Controls.Add(row, 0, 2);
        }

        private void AddAuthRow(
            Control parent,
            string userName,
            out TextBox userNameTextBox,
            out TextBox passwordTextBox)
        {
            var groupBox = new GroupBox
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Padding = new Padding(12, 4, 12, 6),
                Margin = new Padding(0, 0, 0, 4),
                Text = _ui["Authorization"]
            };
            var fields = CreateLayout(2, 1);
            userNameTextBox = new TextBox
            {
                Dock = DockStyle.Fill,
                Text = userName
            };
            passwordTextBox = new TextBox
            {
                Dock = DockStyle.Fill,
                UseSystemPasswordChar = true
            };
            fields.Controls.Add(CreateLabeledField(_ui["User"], userNameTextBox), 0, 0);
            fields.Controls.Add(CreateLabeledField(_ui["Password"], passwordTextBox), 1, 0);
            groupBox.Controls.Add(fields);
            GetPageLayout(parent).Controls.Add(groupBox, 0, 1);
        }
        private static string GetSavedUserName(
            ComboBox baseComboBox,
            IReadOnlyDictionary<string, string> savedUserNames)
        {
            if (baseComboBox.SelectedItem is not OneCInfobase infobase)
            {
                return string.Empty;
            }

            return savedUserNames.TryGetValue(NormalizeDatabasePath(infobase.DatabasePath), out var userName)
                ? userName
                : string.Empty;
        }

        private static string GetPreferredDatabasePath(
            string configuredDatabasePath,
            ComboBox branchComboBox,
            IReadOnlyDictionary<string, string> savedBranchInfobases)
        {
            var branch = branchComboBox.Enabled ? branchComboBox.SelectedItem as string : null;
            if (!string.IsNullOrWhiteSpace(branch) &&
                savedBranchInfobases.TryGetValue(branch, out var savedDatabasePath))
            {
                return savedDatabasePath;
            }

            return configuredDatabasePath;
        }

        private static void SelectSavedInfobaseForBranch(
            ComboBox baseComboBox,
            ComboBox branchComboBox,
            IReadOnlyDictionary<string, string> savedBranchInfobases)
        {
            var branch = branchComboBox.Enabled ? branchComboBox.SelectedItem as string : null;
            if (string.IsNullOrWhiteSpace(branch) ||
                !savedBranchInfobases.TryGetValue(branch, out var savedDatabasePath))
            {
                return;
            }

            SelectInfobaseByPath(baseComboBox, savedDatabasePath);
        }

        private static void SelectInfobaseByPath(ComboBox baseComboBox, string databasePath)
        {
            var normalizedDatabasePath = NormalizeDatabasePath(databasePath);
            for (var i = 0; i < baseComboBox.Items.Count; i++)
            {
                if (baseComboBox.Items[i] is OneCInfobase infobase &&
                    string.Equals(NormalizeDatabasePath(infobase.DatabasePath), normalizedDatabasePath, StringComparison.OrdinalIgnoreCase))
                {
                    baseComboBox.SelectedIndex = i;
                    return;
                }
            }
        }

        private static ComboBox CreateGroupComboBox(IReadOnlyList<OneCInfobase> discoveredInfobases, string selectedGroupPath)
        {
            var comboBox = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Standard,
                DisplayMember = nameof(OneCGroup.DisplayName)
            };
            var seenGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var infobase in discoveredInfobases)
            {
                var groupPath = NormalizeGroupPath(infobase.FolderPath);
                if (string.IsNullOrWhiteSpace(groupPath) || !seenGroups.Add(groupPath))
                {
                    continue;
                }

                comboBox.Items.Add(new OneCGroup(groupPath));
            }

            if (comboBox.Items.Count == 0)
            {
                return comboBox;
            }

            var selectedIndex = 0;
            var normalizedSelectedGroupPath = NormalizeGroupPath(selectedGroupPath);
            for (var i = 0; i < comboBox.Items.Count; i++)
            {
                if (comboBox.Items[i] is OneCGroup group &&
                    string.Equals(group.Path, normalizedSelectedGroupPath, StringComparison.OrdinalIgnoreCase))
                {
                    selectedIndex = i;
                    break;
                }
            }

            comboBox.SelectedIndex = selectedIndex;
            return comboBox;
        }

        private ComboBox CreateInfobaseComboBox(
            IReadOnlyList<OneCInfobase> discoveredInfobases,
            string configuredDatabasePath,
            bool groupFilterEnabled,
            string groupPath)
        {
            var comboBox = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Standard,
                DropDownWidth = 520,
                DisplayMember = nameof(OneCInfobase.DisplayName)
            };

            PopulateInfobaseComboBox(comboBox, discoveredInfobases, configuredDatabasePath, groupFilterEnabled, groupPath);
            return comboBox;
        }

        private void RebuildInfobaseComboBox(
            ComboBox baseComboBox,
            IReadOnlyList<OneCInfobase> discoveredInfobases,
            OneCInfobase? currentInfobase,
            CheckBox groupFilterCheckBox,
            ComboBox groupComboBox)
        {
            var preferredDatabasePath = currentInfobase?.DatabasePath ?? string.Empty;
            PopulateInfobaseComboBox(
                baseComboBox,
                discoveredInfobases,
                preferredDatabasePath,
                groupFilterCheckBox.Checked,
                GetSelectedGroupPath(groupComboBox));
        }

        private void PopulateInfobaseComboBox(
            ComboBox comboBox,
            IReadOnlyList<OneCInfobase> discoveredInfobases,
            string configuredDatabasePath,
            bool groupFilterEnabled,
            string groupPath)
        {
            comboBox.Items.Clear();
            foreach (var infobase in discoveredInfobases)
            {
                if (groupFilterEnabled &&
                    !string.Equals(NormalizeGroupPath(infobase.FolderPath), NormalizeGroupPath(groupPath), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                comboBox.Items.Add(infobase);
            }

            if (comboBox.Items.Count == 0)
            {
                comboBox.Items.Add(new OneCInfobase(_ui["NoInfobases"], string.Empty, "/"));
                comboBox.Enabled = false;
            }
            else
            {
                comboBox.Enabled = true;
            }

            var selectedIndex = 0;
            var normalizedConfiguredDatabasePath = NormalizeDatabasePath(configuredDatabasePath);
            for (var i = 0; i < comboBox.Items.Count; i++)
            {
                if (comboBox.Items[i] is OneCInfobase infobase &&
                    string.Equals(NormalizeDatabasePath(infobase.DatabasePath), normalizedConfiguredDatabasePath, StringComparison.OrdinalIgnoreCase))
                {
                    selectedIndex = i;
                    break;
                }
            }

            comboBox.SelectedIndex = selectedIndex;
        }

        private static string GetSelectedGroupPath(ComboBox groupComboBox)
        {
            return groupComboBox.SelectedItem is OneCGroup group ? group.Path : string.Empty;
        }

        private ComboBox CreateBranchComboBox(GitBranches branches)
        {
            var comboBox = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Standard,
                DropDownWidth = 380
            };

            foreach (var branch in branches.Branches)
            {
                comboBox.Items.Add(branch);
            }

            if (comboBox.Items.Count == 0)
            {
                if (string.IsNullOrWhiteSpace(branches.CurrentBranch))
                {
                    comboBox.Items.Add(_ui["CurrentBranch"]);
                    comboBox.Enabled = false;
                }
                else
                {
                    comboBox.Items.Add(branches.CurrentBranch);
                }
            }

            var selectedIndex = 0;
            for (var i = 0; i < comboBox.Items.Count; i++)
            {
                if (string.Equals(comboBox.Items[i]?.ToString(), branches.CurrentBranch, StringComparison.Ordinal))
                {
                    selectedIndex = i;
                    break;
                }
            }

            comboBox.SelectedIndex = selectedIndex;
            return comboBox;
        }

        private void AddCommandButtons(
            Control parent,
            OperationKind operation,
            ComboBox baseComboBox,
            ComboBox branchComboBox,
            TextBox userNameTextBox,
            TextBox passwordTextBox,
            CheckBox groupFilterCheckBox,
            ComboBox groupComboBox)
        {
            var commandButton = new Button
            {
                Text = operation == OperationKind.Import ? _ui["ImportButton"] : _ui["ExportButton"],
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(0, 30),
                Margin = new Padding(3, 0, 3, 0),
                Image = LoadEmbeddedImage(operation == OperationKind.Import ? ImportArrowResourceName : ExportArrowResourceName),
                ImageAlign = ContentAlignment.MiddleLeft,
                TextAlign = ContentAlignment.MiddleRight,
                TextImageRelation = TextImageRelation.ImageBeforeText,
                Padding = new Padding(4, 0, 4, 0),
                Enabled = baseComboBox.Enabled
            };
            baseComboBox.EnabledChanged += (_, _) => commandButton.Enabled = baseComboBox.Enabled;
            commandButton.Click += (_, _) => ConfirmSelection(operation, baseComboBox, branchComboBox, userNameTextBox, passwordTextBox, groupFilterCheckBox, groupComboBox);
            var buttons = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                Margin = Padding.Empty,
                Padding = Padding.Empty
            };
            buttons.Controls.Add(commandButton);
            GetPageLayout(parent).Controls.Add(buttons, 0, 2);
        }

        private void ConfirmSelection(
            OperationKind operation,
            ComboBox baseComboBox,
            ComboBox branchComboBox,
            TextBox userNameTextBox,
            TextBox passwordTextBox,
            CheckBox groupFilterCheckBox,
            ComboBox groupComboBox)
        {
            SelectedOperation = operation;
            SelectedDatabasePath = (baseComboBox.SelectedItem as OneCInfobase)?.DatabasePath;
            SelectedBranch = branchComboBox.Enabled ? branchComboBox.SelectedItem as string : null;
            SelectedUserName = userNameTextBox.Text.Trim();
            SelectedPassword = passwordTextBox.Text;
            GroupFilterEnabled = groupFilterCheckBox.Checked;
            SelectedGroupPath = GetSelectedGroupPath(groupComboBox);
            DialogResult = DialogResult.OK;
            Close();
        }
    }

    private sealed class CommandResultForm : Form
    {
        private readonly Localization _ui;
        private readonly string _title;
        private readonly IReadOnlyList<CommandStep> _steps;
        private readonly string _workingDirectory;
        private readonly TextBox _outputTextBox;
        private readonly Button _closeButton;
        private readonly Button _stopButton;
        private Process? _process;
        private bool _processIsRunning;
        private bool _stopRequested;
        private bool _authenticationPromptDetected;

        public int? ExitCode { get; private set; }

        public CommandResultForm(Localization ui, string title, IReadOnlyList<CommandStep> steps, string workingDirectory)
        {
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            _ui = ui;
            _title = title;
            _steps = steps;
            _workingDirectory = workingDirectory;

            Text = ResultTitle("Running");
            StartPosition = FormStartPosition.CenterParent;
            MinimumSize = new Size(720, 420);
            Size = new Size(980, 640);
            ShowIcon = false;
            ShowInTaskbar = false;
            ApplyPluginIcon(this);

            _outputTextBox = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                Font = new Font(FontFamily.GenericMonospace, 9F),
                Text = BuildInitialText(workingDirectory)
            };

            _stopButton = new Button
            {
                Text = _ui["Stop"],
                AutoSize = true,
                MinimumSize = new Size(90, 28),
                Anchor = AnchorStyles.Right | AnchorStyles.Top,
                Enabled = false
            };
            _stopButton.Click += (_, _) => StopProcess();

            _closeButton = new Button
            {
                Text = _ui["Close"],
                AutoSize = true,
                MinimumSize = new Size(90, 28),
                Anchor = AnchorStyles.Right | AnchorStyles.Top,
                DialogResult = DialogResult.OK,
                Enabled = false
            };

            var buttonsPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(8),
                WrapContents = false
            };
            buttonsPanel.Controls.Add(_closeButton);
            buttonsPanel.Controls.Add(_stopButton);

            Controls.Add(_outputTextBox);
            Controls.Add(buttonsPanel);

            AcceptButton = _closeButton;
            Shown += async (_, _) => await RunStepsAsync();
            FormClosing += CommandResultForm_FormClosing;
        }

        private string ResultTitle(string status) => $"{_ui["PluginName"]} — {_title} — {_ui[status]}";

        private string BuildInitialText(string workingDirectory)
        {
            var text = new StringBuilder();
            text.AppendLine(_ui.Format("WorkingDirectory", workingDirectory));
            text.AppendLine();
            return text.ToString();
        }

        private async System.Threading.Tasks.Task RunStepsAsync()
        {
            _stopButton.Enabled = true;

            foreach (var step in _steps)
            {
                if (_stopRequested)
                {
                    MarkFinished(exitCode: -1);
                    return;
                }

                _authenticationPromptDetected = false;
                AppendLine(step.Title);
                var exitCode = await RunStepAsync(step);
                if (exitCode != 0)
                {
                    MarkFinished(exitCode);
                    return;
                }

                if (!step.WaitForExit)
                {
                    AppendLine(_ui["Started"]);
                }
            }

            MarkFinished(exitCode: 0);
        }

        private async System.Threading.Tasks.Task<int> RunStepAsync(CommandStep step)
        {
            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = step.Command,
                    Arguments = step.Arguments,
                    WorkingDirectory = Directory.Exists(_workingDirectory) ? _workingDirectory : Environment.CurrentDirectory,
                    UseShellExecute = false,
                    RedirectStandardOutput = step.WaitForExit,
                    RedirectStandardError = step.WaitForExit,
                    CreateNoWindow = true
                };

                if (step.WaitForExit)
                {
                    startInfo.StandardOutputEncoding = Encoding.Latin1;
                    startInfo.StandardErrorEncoding = Encoding.Latin1;
                }

                _process = new Process
                {
                    StartInfo = startInfo,
                    EnableRaisingEvents = true
                };

                _processIsRunning = true;
                _process.Start();

                if (!step.WaitForExit)
                {
                    _processIsRunning = false;
                    return 0;
                }

                var outputTask = ReadProcessOutputAsync(_process.StandardOutput.BaseStream);
                var errorTask = ReadProcessOutputAsync(_process.StandardError.BaseStream);
                await System.Threading.Tasks.Task.WhenAll(outputTask, errorTask,
                    System.Threading.Tasks.Task.Run(() => _process.WaitForExit()));
                _processIsRunning = false;
                if (_authenticationPromptDetected)
                {
                    return -2;
                }

                return _process.ExitCode;
            }
            catch (Exception ex)
            {
                AppendLine(_ui.Format("StartFailed", ex.Message));
                _processIsRunning = false;
                return -1;
            }
        }

        private async System.Threading.Tasks.Task ReadProcessOutputAsync(Stream stream)
        {
            // Disable BOM detection here so DecodeLine always receives the original bytes.
            using var reader = new StreamReader(stream, Encoding.Latin1,
                detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
            string? line;
            while ((line = await reader.ReadLineAsync()) is not null)
            {
                AppendProcessLine(line);
            }
        }

        private void AppendProcessLine(string? line)
        {
            if (line is null)
            {
                return;
            }

            line = ProcessOutputDecoder.DecodeLine(line);
            AppendLine(line);
            if (IsAuthenticationPrompt(line))
            {
                StopProcessDueAuthenticationPrompt();
            }
        }

        private static bool IsAuthenticationPrompt(string line)
        {
            return line.IndexOf("требуется аутентификация", StringComparison.OrdinalIgnoreCase) >= 0 ||
                line.IndexOf("authentication is required", StringComparison.OrdinalIgnoreCase) >= 0 ||
                line.IndexOf("authentication required", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void AppendLine(string line)
        {
            if (IsDisposed)
            {
                return;
            }

            if (InvokeRequired)
            {
                BeginInvoke(new Action<string>(AppendLine), line);
                return;
            }

            _outputTextBox.AppendText(line + Environment.NewLine);
        }

        private void MarkFinished(int exitCode)
        {
            ExitCode = exitCode;
            _processIsRunning = false;
            _stopButton.Enabled = false;
            _closeButton.Enabled = true;
            Text = ResultTitle(exitCode == 0 ? "Success" : "Error");
            AppendLine(string.Empty);
            AppendLine(_ui.Format("ExitCode", exitCode));
        }

        private void StopProcessDueAuthenticationPrompt()
        {
            if (_authenticationPromptDetected)
            {
                return;
            }

            _authenticationPromptDetected = true;
            AppendLine(_ui["AuthRequired"]);
            AppendLine(_ui["AuthHint"]);

            if (_process is null || _process.HasExited)
            {
                return;
            }

            try
            {
                _process.Kill(entireProcessTree: true);
            }
            catch (Exception ex)
            {
                AppendLine(_ui.Format("StopFailed", ex.Message));
            }
        }

        private void StopProcess()
        {
            _stopRequested = true;
            if (_process is null || _process.HasExited)
            {
                return;
            }

            try
            {
                _process.Kill(entireProcessTree: true);
                AppendLine(_ui["StopRequested"]);
            }
            catch (Exception ex)
            {
                AppendLine(_ui.Format("StopFailed", ex.Message));
            }
        }

        private void CommandResultForm_FormClosing(object? sender, FormClosingEventArgs e)
        {
            if (!_processIsRunning)
            {
                _process?.Dispose();
                return;
            }

            var answer = MessageBox.Show(
                this,
                _ui["ConfirmStop"],
                _ui["PluginName"],
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);

            if (answer != DialogResult.Yes)
            {
                e.Cancel = true;
                return;
            }

            StopProcess();
        }
    }
}
}
