using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Resources;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using GitExtensions.Extensibility.Settings;

namespace GitExtensions.OneC.Ibcmd
{
    internal sealed class Localization
    {
        internal sealed record Language(string Code, string Label)
        {
            public override string ToString() => Label;
        }

        internal static readonly Language[] Languages =
        {
            new("system", "Системный / System"),
            new("ru", "Русский"),
            new("en", "English")
        };

        // Git Extensions can override the thread culture independently of Windows.
        [DllImport("kernel32.dll")]
        private static extern ushort GetUserDefaultUILanguage();

        internal static readonly string PreferencePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "GitExtensions.OneC.Ibcmd", "language.txt");

        private readonly ResourceManager _resources;
        private readonly CultureInfo _culture;

        internal Localization(string preference, CultureInfo systemLanguage)
        {
            var code = preference == "system" ? systemLanguage.TwoLetterISOLanguageName : preference;
            if (code == "system" || !Languages.Any(language => language.Code == code))
            {
                code = "ru";
            }

            _culture = CultureInfo.GetCultureInfo(code);
            _resources = new ResourceManager($"GitExtensions.OneC.Ibcmd.Resources.Strings_{code}", typeof(Localization).Assembly);
        }

        internal static Localization Load()
        {
            var preference = ReadPreference(PreferencePath);
            if (preference != "system")
            {
                return new Localization(preference, CultureInfo.InvariantCulture);
            }

            try
            {
                return new Localization(preference, CultureInfo.GetCultureInfo(GetUserDefaultUILanguage()));
            }
            catch (CultureNotFoundException)
            {
                return new Localization(preference, CultureInfo.InstalledUICulture);
            }
        }

        internal string this[string key] => _resources.GetString(key, CultureInfo.InvariantCulture)
            ?? throw new MissingManifestResourceException(key);

        internal string Format(string key, object value) => string.Format(_culture, this[key], value);

        internal static string ReadPreference(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    var value = File.ReadAllText(path).Trim();
                    if (Languages.Any(language => language.Code == value))
                    {
                        return value;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // A missing or unreadable user profile should not prevent loading the plugin.
            }

            return "system";
        }

    }

    // The preference is shared by all repositories and is needed before Register, for the menu.
    internal sealed class LanguageSetting : ISetting
    {
        private readonly string _path;

        internal LanguageSetting(string path) => _path = path;

        public string Name => "onec.language";
        public string Caption => "Язык / Language";
        public ISettingControlBinding CreateControlBinding() => new Binding(this);

        private sealed class Binding : SettingControlBinding<LanguageSetting, ComboBox>
        {
            public Binding(LanguageSetting setting) : base(setting, null) { }

            public override ComboBox CreateControl()
            {
                var control = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
                control.Items.AddRange(Localization.Languages);
                return control;
            }

            public override void LoadSetting(SettingsSource settings, ComboBox control)
            {
                var code = Localization.ReadPreference(Setting._path);
                control.SelectedItem = Localization.Languages.First(language => language.Code == code);
            }

            public override void SaveSetting(SettingsSource settings, ComboBox control)
            {
                if (control.SelectedItem is Localization.Language language && language.Code != Localization.ReadPreference(Setting._path))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Setting._path)!);
                    File.WriteAllText(Setting._path, language.Code);
                }
            }
        }
    }
}
