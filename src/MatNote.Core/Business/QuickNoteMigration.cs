using System.Text.Json;
using MatNote.Core.Models;

namespace MatNote.Core.Business;

/// <summary>
/// One-time takeover from QuickNote, the former name of MatNote: settings from AppData/QuickNote and the
/// notes folder Documents/QuickNote, which is moved to Documents/MatNote (stored note paths follow it).
/// </summary>
public static class QuickNoteMigration
{
    private const string FormerName = "QuickNote";

    private static readonly string FormerSettingsPath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), FormerName, "settings.json");

    private static readonly string FormerNotesFolder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), FormerName);

    /// <summary>Returns the taken over settings, or null if QuickNote left no settings behind.</summary>
    public static AppSettings? TryImport() => TryImport(FormerSettingsPath, FormerNotesFolder, Infrastructure.AppPaths.DefaultNotesFolder);

    public static AppSettings? TryImport(string formerSettingsPath, string formerNotesFolder, string notesFolder)
    {
        var settings = TryRead(formerSettingsPath);
        var usesFormerFolder = settings is null
            || string.IsNullOrWhiteSpace(settings.NotesFolder)
            || NoteLibrary.IsSamePath(settings.NotesFolder, formerNotesFolder);
        if (!usesFormerFolder)
        {
            return settings;
        }

        if (TryMoveFolder(formerNotesFolder, notesFolder))
        {
            settings = settings?.ReplaceFolder(formerNotesFolder, notesFolder);
        }
        else if (settings is not null && Directory.Exists(formerNotesFolder))
        {
            // Moving failed (e.g. a file is in use): keep working on the old folder rather than hiding the notes.
            settings = settings with { NotesFolder = formerNotesFolder };
        }

        return settings;
    }

    private static bool TryMoveFolder(string source, string target)
    {
        if (!Directory.Exists(source) || Directory.Exists(target))
        {
            return false;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            Directory.Move(source, target);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static AppSettings ReplaceFolder(this AppSettings settings, string formerFolder, string folder)
    {
        string Map(string path) => path.StartsWith(formerFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? folder + path[formerFolder.Length..]
            : path;

        return settings with
        {
            NotesFolder = folder,
            Favorites = settings.Favorites.Select(Map).ToList(),
            OpenFiles = settings.OpenFiles.Select(Map).ToList(),
            ActiveFile = settings.ActiveFile is null ? null : Map(settings.ActiveFile),
        };
    }

    private static AppSettings? TryRead(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Infrastructure.SettingsStore.SerializerOptions) : null;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
