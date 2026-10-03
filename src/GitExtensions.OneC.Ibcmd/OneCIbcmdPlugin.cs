using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Diagnostics;
using System.Drawing;
using System.IO;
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

    private static readonly StringSetting PlatformBinPathSetting = new(
        "onec.platform.bin.path",
        "1C platform bin path",
        string.Empty);

    private static readonly StringSetting ConfigurationFilePathSetting = new(
        "onec.configuration.file.path",
        "configuration.xml path",
        string.Empty);

    public OneCIbcmdPlugin()
        : base(hasSettings: true)
    {
        Id = new Guid("D54F3A5B-4165-43C9-97B8-211887B3E671");
        Name = "1C tools";
        Description = "Exports, imports, and applies 1C configuration files from Git Extensions.";
        Icon = LoadPluginMenuImage();
    }

    public override IEnumerable<ISetting> GetSettings()
    {
        yield return PlatformBinPathSetting;
        yield return ConfigurationFilePathSetting;
    }

    public override bool Execute(GitUIEventArgs args)
    {
        var repositoryPath = args.GitModule?.WorkingDir ?? string.Empty;
        var configuration = GetConfiguration(repositoryPath);
        var discoveredInfobases = DiscoverFileInfobases();
        var branches = DiscoverGitBranches(configuration.WorkingDirectory);
        var operations = GetOperations(configuration);
        var savedUserNames = LoadSavedUserNames();
        var savedBranchInfobases = LoadSavedBranchInfobases();
        var repositoryInfobaseFilters = LoadRepositoryInfobaseFilters();
        var repositoryFilter = GetRepositoryInfobaseFilter(configuration.WorkingDirectory, repositoryInfobaseFilters);

        using var picker = new OperationPickerForm(operations, configuration, discoveredInfobases, branches, savedUserNames, savedBranchInfobases, repositoryFilter);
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
        var operation = FindOperation(GetOperations(configuration), picker.SelectedOperation.Title);
        operation = AddBranchCheckoutIfNeeded(operation, branches.CurrentBranch, picker.SelectedBranch);

        try
        {
            using var form = new CommandResultForm(operation.Title, operation.Steps, configuration.WorkingDirectory);
            form.ShowDialog(args.OwnerForm);
            return form.ExitCode == 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show(args.OwnerForm, ex.Message, Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private static OneCOperation FindOperation(IReadOnlyList<OneCOperation> operations, string title)
    {
        foreach (var operation in operations)
        {
            if (string.Equals(operation.Title, title, StringComparison.Ordinal))
            {
                return operation;
            }
        }

        return operations[0];
    }

    private static OneCOperation AddBranchCheckoutIfNeeded(OneCOperation operation, string currentBranch, string? selectedBranch)
    {
        if (string.IsNullOrWhiteSpace(selectedBranch) ||
            string.IsNullOrWhiteSpace(currentBranch) ||
            string.Equals(selectedBranch, currentBranch, StringComparison.Ordinal))
        {
            return operation;
        }

        var steps = new List<CommandStep>
        {
            new CommandStep($"Checkout branch {selectedBranch}...", "git", $"checkout {Quote(selectedBranch)}")
        };
        steps.AddRange(operation.Steps);

        return operation with { Steps = steps };
    }

    private OneCConfiguration GetConfiguration(string repositoryPath)
    {
        var settings = Settings;
        var workingDirectory = Directory.Exists(repositoryPath) ? repositoryPath : Environment.CurrentDirectory;
        var configuredPlatformBinPath = ExpandPath(PlatformBinPathSetting.ValueOrDefault(settings), repositoryPath);
        var configuredConfigurationFilePath = ConfigurationFilePathSetting.ValueOrDefault(settings);
        return new OneCConfiguration(
            string.Empty,
            ResolveConfigurationSourcePath(workingDirectory, configuredConfigurationFilePath),
            ResolvePlatformBinPath(configuredPlatformBinPath),
            string.Empty,
            string.Empty,
            workingDirectory);
    }

    private static IReadOnlyList<OneCOperation> GetOperations(OneCConfiguration configuration)
    {
        var ibcmdAuthArguments = BuildIbcmdAuthArguments(configuration);
        var designerAuthArguments = BuildDesignerAuthArguments(configuration);
        var ibcmdPath = ResolvePlatformExecutablePath(configuration.PlatformBinPath, "ibcmd.exe");
        var designerPath = ResolvePlatformExecutablePath(configuration.PlatformBinPath, "1cv8.exe");
        return new[]
        {
            new OneCOperation(
                "Export to git",
                "Unload the infobase configuration into repository files.",
                new[]
                {
                    new CommandStep(
                        "Export configuration...",
                        ibcmdPath,
                        $"infobase config export --database-path {Quote(configuration.DatabasePath)} --sync --force {ibcmdAuthArguments} {Quote(configuration.SourcePath)}")
                }),
            new OneCOperation(
                "Import and apply",
                "Load repository files into the infobase, apply the configuration, and open Designer.",
                new[]
                {
                    new CommandStep(
                        "Import configuration...",
                        ibcmdPath,
                        $"infobase config import --database-path {Quote(configuration.DatabasePath)} {ibcmdAuthArguments} {Quote(configuration.SourcePath)}"),
                    new CommandStep(
                        "Apply configuration...",
                        ibcmdPath,
                        $"infobase config apply --database-path {Quote(configuration.DatabasePath)} {ibcmdAuthArguments} --force --session-terminate \"force\""),
                    new CommandStep(
                        "Start Designer...",
                        designerPath,
                        $"DESIGNER /F {Quote(configuration.DatabasePath)} {designerAuthArguments}",
                        WaitForExit: false)
                })
        };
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
            string.Equals(branch, "current branch", StringComparison.Ordinal) ||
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
            get { return $"{Name} ({DatabasePath})"; }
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

    private sealed class OperationPickerForm : Form
    {
        private const int FormWidth = 800;
        private const int FormHeight = 315;
        private const int LeftMargin = 14;
        private const int ContentWidth = 774;

        public OneCOperation? SelectedOperation { get; private set; }
        public string? SelectedDatabasePath { get; private set; }
        public string? SelectedBranch { get; private set; }
        public string? SelectedUserName { get; private set; }
        public string? SelectedPassword { get; private set; }
        public bool GroupFilterEnabled { get; private set; }
        public string? SelectedGroupPath { get; private set; }

        public OperationPickerForm(
            IReadOnlyList<OneCOperation> operations,
            OneCConfiguration configuration,
            IReadOnlyList<OneCInfobase> discoveredInfobases,
            GitBranches branches,
            IReadOnlyDictionary<string, string> savedUserNames,
            IReadOnlyDictionary<string, string> savedBranchInfobases,
            RepositoryInfobaseFilter repositoryFilter)
        {
            Text = "1C Tools";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowIcon = false;
            ShowInTaskbar = false;
            ApplyPluginIcon(this);
            ClientSize = new Size(FormWidth, FormHeight);

            var exportOperation = FindOperation(operations, "Export to git");
            var importOperation = FindOperation(operations, "Import and apply");

            var tabControl = new TabControl
            {
                Dock = DockStyle.Fill,
                Padding = new Point(12, 4)
            };

            tabControl.TabPages.Add(CreateImportPage(configuration, discoveredInfobases, branches, importOperation, savedUserNames, savedBranchInfobases, repositoryFilter));
            tabControl.TabPages.Add(CreateExportPage(configuration, discoveredInfobases, branches, exportOperation, savedUserNames, savedBranchInfobases, repositoryFilter));
            Controls.Add(tabControl);
        }

        private TabPage CreateExportPage(
            OneCConfiguration configuration,
            IReadOnlyList<OneCInfobase> discoveredInfobases,
            GitBranches branches,
            OneCOperation operation,
            IReadOnlyDictionary<string, string> savedUserNames,
            IReadOnlyDictionary<string, string> savedBranchInfobases,
            RepositoryInfobaseFilter repositoryFilter)
        {
            var page = CreateTabPage("Export");
            var settingsGroupBox = AddSettingsGroupBox(page, "Export settings");
            var branchComboBox = CreateBranchComboBox(branches);
            var groupComboBox = CreateGroupComboBox(discoveredInfobases, repositoryFilter.GroupPath);
            var baseComboBox = CreateInfobaseComboBox(
                discoveredInfobases,
                GetPreferredDatabasePath(configuration.DatabasePath, branchComboBox, savedBranchInfobases),
                repositoryFilter.Enabled,
                GetSelectedGroupPath(groupComboBox));
            AddGroupFilterRow(settingsGroupBox, 132, repositoryFilter.Enabled, groupComboBox, alignWithFromField: true, out var groupFilterCheckBox);
            AddAuthRow(page, 180, GetSavedUserName(baseComboBox, savedUserNames), out var userNameTextBox, out var passwordTextBox);
            baseComboBox.SelectedIndexChanged += (_, _) => userNameTextBox.Text = GetSavedUserName(baseComboBox, savedUserNames);
            branchComboBox.SelectedIndexChanged += (_, _) => SelectSavedInfobaseForBranch(baseComboBox, branchComboBox, savedBranchInfobases);
            groupFilterCheckBox.CheckedChanged += (_, _) => RebuildInfobaseComboBox(baseComboBox, discoveredInfobases, baseComboBox.SelectedItem as OneCInfobase, groupFilterCheckBox, groupComboBox);
            groupComboBox.SelectedIndexChanged += (_, _) => RebuildInfobaseComboBox(baseComboBox, discoveredInfobases, baseComboBox.SelectedItem as OneCInfobase, groupFilterCheckBox, groupComboBox);
            AddRepositoryRow(settingsGroupBox, configuration.WorkingDirectory);
            AddFromToRow(settingsGroupBox, 78, "Base", baseComboBox, "Branch", branchComboBox);
            AddCommandButtons(page, "Export", operation, baseComboBox, branchComboBox, userNameTextBox, passwordTextBox, groupFilterCheckBox, groupComboBox);
            return page;
        }

        private TabPage CreateImportPage(
            OneCConfiguration configuration,
            IReadOnlyList<OneCInfobase> discoveredInfobases,
            GitBranches branches,
            OneCOperation operation,
            IReadOnlyDictionary<string, string> savedUserNames,
            IReadOnlyDictionary<string, string> savedBranchInfobases,
            RepositoryInfobaseFilter repositoryFilter)
        {
            var page = CreateTabPage("Import");
            var settingsGroupBox = AddSettingsGroupBox(page, "Import settings");
            var branchComboBox = CreateBranchComboBox(branches);
            var groupComboBox = CreateGroupComboBox(discoveredInfobases, repositoryFilter.GroupPath);
            var baseComboBox = CreateInfobaseComboBox(
                discoveredInfobases,
                GetPreferredDatabasePath(configuration.DatabasePath, branchComboBox, savedBranchInfobases),
                repositoryFilter.Enabled,
                GetSelectedGroupPath(groupComboBox));
            AddGroupFilterRow(settingsGroupBox, 132, repositoryFilter.Enabled, groupComboBox, alignWithFromField: false, out var groupFilterCheckBox);
            AddAuthRow(page, 180, GetSavedUserName(baseComboBox, savedUserNames), out var userNameTextBox, out var passwordTextBox);
            baseComboBox.SelectedIndexChanged += (_, _) => userNameTextBox.Text = GetSavedUserName(baseComboBox, savedUserNames);
            branchComboBox.SelectedIndexChanged += (_, _) => SelectSavedInfobaseForBranch(baseComboBox, branchComboBox, savedBranchInfobases);
            groupFilterCheckBox.CheckedChanged += (_, _) => RebuildInfobaseComboBox(baseComboBox, discoveredInfobases, baseComboBox.SelectedItem as OneCInfobase, groupFilterCheckBox, groupComboBox);
            groupComboBox.SelectedIndexChanged += (_, _) => RebuildInfobaseComboBox(baseComboBox, discoveredInfobases, baseComboBox.SelectedItem as OneCInfobase, groupFilterCheckBox, groupComboBox);
            AddRepositoryRow(settingsGroupBox, configuration.WorkingDirectory);
            AddFromToRow(settingsGroupBox, 78, "Branch", branchComboBox, "Base", baseComboBox);
            AddCommandButtons(page, "Import", operation, baseComboBox, branchComboBox, userNameTextBox, passwordTextBox, groupFilterCheckBox, groupComboBox);
            return page;
        }

        private static TabPage CreateTabPage(string text)
        {
            return new TabPage(text)
            {
                BackColor = SystemColors.Control
            };
        }

        private static GroupBox AddSettingsGroupBox(Control parent, string text)
        {
            var groupBox = new GroupBox
            {
                Location = new Point(10, 10),
                Size = new Size(778, 165),
                Text = text
            };
            parent.Controls.Add(groupBox);
            return groupBox;
        }

        private static void AddRepositoryRow(Control parent, string repositoryPath)
        {
            var label = new Label
            {
                AutoSize = false,
                Location = new Point(14, 22),
                Size = new Size(754, 18),
                Text = "Repository",
                ForeColor = SystemColors.GrayText,
                TextAlign = ContentAlignment.MiddleLeft
            };
            parent.Controls.Add(label);
            AddReadOnlyTextRow(parent, 40, repositoryPath, enabled: false);
        }

        private static void AddReadOnlyTextRow(Control parent, int top, string value, bool enabled)
        {
            var comboBox = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Standard,
                DropDownWidth = ContentWidth,
                Enabled = enabled
            };
            comboBox.Items.Add(value);
            comboBox.SelectedIndex = 0;
            comboBox.Location = new Point(LeftMargin, top);
            comboBox.Size = new Size(754, 23);
            comboBox.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            parent.Controls.Add(comboBox);
        }

        private static void AddFromToRow(
            Control parent,
            int top,
            string fromLabel,
            ComboBox fromComboBox,
            string toLabel,
            ComboBox toComboBox)
        {
            AddFieldCaption(parent, new Point(60, top), fromLabel);
            AddFieldCaption(parent, new Point(430, top), toLabel);
            AddInlineLabel(parent, new Point(LeftMargin, top + 20), "From", 42);
            AddInlineLabel(parent, new Point(402, top + 20), "To", 24);
            AddComboBox(parent, fromComboBox, new Point(60, top + 18), new Size(322, 23));
            AddComboBox(parent, toComboBox, new Point(430, top + 18), new Size(338, 23));
        }

        private static void AddFieldCaption(Control parent, Point location, string text)
        {
            parent.Controls.Add(new Label
            {
                AutoSize = false,
                Location = location,
                Size = new Size(240, 18),
                Text = text,
                TextAlign = ContentAlignment.MiddleLeft
            });
        }

        private static void AddInlineLabel(Control parent, Point location, string text, int width)
        {
            parent.Controls.Add(new Label
            {
                AutoSize = false,
                Location = location,
                Size = new Size(width, 23),
                Text = text,
                TextAlign = ContentAlignment.MiddleLeft
            });
        }

        private static void AddComboBox(Control parent, ComboBox comboBox, Point location, Size size)
        {
            comboBox.Location = location;
            comboBox.Size = size;
            comboBox.DropDownWidth = Math.Max(comboBox.DropDownWidth, size.Width);
            comboBox.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            parent.Controls.Add(comboBox);
        }

        private static void AddGroupFilterRow(
            Control parent,
            int top,
            bool enabled,
            ComboBox groupComboBox,
            bool alignWithFromField,
            out CheckBox groupFilterCheckBox)
        {
            var checkBoxX = alignWithFromField ? LeftMargin : 402;
            var comboBoxX = alignWithFromField ? 112 : 500;
            var comboBoxWidth = alignWithFromField ? 270 : 268;

            var checkBox = new CheckBox
            {
                AutoSize = false,
                Location = new Point(checkBoxX, top + 2),
                Size = new Size(95, 23),
                Text = "select from",
                Checked = enabled
            };
            groupFilterCheckBox = checkBox;

            groupComboBox.Location = new Point(comboBoxX, top);
            groupComboBox.Size = new Size(comboBoxWidth, 23);
            groupComboBox.Enabled = enabled && groupComboBox.Items.Count > 0;
            groupComboBox.DropDownWidth = comboBoxWidth;
            checkBox.CheckedChanged += (_, _) => groupComboBox.Enabled = checkBox.Checked && groupComboBox.Items.Count > 0;

            parent.Controls.Add(checkBox);
            parent.Controls.Add(groupComboBox);
        }

        private static void AddAuthRow(
            Control parent,
            int top,
            string userName,
            out TextBox userNameTextBox,
            out TextBox passwordTextBox)
        {
            var groupBox = new GroupBox
            {
                Location = new Point(10, top),
                Size = new Size(778, 65),
                Text = "1C authorization"
            };
            parent.Controls.Add(groupBox);

            AddFieldCaption(groupBox, new Point(14, 17), "User");
            AddFieldCaption(groupBox, new Point(397, 17), "Password");

            userNameTextBox = new TextBox
            {
                Location = new Point(14, 34),
                Size = new Size(365, 23),
                Text = userName
            };
            passwordTextBox = new TextBox
            {
                Location = new Point(397, 34),
                Size = new Size(371, 23),
                UseSystemPasswordChar = true
            };

            groupBox.Controls.Add(userNameTextBox);
            groupBox.Controls.Add(passwordTextBox);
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
            var branch = branchComboBox.SelectedItem?.ToString();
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
            var branch = branchComboBox.SelectedItem?.ToString();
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

        private static void RebuildInfobaseComboBox(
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

        private static void PopulateInfobaseComboBox(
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
                comboBox.Items.Add(new OneCInfobase("No file infobases found", configuredDatabasePath, "/"));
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

        private static ComboBox CreateBranchComboBox(GitBranches branches)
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
                comboBox.Items.Add(string.IsNullOrWhiteSpace(branches.CurrentBranch) ? "current branch" : branches.CurrentBranch);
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
            string commandText,
            OneCOperation operation,
            ComboBox baseComboBox,
            ComboBox branchComboBox,
            TextBox userNameTextBox,
            TextBox passwordTextBox,
            CheckBox groupFilterCheckBox,
            ComboBox groupComboBox)
        {
            var commandButton = new Button
            {
                Text = commandText,
                Size = new Size(82, 23),
                Image = LoadEmbeddedImage(string.Equals(commandText, "Import", StringComparison.Ordinal) ? ImportArrowResourceName : ExportArrowResourceName),
                ImageAlign = ContentAlignment.MiddleLeft,
                TextAlign = ContentAlignment.MiddleRight,
                TextImageRelation = TextImageRelation.ImageBeforeText,
                Padding = new Padding(4, 0, 4, 0),
                Enabled = baseComboBox.Enabled
            };
            commandButton.Location = new Point(706, 261);
            commandButton.Click += (_, _) => ConfirmSelection(operation, baseComboBox, branchComboBox, userNameTextBox, passwordTextBox, groupFilterCheckBox, groupComboBox);

            parent.Controls.Add(new Label
            {
                AutoSize = false,
                BorderStyle = BorderStyle.Fixed3D,
                Location = new Point(LeftMargin, 252),
                Size = new Size(ContentWidth, 2)
            });
            parent.Controls.Add(commandButton);
        }

        private void ConfirmSelection(
            OneCOperation operation,
            ComboBox baseComboBox,
            ComboBox branchComboBox,
            TextBox userNameTextBox,
            TextBox passwordTextBox,
            CheckBox groupFilterCheckBox,
            ComboBox groupComboBox)
        {
            SelectedOperation = operation;
            SelectedDatabasePath = (baseComboBox.SelectedItem as OneCInfobase)?.DatabasePath;
            SelectedBranch = branchComboBox.SelectedItem?.ToString();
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

        public CommandResultForm(string title, IReadOnlyList<CommandStep> steps, string workingDirectory)
        {
            _title = title;
            _steps = steps;
            _workingDirectory = workingDirectory;

            Text = $"1C tools - {_title} - running";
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

            var copyButton = new Button
            {
                Text = "Copy",
                Width = 90,
                Height = 28,
                Anchor = AnchorStyles.Right | AnchorStyles.Top
            };
            copyButton.Click += (_, _) => Clipboard.SetText(_outputTextBox.Text);

            _stopButton = new Button
            {
                Text = "Stop",
                Width = 90,
                Height = 28,
                Anchor = AnchorStyles.Right | AnchorStyles.Top,
                Enabled = false
            };
            _stopButton.Click += (_, _) => StopProcess();

            _closeButton = new Button
            {
                Text = "Close",
                Width = 90,
                Height = 28,
                Anchor = AnchorStyles.Right | AnchorStyles.Top,
                DialogResult = DialogResult.OK,
                Enabled = false
            };

            var buttonsPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 44,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(8),
                WrapContents = false
            };
            buttonsPanel.Controls.Add(_closeButton);
            buttonsPanel.Controls.Add(_stopButton);
            buttonsPanel.Controls.Add(copyButton);

            Controls.Add(_outputTextBox);
            Controls.Add(buttonsPanel);

            AcceptButton = _closeButton;
            Shown += async (_, _) => await RunStepsAsync();
            FormClosing += CommandResultForm_FormClosing;
        }

        private static string BuildInitialText(string workingDirectory)
        {
            var text = new StringBuilder();
            text.AppendLine($"Working directory: {workingDirectory}");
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
                    AppendLine("Started.");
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
                    startInfo.StandardOutputEncoding = Encoding.UTF8;
                    startInfo.StandardErrorEncoding = Encoding.UTF8;
                }

                _process = new Process
                {
                    StartInfo = startInfo,
                    EnableRaisingEvents = true
                };

                if (step.WaitForExit)
                {
                    _process.OutputDataReceived += (_, e) => AppendProcessLine(e.Data);
                    _process.ErrorDataReceived += (_, e) => AppendProcessLine(e.Data);
                }

                _processIsRunning = true;
                _process.Start();

                if (!step.WaitForExit)
                {
                    _processIsRunning = false;
                    return 0;
                }

                _process.BeginOutputReadLine();
                _process.BeginErrorReadLine();

                await System.Threading.Tasks.Task.Run(() => _process.WaitForExit());
                _processIsRunning = false;
                if (_authenticationPromptDetected)
                {
                    return -2;
                }

                return _process.ExitCode;
            }
            catch (Exception ex)
            {
                AppendLine($"Failed to start process: {ex.Message}");
                _processIsRunning = false;
                return -1;
            }
        }

        private void AppendProcessLine(string? line)
        {
            if (line is null)
            {
                return;
            }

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
            Text = exitCode == 0 ? $"1C tools - {_title} - success" : $"1C tools - {_title} - error";
            AppendLine(string.Empty);
            AppendLine($"Exit code: {exitCode}");
        }

        private void StopProcessDueAuthenticationPrompt()
        {
            if (_authenticationPromptDetected)
            {
                return;
            }

            _authenticationPromptDetected = true;
            AppendLine("Authentication is required, but interactive password input is disabled.");
            AppendLine("Specify a user and password in the plugin window, or use a user with an empty password.");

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
                AppendLine($"Failed to stop process: {ex.Message}");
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
                AppendLine("Process stop requested.");
            }
            catch (Exception ex)
            {
                AppendLine($"Failed to stop process: {ex.Message}");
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
                "The command is still running. Stop it and close the window?",
                "1C tools",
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
