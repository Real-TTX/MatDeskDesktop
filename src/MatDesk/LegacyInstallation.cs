using MatDesktop;
using MatDesk.Core.Business;
using MatDesk.Core.Infrastructure;
using MatDesk.Core.Models;

namespace MatDesk;

/// <summary>
/// MatDesk was called ThixDesk until 0.4.59 (exe, setup, bundle info.schmoldt.thixdesk, folders, manifest thixdesk-update.json). An installed ThixDesk still asks
/// thixdesk-update.json: the desktop workflow writes it as a copy of matdesk-update.json, so its updater installs MatDesk (Windows: MatDeskSetup.exe --update; macOS: MatDesk.app
/// in the place of ThixDesk.app). Here MatDesk takes over what the old one leaves (MatDesktop's <see cref="MatLegacyInstall"/>):
///  - <see cref="ChoicesForFirstInstall"/>: the first install keeps ThixDesk's autostart and desktop shortcut.
///  - <see cref="TakeOver"/> (every start of the installed MatDesk): macOS moves ThixDesk.app to MatDesk.app first; then a running ThixDesk ends, its data folder (settings and
///    everything else in it) moves to MatDesk's once, and its autostart, shortcuts, uninstall entry, program folder or bundle go.
/// The secrets (device tokens, keys, passwords) are read with ThixDesk's DPAPI entropy or Keychain service when MatDesk's do not open them (TokenStore).
/// </summary>
internal static class LegacyInstallation
{
    public static readonly MatLegacyNames Names = new("ThixDesk", "MatDesk", "info.schmoldt.thixdesk")
    {
        OldProgramFolderOnPath = true,
    };

    private static MatLegacyInstall Legacy => new(Names, AppPaths.DataDirectory, log: Log.Info);

    /// <summary>Only the installed MatDesk (never a development run, one with its own data folder, the self test or a snapshot).</summary>
    public static bool AppliesTo(string executablePath) =>
        !AppPaths.HasOverride && !AppInfo.IsLocalBuild &&
        (OperatingSystem.IsWindows() ? InstallService.IsInstalledExecutable(executablePath) : OperatingSystem.IsMacOS() && MatLegacyInstall.BundleOf(executablePath) is not null);

    /// <summary>Windows: the install options of a first install, ThixDesk's autostart, desktop shortcut and automatic updates where the command line says nothing.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static InstallChoices? ChoicesForFirstInstall(InstallChoices? choices)
    {
        if (InstallService.IsInstalled)
        {
            return choices;
        }

        var legacy = Legacy;
        var (desktopShortcut, autostart) = legacy.ChoicesOfOldInstallation();
        // the automatic updates as ThixDesk had them (its settings were taken over just before)
        bool? updates = legacy.EarlierAdoption == MatLegacyAdoption.Adopted ? SettingsService.Get().InstallUpdatesAutomatically : null;
        return desktopShortcut is null && autostart is null && updates is null
            ? choices
            : (choices ?? new InstallChoices()).Over(new InstallChoices(desktopShortcut, autostart, updates));
    }

    /// <summary>
    /// Windows, the setup before a first install (quiet, "--update" from ThixDesk's updater, or the assistant): the install writes settings.json (the automatic
    /// updates), which would count as data of MatDesk's own, so ThixDesk's data is taken over first.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static void AdoptBeforeFirstInstall()
    {
        if (AppPaths.HasOverride || AppInfo.IsLocalBuild || InstallService.IsInstalled)
        {
            return;
        }

        Adopt(Legacy);
    }

    /// <summary>
    /// At the start of the installed MatDesk, before anything reads the data folder. Returns false when MatDesk must end now (macOS: it moves its bundle and opens again).
    /// The removal runs in the background (a folder in use is tried a few times).
    /// </summary>
    public static bool TakeOver(string executablePath)
    {
        if (!AppliesTo(executablePath))
        {
            return true;
        }

        var legacy = Legacy;
        if (OperatingSystem.IsMacOS() && legacy.OldBundleToRename(executablePath) is { } oldBundle)
        {
            legacy.StartRename(oldBundle, Path.Combine(Path.GetTempPath(), "matdesk-rename"), Path.Combine(AppPaths.LogDirectory, "update.log"));
            return false;
        }

        Adopt(legacy);

        _ = Task.Run(() => legacy.RemoveOldInstallation(executablePath,
            enableAutostart: () =>
            {
                if (!AutostartService.IsEnabled())
                {
                    AutostartService.WriteEntry(executablePath);
                }
            },
            enableDesktopShortcut: () =>
            {
                if (OperatingSystem.IsWindows() && !InstallService.HasDesktopShortcut)
                {
                    InstallService.SetDesktopShortcut(true);
                }
            }));
        return true;
    }

    /// <summary>A running ThixDesk ends, then its data folder moves here (once).</summary>
    private static void Adopt(MatLegacyInstall legacy)
    {
        legacy.StopOldProcesses();
        if (legacy.AdoptData(Path.GetFileName(AppPaths.SettingsFile)) == MatLegacyAdoption.Adopted)
        {
            SettingsStore.Reset();
        }
    }
}
