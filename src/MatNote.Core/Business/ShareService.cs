using System.Globalization;
using System.Net;
using System.Text.Json;
using MatCloud.Contract;
using MatNote.Core.Infrastructure;
using MatNote.Core.Models;

namespace MatNote.Core.Business;

/// <summary>A folder somebody shares with the person (its subfolders come too, <see cref="ParentId"/> inside what is shared). Owner = the display name only.</summary>
public sealed record SharedFolder(long Id, long? ParentId, string Name, string Owner, bool CanEdit);

/// <summary>A note somebody shares with the person, alone or in a shared folder (<see cref="FolderId"/>).</summary>
public sealed record SharedNote(long Id, long? FolderId, string Title, string Type, string Owner, bool CanEdit)
{
    /// <summary>Markdown or plain text: read (and, when allowed, written) here. A protected note, rich text, Word … open in the browser.</summary>
    public bool OpensHere => Type is "markdown" or "text";
}

/// <summary>What others share with the person ("Mit mir geteilt").</summary>
public sealed record SharedWithMe(IReadOnlyList<SharedFolder> Folders, IReadOnlyList<SharedNote> Notes)
{
    public static readonly SharedWithMe Empty = new([], []);
}

/// <summary>The text of a shared note as the server has it now; <see cref="Revision"/> goes along with a save.</summary>
public sealed record SharedNoteText(long Id, string Title, string Type, string Text, string Revision, bool CanEdit);

/// <summary>Somebody changed the shared note meanwhile: the save was refused, <see cref="Current"/> is the note as it is now.</summary>
public sealed class SharedNoteChangedException(SharedNoteText current) : Exception(T("Die Notiz wurde inzwischen geändert.", "The note was changed in the meantime."))
{
    public SharedNoteText Current { get; } = current;
}

/// <summary>What is shared: one of the person's own notes or folders of the open library, by MatNote's id.</summary>
public sealed record ShareTarget(long? NoteId, long? FolderId, string Name)
{
    public bool IsFolder => FolderId is not null;
}

/// <summary>
/// A share of the person's own note or folder: with a person (<see cref="UserName"/> as the owner typed it, <see cref="Name"/> the display name) or a link
/// (<see cref="Url"/>, <see cref="Label"/>, password yes/no, downloads, views). <see cref="Until"/> = the last day it works. In "Von mir geteilt" it also names what
/// is shared (<see cref="Title"/>) and where that is here (<see cref="LocalPath"/>, null when this computer does not have it as a file).
/// </summary>
public sealed record NoteShare(
    long Id, bool IsLink, long? NoteId, long? FolderId, string? UserName, string? Name, bool CanEdit, DateOnly? Until, bool HasPassword, bool AllowDownload,
    string? Label, string? Url, int Views, string? Title = null, string? LocalPath = null)
{
    /// <summary>Whom or what it is for, in a word: the person's display name and sign-in name, or the link's label.</summary>
    public string Who => IsLink
        ? Label is { Length: > 0 } label ? F("Link „{0}“", "Link “{0}”", label) : "Link"
        : Name is { Length: > 0 } name && !string.Equals(name, UserName, StringComparison.Ordinal) ? $"{name} ({UserName})" : UserName ?? Name ?? string.Empty;
}

/// <summary>A new link: optional password (4 characters at least), last day, whether the visitor may download, a label only the owner sees.</summary>
public sealed record LinkOptions(string? Password = null, DateOnly? Until = null, bool AllowDownload = true, string? Label = null);

/// <summary>
/// Sharing with a library on a MatNote server (docs/MATNOTE-CLIENT.md 5c.3, MatNote docs/APP-API.md): what others share with the person ("Mit mir geteilt",
/// read and written through the API – never files in the notes folder, decision D3), the shares of the person's own notes and folders ("Freigeben": a person by
/// the exact sign-in name, never a list of people; a link with password, last day and downloads) and all of them ("Von mir geteilt"). MatNote decides every rule;
/// its refusals come back as <see cref="BusinessException"/>s at their field (<see cref="UserNameField"/>, <see cref="PasswordField"/>, <see cref="UntilField"/>).
/// A library on this computer or in MatCloud has no sharing. Nothing here logs a title, a text, a name or a password.
/// </summary>
public static class ShareService
{
    public const string UserNameField = "ShareUserName";
    public const string PasswordField = "SharePassword";
    public const string UntilField = "ShareUntil";

    private static readonly Dictionary<string, IReadOnlyList<string>> FeaturesByAccount = [];

    /// <summary>The open library is on a MatNote server, or in a MatCloud with MatNote's module, and connected (and the cloud allowed): sharing can be offered.</summary>
    public static bool IsAvailable
    {
        get
        {
            var cloud = SettingsService.Get().Cloud;
            return cloud.IsConnected && SyncService.SpeaksMatNote(cloud) && !AccessPolicy.IsCloudDisabled;
        }
    }

    /// <summary>What the server can (<c>shares</c>, <c>links</c>, <c>sharedFolders</c>, <c>myShares</c>), asked once per account; an older MatNote has none.</summary>
    public static async Task<IReadOnlyList<string>> FeaturesAsync(CancellationToken cancellationToken = default)
    {
        var account = AccountOf(SettingsService.Get().Cloud);
        lock (FeaturesByAccount)
        {
            if (FeaturesByAccount.TryGetValue(account, out var known))
            {
                return known;
            }
        }

        var me = await CallAsync(client => client.MeAsync(cancellationToken), cancellationToken);
        IReadOnlyList<string> features = me.Features ?? [];
        lock (FeaturesByAccount)
        {
            FeaturesByAccount[account] = features;
        }

        return features;
    }

    /// <summary>What others share with the person now.</summary>
    public static async Task<SharedWithMe> SharedWithMeAsync(CancellationToken cancellationToken = default)
    {
        var shared = await CallAsync(client => client.SharedAsync(cancellationToken), cancellationToken);
        return new SharedWithMe(
            shared.Folders.Select(f => new SharedFolder(f.Id, f.ParentId, f.Name, f.Owner, IsEdit(f.Permission))).ToList(),
            shared.Notes.Select(n => new SharedNote(n.Id, n.FolderId, n.Title, n.Type, n.Owner, IsEdit(n.Permission))).ToList());
    }

    /// <summary>The text of a shared note (Markdown or plain text) as the server has it now.</summary>
    public static async Task<SharedNoteText> OpenAsync(SharedNote note, CancellationToken cancellationToken = default)
    {
        if (!note.OpensHere)
        {
            throw new BusinessException(T("Diese Notiz öffnet sich im Browser.", "This note opens in the browser."));
        }

        var current = await CallAsync(client => client.GetNoteAsync(note.Id, cancellationToken), cancellationToken);
        return TextOf(current, note.CanEdit);
    }

    /// <summary>
    /// Saves the text of a shared note the person may edit, with the revision it was opened at: when somebody changed it meanwhile nothing is overwritten
    /// (<see cref="SharedNoteChangedException"/> with the note as it is now).
    /// </summary>
    public static async Task<SharedNoteText> SaveAsync(SharedNoteText note, string text, CancellationToken cancellationToken = default)
    {
        if (!note.CanEdit)
        {
            throw new BusinessException(T("Diese Notiz ist nur zum Lesen freigegeben.", "This note is shared read-only."));
        }

        try
        {
            var saved = await CallAsync(client => client.UpdateNoteAsync(note.Id, note.Revision, null, null, null, text ?? string.Empty, null, cancellationToken), cancellationToken);
            Log.Info("Saved a shared note");
            return TextOf(saved, note.CanEdit);
        }
        catch (MatNoteConflict conflict)
        {
            throw new SharedNoteChangedException(TextOf(conflict.Current, note.CanEdit));
        }
    }

    /// <summary>The address of a note in the browser (other types, protected notes): MatNote's page of the note.</summary>
    public static string BrowserUrlOf(long noteId) => $"{SyncService.BrowserBaseOf(SettingsService.Get().Cloud)}/Notes/View?id={noteId.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>
    /// One of the person's own notes or folders of the open library by its path here (a note file, or a folder below the notes folder). One the server does not
    /// have yet (not synced) cannot be shared yet.
    /// </summary>
    public static ShareTarget TargetOf(string path, bool isFolder)
    {
        var notesFolder = SettingsService.NotesFolder;
        var relative = Path.GetRelativePath(notesFolder, path).Replace('\\', '/');
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) || relative == ".")
        {
            throw new BusinessException(isFolder ? T("Nur Ordner dieser Bibliothek lassen sich freigeben.", "Only folders of this library can be shared.") : T("Nur Notizen dieser Bibliothek lassen sich freigeben.", "Only notes of this library can be shared."));
        }

        var state = State();
        var name = isFolder ? Path.GetFileName(path.TrimEnd('/', '\\')) : Path.GetFileNameWithoutExtension(path);
        if (isFolder)
        {
            return state?.FolderIdOf(relative) is { } folderId
                ? new ShareTarget(null, folderId, name)
                : throw new BusinessException(T("Dieser Ordner ist noch nicht auf dem Server. Sobald er abgeglichen ist, lässt er sich freigeben.", "This folder is not on the server yet. As soon as it is synced, you can share it."));
        }

        var noteId = state?.Paths.FirstOrDefault(p => string.Equals(p.Value, relative, StringComparison.OrdinalIgnoreCase)).Key ?? 0;
        return noteId > 0
            ? new ShareTarget(noteId, null, name)
            : throw new BusinessException(T("Diese Notiz ist noch nicht auf dem Server. Sobald sie abgeglichen ist, lässt sie sich freigeben.", "This note is not on the server yet. As soon as it is synced, you can share it."));
    }

    /// <summary>The shares of one of the person's own notes or folders.</summary>
    public static async Task<IReadOnlyList<NoteShare>> SharesOfAsync(ShareTarget target, CancellationToken cancellationToken = default)
        => (await CallAsync(client => client.SharesOfAsync(target.NoteId, target.FolderId, cancellationToken), cancellationToken)).Select(Map).ToList();

    /// <summary>Shares with one person, named by the exact sign-in name (the same person again changes their share).</summary>
    public static async Task<NoteShare> ShareWithPersonAsync(ShareTarget target, string userName, bool canEdit, DateOnly? until = null, CancellationToken cancellationToken = default)
    {
        var name = (userName ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            throw new BusinessException(T("Bitte den Anmeldenamen der Person angeben.", "Please enter the person’s sign-in name."), UserNameField);
        }

        CheckUntil(until);
        var share = await CallAsync(client => client.CreateShareAsync(new
        {
            noteId = target.NoteId,
            folderId = target.FolderId,
            kind = "person",
            userName = name,
            permission = canEdit ? "edit" : "read",
            until = Day(until),
        }, cancellationToken), cancellationToken);
        Log.Info("Shared with a person");
        return Map(share);
    }

    /// <summary>A new link: anyone with it reads (no account), with the options given.</summary>
    public static async Task<NoteShare> CreateLinkAsync(ShareTarget target, LinkOptions options, CancellationToken cancellationToken = default)
    {
        var password = string.IsNullOrEmpty(options.Password) ? null : options.Password;
        if (password is { Length: < 4 })
        {
            throw new BusinessException(T("Das Passwort braucht mindestens 4 Zeichen.", "The password needs at least 4 characters."), PasswordField);
        }

        CheckUntil(options.Until);
        var share = await CallAsync(client => client.CreateShareAsync(new
        {
            noteId = target.NoteId,
            folderId = target.FolderId,
            kind = "link",
            password,
            until = Day(options.Until),
            allowDownload = options.AllowDownload,
            label = string.IsNullOrWhiteSpace(options.Label) ? null : options.Label.Trim(),
        }, cancellationToken), cancellationToken);
        Log.Info("Made a link share");
        return Map(share);
    }

    /// <summary>A person's share may read or edit.</summary>
    public static async Task<NoteShare> ChangePermissionAsync(NoteShare share, bool canEdit, CancellationToken cancellationToken = default)
        => Map(await CallAsync(client => client.UpdateShareAsync(share.Id, new { permission = canEdit ? "edit" : "read" }, cancellationToken), cancellationToken));

    /// <summary>Ends a share: the person or the link no longer gets in.</summary>
    public static async Task StopAsync(NoteShare share, CancellationToken cancellationToken = default)
    {
        await CallAsync<object?>(async client =>
        {
            await client.DeleteShareAsync(share.Id, cancellationToken);
            return null;
        }, cancellationToken);
        Log.Info("Stopped a share");
    }

    /// <summary>
    /// Every share of the person's own notes and folders ("Von mir geteilt"), newest first, each with where it is here. A server without the list (an older
    /// MatNote) gives none (<see cref="FeaturesAsync"/> says <c>myShares</c>).
    /// </summary>
    public static async Task<IReadOnlyList<NoteShare>> SharedByMeAsync(CancellationToken cancellationToken = default)
    {
        if (!(await FeaturesAsync(cancellationToken)).Contains("myShares"))
        {
            return [];
        }

        var shares = await CallAsync(client => client.MySharesAsync(cancellationToken), cancellationToken);
        var state = State();
        var notesFolder = SettingsService.NotesFolder;
        string? Local(string? relative) => relative is null ? null : Path.Combine(notesFolder, relative.Replace('/', Path.DirectorySeparatorChar));
        return shares.Select(share => Map(share) with
        {
            LocalPath = share.NoteId is { } note
                ? Local(state?.Paths.GetValueOrDefault(note))
                : share.FolderId is { } folder ? Local(state?.FolderPath(folder)) : null,
        }).ToList();
    }

    /// <summary>Tests forget what the servers could.</summary>
    internal static void ResetForTests()
    {
        lock (FeaturesByAccount)
        {
            FeaturesByAccount.Clear();
        }
    }

    // ---- plumbing ----

    private static async Task<T> CallAsync<T>(Func<MatNoteClient, Task<T>> call, CancellationToken cancellationToken)
    {
        using var client = await Task.Run(SyncService.OpenServerClient, cancellationToken);
        try
        {
            return await call(client);
        }
        catch (CloudException exception) when (exception.IsUnauthorized)
        {
            SyncService.DeviceRefused();
            throw new BusinessException(CoreLanguage.T("Dieses Gerät ist am Server nicht mehr angemeldet – bitte unter Einstellungen › Verbindungen neu verbinden.", "This device is no longer signed in to the server – please connect again under Settings › Connections."));
        }
        catch (CloudException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            throw new BusinessException(CoreLanguage.T("Das gibt es auf dem Server nicht (mehr), oder es ist nicht für dich freigegeben.", "This does not exist on the server (anymore), or it is not shared with you."));
        }
        catch (CloudException exception) when ((int)exception.StatusCode == 422)
        {
            throw new BusinessException(exception.Message, exception.Field switch
            {
                "userName" => UserNameField,
                "password" => PasswordField,
                "until" => UntilField,
                _ => null,
            });
        }
        catch (CloudException exception)
        {
            throw new BusinessException(exception.Message);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException
                                          || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new BusinessException(CoreLanguage.T("Der Server ist gerade nicht erreichbar – bitte später noch einmal.", "The server can’t be reached right now – please try again later."));
        }
    }

    /// <summary>The transport's state of the open library (ids and paths, never a text), or null when it belongs to another account.</summary>
    internal static MatNoteState? State()
    {
        var file = LibraryService.TransportStateFile;
        var state = MatNoteState.Load(file);
        return state.Account == AccountOf(SettingsService.Get().Cloud) ? state : null;
    }

    private static string AccountOf(CloudSettings cloud) => SyncService.AccountKeyOf(cloud);

    private static SharedNoteText TextOf(MatNoteNote note, bool canEdit) => new(note.Id, note.Title, note.Type, note.Content ?? string.Empty, note.Revision, canEdit);

    private static NoteShare Map(MatNoteShare share) => new(
        share.Id,
        share.Kind == "link",
        share.NoteId,
        share.FolderId,
        share.UserName,
        share.Name,
        IsEdit(share.Permission),
        DateOnly.TryParseExact(share.Until, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var until) ? until : null,
        share.HasPassword,
        share.AllowDownload,
        share.Label,
        share.Url,
        share.Views,
        share.Title);

    private static bool IsEdit(string? permission) => string.Equals(permission, "edit", StringComparison.OrdinalIgnoreCase);

    private static string? Day(DateOnly? day) => day?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static void CheckUntil(DateOnly? until)
    {
        if (until is { } day && day < DateOnly.FromDateTime(AppClock.Now.LocalDateTime))
        {
            throw new BusinessException(T("Der letzte Tag darf nicht in der Vergangenheit liegen.", "The last day can’t be in the past."), UntilField);
        }
    }
}
