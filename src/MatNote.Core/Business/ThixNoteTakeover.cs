using System.Runtime.Versioning;
using MatNote.Core.Infrastructure;
using MatNote.Core.Models;
using MatNote.Core.Platform.Windows;

namespace MatNote.Core.Business;

/// <summary>
/// MatNote was called ThixNote until 1.1 (exe, setup, bundle info.schmoldt.thixnote, folders, manifest thixnote-update.json). MatDesktop's
/// MatLegacyInstall (the app's LegacyInstallation) moves ThixNote's data folder here and removes its autostart, shortcuts, uninstall entry and
/// program folder or bundle; this class adds what only a note app has:
/// <list type="bullet">
///   <item><see cref="PinNotesFolder"/>: ThixNote's notes lie in Dokumente/ThixNote when its settings say nothing – that folder is written into
///     the settings taken over, so the notes, the libraries and the sync index stay where they are (MatNote's own default is Dokumente/MatNote).</item>
///   <item><see cref="OldFileTypes"/> / <see cref="RemoveOldFileTypes"/> (Windows): the types ThixNote opened (ProgIDs ThixNote.&lt;ext&gt;) are
///     the first install's choice, then ThixNote's ProgIDs and its "Öffnen mit" entry go.</item>
/// </list>
/// Never throws for a file or registry problem: it is logged.
/// </summary>
public static class ThixNoteTakeover
{
    public const string OldProduct = "ThixNote";
    public const string OldBundleId = "info.schmoldt.thixnote";
    public const string OldExecutableName = OldProduct + ".exe";

    private static string? _oldDefaultNotesFolderForTests;

    /// <summary>The notes folder of ThixNote when its settings named none: Dokumente/ThixNote.</summary>
    public static string OldDefaultNotesFolder => _oldDefaultNotesFolderForTests ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), OldProduct);

    /// <summary>
    /// After ThixNote's settings were taken over: the notes folder and every library left at the default (empty) get ThixNote's default folder,
    /// when it is there. True when the settings changed.
    /// </summary>
    public static bool PinNotesFolder()
    {
        var old = OldDefaultNotesFolder;
        if (!Directory.Exists(old))
        {
            return false;
        }

        var settings = SettingsStore.Read();
        if (settings.NotesFolder is { Length: > 0 } && settings.Libraries.All(library => library.NotesFolder is { Length: > 0 }))
        {
            return false;
        }

        SettingsStore.Update(current => current with
        {
            NotesFolder = current.NotesFolder is { Length: > 0 } folder ? folder : old,
            Libraries = current.Libraries.Select(library => library.NotesFolder is { Length: > 0 } ? library : library with { NotesFolder = old }).ToList(),
        });
        Log.Info("The notes folder of ThixNote is kept");
        return true;
    }

    /// <summary>Windows: the extensions of installer.json that ThixNote opens now (its ProgID ThixNote.&lt;ext&gt; is their handler); null when none.</summary>
    [SupportedOSPlatform("windows")]
    public static IReadOnlyList<string>? OldFileTypes()
    {
        try
        {
            var types = FileAssociations.Registered(OldProduct, InstallerOptions.Config.FileTypes.Select(type => type.Extension));
            return types.Count == 0 ? null : types;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Warning($"ThixNote's file types could not be read: {exception.GetType().Name}");
            return null;
        }
    }

    /// <summary>Windows: ThixNote's ProgIDs, its "Öffnen mit" entries and Applications\ThixNote.exe go (MatNote has its own).</summary>
    [SupportedOSPlatform("windows")]
    public static void RemoveOldFileTypes()
    {
        try
        {
            var extensions = InstallerOptions.Config.FileTypes.Select(type => type.Extension).ToList();
            if (!FileAssociations.HasEntries(OldProduct, OldExecutableName, extensions))
            {
                return; // every start asks: nothing left, nothing told to the shell
            }

            FileAssociations.Unregister(OldProduct, OldExecutableName, extensions);
            Log.Info("ThixNote's file types removed");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Warning($"ThixNote's file types could not be removed: {exception.GetType().Name}");
        }
    }

    internal static void UseOldDefaultNotesFolderForTests(string? folder) => _oldDefaultNotesFolderForTests = folder;
}
