using ThixNote.Core.Infrastructure;
using ThixNote.Core.Models;

namespace ThixNote.Core.Business;

/// <summary>
/// The libraries of this computer (docs/MATNOTE-CLIENT.md section 1): a notes folder each, kept nowhere else ("Dieser Computer"), on a MatNote server or in
/// MatCloud. The active one is what the rest of ThixNote reads – <see cref="SettingsService.NotesFolder"/> and <see cref="AppSettings.Cloud"/>; its entry
/// in <see cref="AppSettings.Libraries"/> holds them while another one is active. Only the active library syncs. Every library has its own sync index
/// and, on a MatNote server, its own state of the transport, so a switch never compares a folder with another library afresh. An installation of before
/// has one library, its notes folder ("main", whose index keeps the old file name).
/// </summary>
public static class LibraryService
{
    /// <summary>The library an installation of before has: its notes folder (and its MatCloud connection, if any).</summary>
    public const string MainId = "main";

    /// <summary>Raised after the active library changed or one was added, renamed or removed (any thread).</summary>
    public static event EventHandler? Changed;

    /// <summary>Every library, the active one with what it is now (its folder and connection as the settings say).</summary>
    public static IReadOnlyList<LibrarySettings> All()
    {
        var settings = SettingsService.Get();
        var active = ActiveId(settings);
        var list = settings.Libraries.Count > 0 ? settings.Libraries : [new LibrarySettings { Id = MainId, Name = DefaultName(settings.Cloud) }];
        return list.Select(library => library.Id == active ? Live(library, settings) : library).ToList();
    }

    /// <summary>The library that is open.</summary>
    public static LibrarySettings Active => All().First(library => library.Id == ActiveId(SettingsService.Get()));

    /// <summary>
    /// A new library with its own notes folder (made when missing) and no connection yet; the caller opens it (<see cref="Open"/>) and connects it
    /// (<see cref="SyncService.StartServerSignInAsync"/>, <see cref="SyncService.ConnectAsync"/>).
    /// </summary>
    public static LibrarySettings Add(string name, string notesFolder)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var title = (name ?? string.Empty).Trim();
        if (title.Length == 0)
        {
            throw new BusinessException(T("Bitte der Bibliothek einen Namen geben.", "Please give the library a name."), nameof(LibrarySettings.Name));
        }

        if (string.IsNullOrWhiteSpace(notesFolder) || !Path.IsPathRooted(notesFolder))
        {
            throw new BusinessException(T("Bitte einen vollständigen Ordnerpfad wählen.", "Please choose a full folder path."), nameof(LibrarySettings.NotesFolder));
        }

        var folder = Path.GetFullPath(notesFolder);
        if (All().Any(library => NoteLibrary.IsSamePath(FolderOf(library), folder)))
        {
            throw new BusinessException(T("Dieser Ordner gehört schon zu einer Bibliothek.", "This folder already belongs to a library."), nameof(LibrarySettings.NotesFolder));
        }

        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new BusinessException(F("Der Ordner kann nicht verwendet werden: {0}", "The folder can’t be used: {0}", exception.Message), nameof(LibrarySettings.NotesFolder));
        }

        var library = new LibrarySettings { Id = Guid.NewGuid().ToString("N"), Name = title, NotesFolder = folder };
        SettingsService.UpdateLibraries(settings => settings with { Libraries = [.. Stored(settings), library] });
        Changed?.Invoke(null, EventArgs.Empty);
        return library;
    }

    /// <summary>
    /// The folder a new library gets unless the person chooses another: beside the default notes folder, named after the library ("ThixNote Arbeit"),
    /// one that is not there yet and belongs to no library.
    /// </summary>
    public static string SuggestFolder(string name)
    {
        var parent = Path.GetDirectoryName(AppPaths.DefaultNotesFolder) ?? AppPaths.DefaultNotesFolder;
        var invalid = Path.GetInvalidFileNameChars();
        var clean = string.Join(' ', new string((name ?? string.Empty).Select(c => invalid.Contains(c) ? ' ' : c).ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.');
        var stem = clean.Length == 0 ? AppInfo.ProductName : $"{AppInfo.ProductName} {clean}";
        var taken = All().Select(FolderOf).ToList();
        var candidate = Path.Combine(parent, stem);
        for (var number = 2; Directory.Exists(candidate) || File.Exists(candidate) || taken.Any(folder => NoteLibrary.IsSamePath(folder, candidate)); number++)
        {
            candidate = Path.Combine(parent, $"{stem} ({number})");
        }

        return candidate;
    }

    /// <summary>Opens another library: the sync of the open one stops, its folder and connection are kept with it, and the other one starts.</summary>
    public static void Open(string id)
    {
        var settings = SettingsService.Get();
        if (id == ActiveId(settings))
        {
            return;
        }

        var target = All().FirstOrDefault(library => library.Id == id) ?? throw new BusinessException(T("Diese Bibliothek gibt es nicht mehr.", "This library no longer exists."));
        SyncService.Stop();
        SettingsService.UpdateLibraries(current => current with
        {
            Libraries = Stored(current),
            ActiveLibraryId = target.Id,
            NotesFolder = NoteLibrary.IsSamePath(FolderOf(target), AppPaths.DefaultNotesFolder) ? string.Empty : target.NotesFolder,
            Cloud = target.Cloud,
        });
        NoteSync.Reset();
        Directory.CreateDirectory(SettingsService.NotesFolder);
        Log.Info("Opened another library");
        Changed?.Invoke(null, EventArgs.Empty);
        if (!SyncService.LoopDisabledForTests)
        {
            SyncService.Start();
        }
    }

    public static void Rename(string id, string name)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var title = (name ?? string.Empty).Trim();
        if (title.Length == 0)
        {
            throw new BusinessException(T("Bitte der Bibliothek einen Namen geben.", "Please give the library a name."), nameof(LibrarySettings.Name));
        }

        SettingsService.UpdateLibraries(settings => settings with { Libraries = Stored(settings).Select(l => l.Id == id ? l with { Name = title } : l).ToList() });
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// "Trennen": the library leaves this computer – its connection is forgotten (the token too), its sync index and state go. The notes folder and the
    /// notes stay, and so do the notes on the server. The open library cannot be removed (open another one first).
    /// </summary>
    public static void Remove(string id)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var settings = SettingsService.Get();
        if (id == ActiveId(settings))
        {
            throw new BusinessException(T("Die geöffnete Bibliothek lässt sich nicht trennen – bitte erst eine andere öffnen.", "The open library can’t be disconnected – please open another one first."));
        }

        var library = Stored(settings).FirstOrDefault(l => l.Id == id);
        if (library is null)
        {
            return;
        }

        SyncService.ForgetToken(library.Cloud);
        foreach (var file in new[] { IndexFileOf(id), TransportStateFileOf(id) })
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.Warning($"A file of a removed library could not be deleted ({exception.GetType().Name})");
            }
        }

        SettingsService.UpdateLibraries(current => current with { Libraries = Stored(current).Where(l => l.Id != id).ToList() });
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>The sync index of the open library.</summary>
    internal static string IndexFile => IndexFileOf(ActiveId(SettingsService.Get()));

    /// <summary>What the MatNote transport keeps of the open library (ids, paths, revisions).</summary>
    internal static string TransportStateFile => TransportStateFileOf(ActiveId(SettingsService.Get()));

    internal static string IndexFileOf(string id) => id == MainId ? AppPaths.SyncIndexFile : Path.Combine(AppPaths.DataDirectory, $"sync-index-{id}.json");

    internal static string TransportStateFileOf(string id) => Path.Combine(AppPaths.DataDirectory, $"matnote-state-{id}.json");

    /// <summary>The name a library of before gets: where its notes are kept.</summary>
    internal static string DefaultName(CloudSettings cloud) => cloud.IsConnected ? cloud.Kind == CloudKind.MatNote ? "Server" : "MatCloud" : T("Dieser Computer", "This computer");

    private static string ActiveId(AppSettings settings)
        => settings.ActiveLibraryId is { } id && settings.Libraries.Any(l => l.Id == id) ? id : settings.Libraries.FirstOrDefault()?.Id ?? MainId;

    /// <summary>The list as it is stored, with the open library's entry brought up to date (its folder and connection now).</summary>
    private static List<LibrarySettings> Stored(AppSettings settings)
    {
        var active = ActiveId(settings);
        var list = settings.Libraries.Count > 0 ? settings.Libraries : [new LibrarySettings { Id = MainId, Name = DefaultName(settings.Cloud) }];
        return list.Select(library => library.Id == active ? Live(library, settings) : library).ToList();
    }

    private static LibrarySettings Live(LibrarySettings library, AppSettings settings)
        => library with { NotesFolder = settings.NotesFolder is { Length: > 0 } folder ? folder : AppPaths.DefaultNotesFolder, Cloud = settings.Cloud };

    /// <summary>The notes folder of a library (the one of before: the default notes folder).</summary>
    public static string FolderOf(LibrarySettings library) => library.NotesFolder is { Length: > 0 } folder ? folder : AppPaths.DefaultNotesFolder;
}
