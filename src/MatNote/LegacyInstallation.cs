using MatDesktop;
using MatNote.Core.Business;
using MatNote.Core.Infrastructure;
using MatNote.Core.Models;
using MatNote.Core.Platform.Mac;

namespace MatNote;

/// <summary>
/// MatNote was called ThixNote until 1.1 (exe, setup, bundle info.schmoldt.thixnote, folders, manifest thixnote-update.json). An installed ThixNote still
/// asks thixnote-update.json: the desktop workflow writes it as a copy of matnote-update.json, so its updater installs MatNote (Windows: MatNoteSetup.exe
/// --update; macOS: MatNote.app in the place of ThixNote.app). Here MatNote takes over what the old one leaves (MatDesktop's <see cref="MatLegacyInstall"/>,
/// the note app's part in <see cref="ThixNoteTakeover"/>):
///  - <see cref="AdoptBeforeFirstInstall"/> (Windows, the setup before a first install): a running ThixNote ends, its data folder (settings with the
///    libraries and the protected device tokens, sync indexes, the states of MatNote libraries) moves to MatNote's once, its default notes folder
///    Dokumente/ThixNote is written into the settings.
///  - <see cref="ChoicesForFirstInstall"/>: the first install keeps ThixNote's autostart, desktop shortcut, automatic updates, tray and file types.
///  - <see cref="AfterFirstInstall"/> (Windows): ThixNote's shortcuts, autostart, uninstall entry, program folder and file types go right away – the
///    Start menu then only offers MatNote.
///  - <see cref="TakeOver"/> (every start of the installed MatNote): macOS moves ThixNote.app to MatNote.app first; then the same adoption, and what is
///    left of ThixNote goes in the background.
/// The device tokens are read with ThixNote's DPAPI entropy or Keychain service when MatNote's do not open them (TokenStore).
/// </summary>
internal static class LegacyInstallation
{
    public static readonly MatLegacyNames Names = new(ThixNoteTakeover.OldProduct, AppInfo.ProductName, ThixNoteTakeover.OldBundleId);

    private static MatLegacyInstall Legacy => new(Names, AppPaths.DataDirectory, log: Log.Info);

    /// <summary>Only the installed MatNote (never a development run, one with its own data folder, the self test or a snapshot).</summary>
    public static bool AppliesTo(string executablePath) =>
        !AppPaths.HasOverride && !AppInfo.IsLocalBuild &&
        (OperatingSystem.IsWindows() ? InstallService.IsInstalledExecutable(executablePath) : OperatingSystem.IsMacOS() && MatLegacyInstall.BundleOf(executablePath) is not null);

    /// <summary>Windows: the install options of a first install – ThixNote's where the command line says nothing.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static InstallChoices? ChoicesForFirstInstall(InstallChoices? choices)
    {
        if (InstallService.IsInstalled || AppPaths.HasOverride || AppInfo.IsLocalBuild)
        {
            return choices;
        }

        var legacy = Legacy;
        var (desktopShortcut, autostart) = legacy.ChoicesOfOldInstallation();
        var adopted = legacy.EarlierAdoption == MatLegacyAdoption.Adopted;
        var settings = SettingsService.Get();
        var old = new InstallChoices(desktopShortcut, autostart, adopted ? settings.InstallUpdatesAutomatically : null, ThixNoteTakeover.OldFileTypes(),
            adopted ? settings.MinimizeToTray : null);
        return old == new InstallChoices() ? choices : (choices ?? new InstallChoices()).Over(old);
    }

    /// <summary>
    /// Windows, the setup before a first install (quiet, "--update" from ThixNote's updater, or the assistant): the install writes settings.json (the
    /// automatic updates), which would count as data of MatNote's own, so ThixNote's data is taken over first.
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

    /// <summary>Windows, right after the setup installed MatNote: what is left of ThixNote goes now (its Start menu entry would start the old program).</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static void AfterFirstInstall()
    {
        if (AppPaths.HasOverride || AppInfo.IsLocalBuild)
        {
            return;
        }

        Remove(Legacy, InstallService.InstalledExecutable);
    }

    /// <summary>
    /// At the start of the installed MatNote, before anything reads the data folder. Returns false when MatNote must end now (macOS: it moves its bundle
    /// and opens again). The removal runs in the background (a folder in use is tried a few times).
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
            legacy.StartRename(oldBundle, Path.Combine(Path.GetTempPath(), "matnote-rename"), Path.Combine(AppPaths.LogDirectory, "update.log"));
            return false;
        }

        var adoptedNow = Adopt(legacy);
        if (adoptedNow && OperatingSystem.IsMacOS())
        {
            // ThixNote opened protected notes; MatNote's bundle id is another one, Launch Services would ask for an app
            MakeDefaultForProtectedNotes();
        }

        _ = Task.Run(() => Remove(legacy, executablePath));
        return true;
    }

    /// <summary>A running ThixNote ends, then its data folder moves here (once) and its default notes folder is kept. True when it moved now.</summary>
    private static bool Adopt(MatLegacyInstall legacy)
    {
        if (legacy.EarlierAdoption is not null)
        {
            return false;
        }

        legacy.StopOldProcesses();
        if (legacy.AdoptData(Path.GetFileName(AppPaths.SettingsFile)) != MatLegacyAdoption.Adopted)
        {
            return false;
        }

        SettingsStore.Reset();
        ThixNoteTakeover.PinNotesFolder();
        return true;
    }

    private static void Remove(MatLegacyInstall legacy, string executablePath)
    {
        legacy.RemoveOldInstallation(executablePath,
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
            });
        if (OperatingSystem.IsWindows())
        {
            ThixNoteTakeover.RemoveOldFileTypes();
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private static void MakeDefaultForProtectedNotes()
    {
        try
        {
            MacFileAssociations.MakeDefault(MacAppBundle.BundleId, [".txts"]);
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            Log.Warning($"Protected notes could not be given to MatNote: {exception.GetType().Name}");
        }
    }
}
