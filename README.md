# Git Extensions 1C Tools Plugin

Plugin for Git Extensions that helps export and import 1C file infobase configuration files with `ibcmd`.

The plugin adds `1C tools` to Git Extensions and opens a two-tab operation window:

- `Import`
- `Export`

## Features

- Shows only file infobases from the local 1C infobase list.
- Ignores server infobases.
- Exports configuration files to the configured repository subdirectory, or to the repository root if the setting is empty.
- Imports configuration files from the configured repository subdirectory, or from the repository root if the setting is empty, applies them to the selected infobase, and opens Designer.
- Lists Git branches from the current repository.
- Selects the current branch by default.
- Runs `git checkout <branch>` before import/export if another branch is selected.
- Remembers the last user name for each infobase.
- Remembers the last selected infobase for each branch.
- Can filter infobases by a 1C group for each repository.

## Runtime Requirements

- Git Extensions.
- Git.
- 1C platform with `ibcmd.exe` and `1cv8.exe`.
- File infobases registered in the 1C launcher.

## Plugin Settings

Open Git Extensions plugin settings and configure:

```text
1C platform bin path
configuration.xml path
```

Example:

```text
C:\Program Files\1cv8\8.3.xx.xxxx\bin
```

If `1C platform bin path` is set, the plugin uses only that directory:

- `<1C platform bin path>\ibcmd.exe`
- `<1C platform bin path>\1cv8.exe`

If the setting is empty, the plugin searches for `ibcmd.exe` and `1cv8.exe` in `PATH`.

`configuration.xml path` is optional and is resolved relative to the repository root. It may point to a directory:

```text
src\cf
```

or to the file itself:

```text
src\cf\configuration.xml
```

If `configuration.xml path` is empty, the plugin uses the repository root and expects `configuration.xml` there.

## Local Data

The plugin stores per-user data in:

```text
%APPDATA%\GitExtensions.OneC.Ibcmd
```

Stored data:

- last user name for each infobase;
- last selected infobase for each branch;
- repository infobase group filter.

Passwords are not stored.

## Build

Build with:

```powershell
.\build-plugin.ps1
```

If Git Extensions is installed in a non-standard location, pass the path explicitly:

```powershell
.\build-plugin.ps1 -GitExtensionsPath "C:\Path\To\Git Extensions"
```

Alternatively, set:

```powershell
$env:GITEXTENSIONS_PATH = "C:\Path\To\Git Extensions"
```

The output assembly is created here:

```text
artifacts\Debug\GitExtensions.OneC.Ibcmd.dll
```

## Install

Install for the current Windows user:

```powershell
.\install-plugin.ps1
```

Or run by double-clicking:

```text
install-plugin.bat
```

By default the plugin is installed here:

```text
%LOCALAPPDATA%\GitExtensions\UserPlugins\GitExtensions.OneC.Ibcmd
```

Restart Git Extensions after installation.

For a simple distribution package, put these files into one folder or zip:

```text
GitExtensions.OneC.Ibcmd.dll
install-plugin.ps1
install-plugin.bat
```

Then run `install-plugin.bat` on the target PC.
