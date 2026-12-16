using System.Globalization;
using System.Net;
using System.Text.Json;
using MatCloud.Contract;
using ThixNote.Core.Infrastructure;
using ThixNote.Domain;

namespace ThixNote.Core.Business;

/// <summary>
/// MatNote's API for apps as the items <see cref="NoteSync"/> knows (docs/MATNOTE-CLIENT.md section 2). A Markdown, plain text or protected note is an item
/// of <c>notes</c> with <c>{path, content}</c> or <c>{path, bytes}</c>, its path the folder path and the title made a file name; a folder is an item of
/// <c>folders</c> keyed by its path. The key of a note is the one NoteSync gave it, mapped to MatNote's id in <see cref="MatNoteState"/> (a note first
/// seen from the server: <c>n&lt;id&gt;</c>; MatCloud's old keys come from <c>legacy-ids</c>). A refused change (409) answers with MatNote's note as the
/// state of the server, which NoteSync applies (its conflict copy). Notes of other types (rich text, Word, …) are not files: they never come down; the
/// state keeps their title, type and folder (<see cref="MatNoteState.Others"/>), so that the list shows them and opens them in the browser (D2, 5c.4).
/// </summary>
internal sealed class MatNoteTransport(MatNoteClient client, string stateFile, string account) : ISyncTransport
{
    /// <summary>MatNote has no long poll for devices: the next round after this wait (a local change ends it at once).</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);

    private readonly MatNoteState _state = MatNoteState.Load(stateFile) is { } kept && kept.Account == account ? kept : new MatNoteState { Account = account };

    public async Task<SyncChangeSet> GetChangesAsync(long since, int limit, CancellationToken cancellationToken)
    {
        // a library new to this transport (a MatCloud library whose cloud got MatNote's module): the whole feed, whatever revision the index has from before
        if (!_state.LegacyDone)
        {
            await TakeLegacyIdsAsync(cancellationToken);
            since = 0;
        }

        if (since > 0 && !_state.OthersKnown)
        {
            await TakeOtherNotesAsync(cancellationToken);
        }

        _state.OthersKnown = true;

        var changes = await client.ChangesAsync(since > 0 ? since.ToString(CultureInfo.InvariantCulture) : null, cancellationToken);
        var items = new List<SyncItemDto>();
        var moved = new HashSet<long>();

        // folders first: a renamed or moved folder is its old path gone and its new one there, and its notes follow it
        foreach (var id in changes.DeletedFolders)
        {
            if (_state.FolderPath(id) is { } path)
            {
                items.Add(FolderItem(path, deleted: true));
            }

            _state.Folders.Remove(id);
        }

        foreach (var folder in changes.Folders)
        {
            var before = _state.FolderPath(folder.Id);
            var beforeTree = before is null ? [] : _state.Descendants(folder.Id);
            _state.Folders[folder.Id] = new MatNoteState.FolderEntry(folder.ParentId, folder.Name);
            var after = _state.FolderPath(folder.Id)!;
            if (before is not null && before != after)
            {
                items.Add(FolderItem(before, deleted: true));
                moved.Add(folder.Id);
                foreach (var inside in beforeTree)
                {
                    moved.Add(inside);
                }
            }

            items.Add(FolderItem(after, deleted: false));
        }

        // the notes in a folder that moved have a new path although they did not change: they come down again with it
        var notes = changes.Notes.ToDictionary(n => n.Id);
        foreach (var (noteId, _) in _state.Paths.Where(p => _state.NoteFolders.TryGetValue(p.Key, out var f) && f is { } folderId && moved.Contains(folderId)).ToList())
        {
            if (!notes.ContainsKey(noteId))
            {
                notes[noteId] = await client.GetNoteAsync(noteId, cancellationToken);
            }
        }

        foreach (var note in notes.Values.OrderBy(n => n.Revision.Length).ThenBy(n => n.Revision, StringComparer.Ordinal))
        {
            if (NoteItem(note) is { } item)
            {
                items.Add(item);
            }
            else if (_state.Paths.ContainsKey(note.Id))
            {
                // a note that is no file any more (its type changed): it leaves this folder
                items.Add(Tombstone(KeyOf(note.Id), Revision(note.Revision)));
                var other = _state.Others[note.Id];
                _state.Forget(note.Id);
                _state.Others[note.Id] = other;
            }
        }

        foreach (var id in changes.DeletedNotes)
        {
            if (_state.KeyFor(id) is { } key)
            {
                items.Add(Tombstone(key, Revision(changes.Revision)));
            }

            _state.Forget(id);
        }

        _state.Save(stateFile);
        return new SyncChangeSet(items, Revision(changes.Revision), changes.More);
    }

    public async Task<SyncPushResponse> PushAsync(SyncPushRequest request, CancellationToken cancellationToken)
    {
        var results = new List<SyncPushResult>();
        foreach (var item in request.Items)
        {
            results.Add(item.Collection == NoteItems.FoldersCollection
                ? await PushFolderAsync(item, cancellationToken)
                : await PushNoteAsync(item, cancellationToken));
            _state.Save(stateFile);
        }

        return new SyncPushResponse(results, 0);
    }

    public async Task WaitAsync(long revision, int seconds, CancellationToken cancellationToken)
        => await Task.Delay(seconds < PollInterval.TotalSeconds ? TimeSpan.FromSeconds(seconds) : PollInterval, cancellationToken);

    /// <summary>A MatNote server forgets a device on its page "Connected apps"; this computer only forgets its token.</summary>
    public Task LogoutAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public void Dispose() => client.Dispose();

    // ---- down ----

    private SyncItemDto? NoteItem(MatNoteNote note)
    {
        var extension = note.Type switch
        {
            "markdown" => ".md",
            "text" => ".txt",
            "protected" => ".txts",
            _ => null,
        };
        if (extension is null)
        {
            _state.Others[note.Id] = new MatNoteState.OtherEntry(note.Title, note.Type, note.FolderId, note.Revision);
            return null;
        }

        _state.Others.Remove(note.Id);

        // MatNote makes a protected note plain only when the person removes the protection on purpose (a plain text over it is refused): the first plain
        // state of a note this computer has as .txts carries the marker of that removal, as MatCloud's module gives it (CLAUDE.md, "A protected note …")
        var unprotected = note.Type != "protected" && _state.Paths.TryGetValue(note.Id, out var known) && known.EndsWith(".txts", StringComparison.OrdinalIgnoreCase);
        var folder = note.FolderId is { } f ? _state.FolderPath(f) : null;
        var path = _state.PathFor(note.Id, folder, NoteLibrary.SanitizeTitle(note.Title), extension);
        _state.NoteFolders[note.Id] = note.FolderId;
        _state.Revisions[note.Id] = note.Revision;
        var data = note.Type == "protected" ? new NoteData(path, Bytes: note.Bytes ?? string.Empty) : new NoteData(path, note.Content ?? string.Empty, Unprotected: unprotected ? true : null);
        return new SyncItemDto
        {
            Collection = NoteItems.NotesCollection,
            Key = KeyOf(note.Id),
            Data = NoteItems.Serialize(data),
            ContentHash = note.Hash,
            UpdatedAt = MomentOf(note.Revision),
            Source = note.Source,
            Revision = Revision(note.Revision),
        };
    }

    private string KeyOf(long noteId) => _state.KeyFor(noteId) ?? _state.Map("n" + noteId.ToString(CultureInfo.InvariantCulture), noteId);

    private static SyncItemDto FolderItem(string path, bool deleted) => new()
    {
        Collection = NoteItems.FoldersCollection,
        Key = path,
        UpdatedAt = AppClock.Now,
        IsDeleted = deleted,
    };

    private static SyncItemDto Tombstone(string key, long revision) => new()
    {
        Collection = NoteItems.NotesCollection,
        Key = key,
        UpdatedAt = AppClock.Now,
        IsDeleted = true,
        Revision = revision,
    };

    private async Task TakeLegacyIdsAsync(CancellationToken cancellationToken)
    {
        try
        {
            foreach (var legacy in await client.LegacyIdsAsync(cancellationToken))
            {
                if (legacy.Kind == "note" && _state.KeyFor(legacy.NewId) is null)
                {
                    _state.Map(legacy.OldKey, legacy.NewId);
                }
            }
        }
        catch (CloudException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            // an older MatNote: nothing moved here from anywhere
        }

        _state.LegacyDone = true;
    }

    /// <summary>
    /// A library synced before the notes of other types were kept (5c.4): the whole feed once, for those notes alone – the files are as they are.
    /// </summary>
    private async Task TakeOtherNotesAsync(CancellationToken cancellationToken)
    {
        string? since = null;
        for (var page = 0; page < 1000; page++)
        {
            var changes = await client.ChangesAsync(since, cancellationToken);
            foreach (var note in changes.Notes.Where(n => n.Type is not ("markdown" or "text" or "protected")))
            {
                _state.Others[note.Id] = new MatNoteState.OtherEntry(note.Title, note.Type, note.FolderId, note.Revision);
            }

            foreach (var id in changes.DeletedNotes)
            {
                _state.Others.Remove(id);
            }

            if (!changes.More || changes.Revision == since)
            {
                break;
            }

            since = changes.Revision;
        }
    }

    // ---- up ----

    private async Task<SyncPushResult> PushFolderAsync(SyncItemDto item, CancellationToken cancellationToken)
    {
        if (item.IsDeleted)
        {
            if (_state.FolderIdOf(item.Key) is { } id)
            {
                try
                {
                    await client.DeleteFolderAsync(id, cancellationToken);
                }
                catch (CloudException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
                {
                }

                foreach (var gone in _state.Descendants(id).Append(id))
                {
                    _state.Folders.Remove(gone);
                }
            }
        }
        else
        {
            await EnsureFolderAsync(item.Key, cancellationToken);
        }

        return new SyncPushResult(item.Collection, item.Key, 0, Applied: true);
    }

    private async Task<SyncPushResult> PushNoteAsync(SyncItemDto item, CancellationToken cancellationToken)
    {
        var id = _state.IdOf(item.Key);
        if (item.IsDeleted)
        {
            if (id is { } gone)
            {
                try
                {
                    await client.DeleteNoteAsync(gone, _state.Revisions.GetValueOrDefault(gone), cancellationToken);
                }
                catch (CloudException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
                {
                }
                catch (MatNoteConflict conflict)
                {
                    // changed on the server since: it stays, and comes back here
                    return Refused(item, conflict.Current);
                }

                _state.Forget(gone);
            }

            return new SyncPushResult(item.Collection, item.Key, 0, Applied: true);
        }

        var data = NoteItems.Parse(item.Data) ?? throw new CloudException(HttpStatusCode.BadRequest, T("Der Eintrag ist keine Notiz.", "The entry is not a note."));
        var (folderPath, title, type) = Split(data.Path);
        var folderId = folderPath is null ? null : await EnsureFolderAsync(folderPath, cancellationToken);
        var content = type == "protected" ? null : data.Content ?? string.Empty;
        var bytes = type == "protected" ? data.Bytes : null;
        try
        {
            MatNoteNote saved;
            if (id is not { } noteId)
            {
                saved = await client.CreateNoteAsync(title, type, folderId, content, bytes, cancellationToken);
                _state.Map(item.Key, saved.Id);
            }
            else
            {
                var @base = _state.Revisions.GetValueOrDefault(noteId);
                var known = _state.Paths.GetValueOrDefault(noteId);
                var wasProtected = known?.EndsWith(".txts", StringComparison.OrdinalIgnoreCase) == true;
                if (type == "protected" && !wasProtected && known is not null)
                {
                    saved = await client.ProtectAsync(noteId, @base, bytes ?? string.Empty, cancellationToken);
                    @base = saved.Revision;
                }
                else if (type != "protected" && wasProtected && data.Unprotected == true)
                {
                    saved = await client.UnprotectAsync(noteId, @base, content ?? string.Empty, cancellationToken);
                    @base = saved.Revision;
                }

                // what the path says: the title and the folder only when this computer changed them (a name made unique here never renames the note)
                var samePath = known is not null && string.Equals(known, data.Path, StringComparison.Ordinal);
                var sameFolder = _state.NoteFolders.TryGetValue(noteId, out var knownFolder) && knownFolder == folderId;
                saved = await client.UpdateNoteAsync(
                    noteId,
                    @base,
                    samePath ? null : title,
                    sameFolder || folderId is null ? null : folderId,
                    !sameFolder && folderId is null ? true : null,
                    content,
                    bytes,
                    cancellationToken);
            }

            _state.Paths[saved.Id] = data.Path;
            _state.NoteFolders[saved.Id] = saved.FolderId;
            _state.Revisions[saved.Id] = saved.Revision;
            return new SyncPushResult(item.Collection, item.Key, Revision(saved.Revision), Applied: true);
        }
        catch (MatNoteConflict conflict)
        {
            return Refused(item, conflict.Current);
        }
        catch (CloudException exception) when (exception.StatusCode == HttpStatusCode.NotFound && id is { } noteId)
        {
            // gone on the server meanwhile (purged from the trash): this computer's version comes back as a new note
            _state.Forget(noteId);
            _state.Unmap(item.Key);
            return await PushNoteAsync(item, cancellationToken);
        }
    }

    private SyncPushResult Refused(SyncItemDto item, MatNoteNote current)
    {
        var state = NoteItem(current) ?? Tombstone(item.Key, Revision(current.Revision));
        return new SyncPushResult(item.Collection, item.Key, state.Revision, Applied: false, state with { Key = item.Key });
    }

    /// <summary>The id of the folder at a path ("Arbeit/Projekte"), made on the server with its parents when it is not there.</summary>
    private async Task<long?> EnsureFolderAsync(string path, CancellationToken cancellationToken)
    {
        long? parent = null;
        var walked = string.Empty;
        foreach (var name in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            walked = walked.Length == 0 ? name : walked + "/" + name;
            if (_state.FolderIdOf(walked) is { } existing)
            {
                parent = existing;
                continue;
            }

            var made = await client.CreateFolderAsync(name, parent, cancellationToken);
            _state.Folders[made.Id] = new MatNoteState.FolderEntry(made.ParentId, made.Name);
            parent = made.Id;
        }

        return parent;
    }

    /// <summary>"Arbeit/Plan.md" → folder "Arbeit", title "Plan", type markdown.</summary>
    private static (string? Folder, string Title, string Type) Split(string path)
    {
        var slash = path.LastIndexOf('/');
        var folder = slash > 0 ? path[..slash] : null;
        var file = slash >= 0 ? path[(slash + 1)..] : path;
        var extension = Path.GetExtension(file).ToLowerInvariant();
        var type = extension switch
        {
            ".txts" => "protected",
            ".txt" => "text",
            _ => "markdown",
        };
        return (folder, Path.GetFileNameWithoutExtension(file), type);
    }

    /// <summary>MatNote's revision (microseconds, as text) as a number.</summary>
    private static long Revision(string revision) => long.TryParse(revision, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : 0;

    /// <summary>The moment of a revision (microseconds since 0001-01-01, UTC).</summary>
    private static DateTimeOffset MomentOf(string revision) => new(Revision(revision) * 10, TimeSpan.Zero);
}

/// <summary>
/// What <see cref="MatNoteTransport"/> keeps of a library (matnote-state-&lt;library&gt;.json in the data folder): NoteSync's key of every note and
/// MatNote's id, the path each note has here, its folder and the revision last seen, and the person's folders. Paths and ids, never a text.
/// </summary>
internal sealed class MatNoteState
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public sealed record FolderEntry(long? ParentId, string Name);

    /// <summary>A note of another type (rich text, Word, Excel, PDF, a file): no file here, listed and opened in the browser.</summary>
    public sealed record OtherEntry(string Title, string Type, long? FolderId, string Revision);

    /// <summary>The account the state belongs to (another one starts afresh, as NoteSync's index does).</summary>
    public string Account { get; set; } = string.Empty;

    /// <summary>NoteSync's key → MatNote's id.</summary>
    public Dictionary<string, long> Keys { get; set; } = [];

    /// <summary>The path a note has here (relative, forward slashes), by MatNote's id.</summary>
    public Dictionary<long, string> Paths { get; set; } = [];

    public Dictionary<long, long?> NoteFolders { get; set; } = [];

    public Dictionary<long, string> Revisions { get; set; } = [];

    public Dictionary<long, FolderEntry> Folders { get; set; } = [];

    /// <summary>The notes of other types by MatNote's id: their title, type, folder and revision – never a text.</summary>
    public Dictionary<long, OtherEntry> Others { get; set; } = [];

    /// <summary>The notes of other types were taken from the whole feed once (a library synced before they were kept had none).</summary>
    public bool OthersKnown { get; set; }

    /// <summary>The old keys of MatCloud's general sync were asked for once.</summary>
    public bool LegacyDone { get; set; }

    public static MatNoteState Load(string file)
    {
        try
        {
            return File.Exists(file) ? JsonSerializer.Deserialize<MatNoteState>(File.ReadAllText(file), SerializerOptions) ?? new MatNoteState() : new MatNoteState();
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Warning($"The state of the MatNote library could not be read ({exception.GetType().Name}); the notes are compared with the server again");
            return new MatNoteState();
        }
    }

    public void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temporary = file + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, SerializerOptions));
        File.Move(temporary, file, overwrite: true);
    }

    public string Map(string key, long id)
    {
        foreach (var old in Keys.Where(k => k.Value == id && k.Key != key).Select(k => k.Key).ToList())
        {
            Keys.Remove(old);
        }

        Keys[key] = id;
        return key;
    }

    public void Unmap(string key) => Keys.Remove(key);

    public long? IdOf(string key) => Keys.TryGetValue(key, out var id) ? id : null;

    public string? KeyFor(long id) => Keys.FirstOrDefault(k => k.Value == id).Key;

    public void Forget(long id)
    {
        Others.Remove(id);
        Paths.Remove(id);
        NoteFolders.Remove(id);
        Revisions.Remove(id);
        foreach (var key in Keys.Where(k => k.Value == id).Select(k => k.Key).ToList())
        {
            Keys.Remove(key);
        }
    }

    /// <summary>The path of a folder from the top ("Arbeit/Projekte"), its names made file names; null when it is not known.</summary>
    public string? FolderPath(long id)
    {
        var names = new List<string>();
        long? current = id;
        for (var depth = 0; current is { } c && depth < 32; depth++)
        {
            if (!Folders.TryGetValue(c, out var folder))
            {
                return null;
            }

            names.Insert(0, NoteLibrary.SanitizeTitle(folder.Name));
            current = folder.ParentId;
        }

        return string.Join('/', names);
    }

    public long? FolderIdOf(string path)
    {
        foreach (var id in Folders.Keys)
        {
            if (string.Equals(FolderPath(id), path, StringComparison.OrdinalIgnoreCase))
            {
                return id;
            }
        }

        return null;
    }

    /// <summary>Every folder below a folder.</summary>
    public List<long> Descendants(long id)
    {
        var result = new List<long>();
        var queue = new Queue<long>([id]);
        while (queue.Count > 0)
        {
            var parent = queue.Dequeue();
            foreach (var child in Folders.Where(f => f.Value.ParentId == parent).Select(f => f.Key))
            {
                result.Add(child);
                queue.Enqueue(child);
            }
        }

        return result;
    }

    /// <summary>
    /// The path a note gets here: its folder and its title as a file name; when another note of the folder has that name already, " (2)", " (3)" …
    /// A note keeps the path it has while its folder and title stay.
    /// </summary>
    public string PathFor(long id, string? folder, string title, string extension)
    {
        var stem = (folder is null ? string.Empty : folder + "/") + (title.Length == 0 ? NoteLibrary.DefaultTitle : title);
        if (Paths.TryGetValue(id, out var kept) && (kept.Equals(stem + extension, StringComparison.OrdinalIgnoreCase) || IsNumbered(kept, stem, extension)))
        {
            return kept;
        }

        var candidate = stem + extension;
        for (var n = 2; Paths.Any(p => p.Key != id && p.Value.Equals(candidate, StringComparison.OrdinalIgnoreCase)); n++)
        {
            candidate = $"{stem} ({n}){extension}";
        }

        Paths[id] = candidate;
        return candidate;
    }

    private static bool IsNumbered(string path, string stem, string extension)
        => path.StartsWith(stem + " (", StringComparison.OrdinalIgnoreCase) && path.EndsWith(")" + extension, StringComparison.OrdinalIgnoreCase);
}
