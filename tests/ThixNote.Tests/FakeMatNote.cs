using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ThixNote.Domain;

namespace ThixNote.Tests;

/// <summary>
/// A standalone MatNote server in memory (MatNote docs/APP-API.md, <c>/api/apps/v1</c>): the device sign-in (start, poll, allowed or refused in "the
/// browser" by <see cref="Approve"/> / <see cref="Deny"/>), the change feed, notes and folders with their revisions (409 with <c>current</c>, 409
/// <c>protected</c> for a text over a protected note), protect / unprotect, legacy ids and 401 for a disconnected device. One person signs in; other people
/// (<see cref="People"/>, by sign-in name) are only there to be shared with and to share with the person (<see cref="ShareWithAnna"/>,
/// <see cref="ShareFolderWithAnna"/>): <c>shared</c>, the shares of a note or folder, <c>POST|PUT|DELETE shares</c> and <c>GET shares</c> (off with
/// <see cref="HasMyShares"/> = an older MatNote).
/// </summary>
internal sealed class FakeMatNote : HttpMessageHandler
{
    public const string PersonName = "Anna";
    public const long PersonId = 7;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly object _gate = new();
    private readonly Dictionary<string, Code> _codes = [];
    private readonly HashSet<string> _tokens = [];
    private long _clock = 639_000_000_000_000_00; // microseconds; every change one more
    private long _nextId = 100;

    public sealed class Note
    {
        public long Id { get; init; }
        public long? FolderId { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Type { get; set; } = "markdown";
        public string? Content { get; set; }
        public string? Bytes { get; set; }
        public string? Source { get; set; }
        public long Updated { get; set; }
        public bool Deleted { get; set; }

        /// <summary>Somebody else's (their display name), shared with the person; null = the person's own.</summary>
        public string? Owner { get; set; }

        /// <summary>What the person may do with somebody else's note: read | edit.</summary>
        public string Permission { get; set; } = "read";
    }

    /// <summary>A share of the person's own note or folder.</summary>
    public sealed class Share
    {
        public long Id { get; init; }
        public string Kind { get; init; } = "person";
        public long? NoteId { get; init; }
        public long? FolderId { get; init; }
        public string? UserName { get; init; }
        public string Permission { get; set; } = "read";
        public string? Until { get; set; }
        public string? Password { get; set; }
        public bool AllowDownload { get; set; } = true;
        public string? Label { get; set; }
        public long Created { get; init; }
    }

    public sealed class Folder
    {
        public long Id { get; init; }
        public long? ParentId { get; set; }
        public string Name { get; set; } = string.Empty;
        public long Updated { get; set; }
        public bool Deleted { get; set; }

        public string? Owner { get; set; }

        public string Permission { get; set; } = "read";
    }

    private sealed class Code(string deviceCode, string userCode, string deviceName)
    {
        public string DeviceCode { get; } = deviceCode;
        public string UserCode { get; } = userCode;
        public string DeviceName { get; } = deviceName;
        public string State { get; set; } = "pending"; // pending | approved | denied | fetched
    }

    /// <summary>Every note, those in the trash too.</summary>
    public Dictionary<long, Note> AllNotes { get; } = [];

    public Dictionary<long, Folder> AllFolders { get; } = [];

    /// <summary>The person's own notes (not in the trash).</summary>
    public IEnumerable<Note> Notes => AllNotes.Values.Where(n => !n.Deleted && n.Owner is null);

    public IEnumerable<Folder> Folders => AllFolders.Values.Where(f => !f.Deleted && f.Owner is null);

    /// <summary>The other people of the server: sign-in name → display name.</summary>
    public Dictionary<string, string> People { get; } = new(StringComparer.Ordinal) { ["bea"] = "Bea Brandt", ["carl"] = "Carl" };

    public List<Share> Shares { get; } = [];

    /// <summary>The server has <c>GET shares</c> (feature myShares); off = an older MatNote.</summary>
    public bool HasMyShares { get; set; } = true;

    /// <summary>What <c>legacy-ids</c> answers; null: 404 (an older MatNote).</summary>
    public List<(string Kind, string OldKey, long NewId)>? LegacyIds { get; set; } = [];

    /// <summary>The user code of the last sign-in started.</summary>
    public string? LastUserCode { get; private set; }

    public string? LastClient { get; private set; }

    /// <summary>Every request, "METHOD path" (no bodies).</summary>
    public List<string> Requests { get; } = [];

    public long Revision => _clock;

    public void Approve(string userCode) => SetState(userCode, "approved");

    /// <summary>A token signed in elsewhere (MatCloud's device token, when this is MatNote's module in MatCloud).</summary>
    public void AcceptToken(string token)
    {
        lock (_gate)
        {
            _tokens.Add(token);
        }
    }

    public void Deny(string userCode) => SetState(userCode, "denied");

    /// <summary>The person disconnects every device on the page "Connected apps".</summary>
    public void DisconnectAll()
    {
        lock (_gate)
        {
            _tokens.Clear();
        }
    }

    // ---- what the browser does (the server's pages) ----

    public Note AddNote(string title, string type, string? content, long? folderId = null, string? bytes = null)
    {
        lock (_gate)
        {
            var note = new Note { Id = ++_nextId, Title = title, Type = type, Content = content, Bytes = bytes, FolderId = folderId, Updated = ++_clock };
            AllNotes[note.Id] = note;
            return note;
        }
    }

    public Folder AddFolder(string name, long? parentId = null)
    {
        lock (_gate)
        {
            var folder = new Folder { Id = ++_nextId, Name = name, ParentId = parentId, Updated = ++_clock };
            AllFolders[folder.Id] = folder;
            return folder;
        }
    }

    /// <summary>A change in the browser (no source).</summary>
    public void Edit(long id, Action<Note> change)
    {
        lock (_gate)
        {
            var note = AllNotes[id];
            change(note);
            note.Source = null;
            note.Updated = ++_clock;
        }
    }

    public void EditFolder(long id, Action<Folder> change)
    {
        lock (_gate)
        {
            var folder = AllFolders[id];
            change(folder);
            folder.Updated = ++_clock;
        }
    }

    public Note Find(string title) => Notes.Single(n => n.Title == title);

    /// <summary>Somebody shares a note of theirs with the person.</summary>
    public Note ShareWithAnna(string owner, string title, string content, string permission = "read", long? folderId = null, string type = "markdown")
    {
        lock (_gate)
        {
            var note = new Note { Id = ++_nextId, Title = title, Type = type, Content = content, FolderId = folderId, Owner = owner, Permission = permission, Updated = ++_clock };
            AllNotes[note.Id] = note;
            return note;
        }
    }

    /// <summary>Somebody shares a folder of theirs with the person (its subfolders and notes come with it).</summary>
    public Folder ShareFolderWithAnna(string owner, string name, string permission = "read", long? parentId = null)
    {
        lock (_gate)
        {
            var folder = new Folder { Id = ++_nextId, Name = name, ParentId = parentId, Owner = owner, Permission = permission, Updated = ++_clock };
            AllFolders[folder.Id] = folder;
            return folder;
        }
    }

    // ---- the API ----

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        const string prefix = "/api/apps/v1/";
        if (!path.StartsWith(prefix, StringComparison.Ordinal))
        {
            return Answer(HttpStatusCode.NotFound, new { error = "not_found" });
        }

        var route = path[prefix.Length..];
        var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
        var body = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken) is { Length: > 0 } text ? text : "null");
        var device = request.Headers.UserAgent.ToString();
        lock (_gate)
        {
            Requests.Add($"{request.Method} {route}");
            if (route == "device/start" && request.Method == HttpMethod.Post)
            {
                return Start(body);
            }

            if (route == "device/poll" && request.Method == HttpMethod.Post)
            {
                return Poll(body);
            }

            if (request.Headers.Authorization is not { Scheme: "Bearer", Parameter: { } token } || !_tokens.Contains(token))
            {
                return Answer(HttpStatusCode.Unauthorized, new { error = "unauthorized" });
            }

            var parts = route.Split('/');
            var method = request.Method.Method;
            return (method, parts) switch
            {
                ("GET", ["me"]) => Answer(HttpStatusCode.OK, new
                {
                    api = 1,
                    person = new { id = PersonId, name = PersonName },
                    server = new { name = "notes.example.test", kind = "matnote" },
                    types = new[] { "markdown", "text", "protected" },
                    features = HasMyShares ? new[] { "shares", "links", "sharedFolders", "myShares" } : new[] { "shares", "links", "sharedFolders" },
                }),
                ("GET", ["shared"]) => Shared(),
                ("GET", ["notes", var id, "shares"]) => OwnNote(id) is { } own ? Answer(HttpStatusCode.OK, new { shares = SharesOf(own.Id, null) }) : NotFound(),
                ("GET", ["folders", var id, "shares"]) => OwnFolder(id) is { } own ? Answer(HttpStatusCode.OK, new { shares = SharesOf(null, own.Id) }) : NotFound(),
                ("GET", ["shares"]) => HasMyShares ? Answer(HttpStatusCode.OK, new { shares = MyShares() }) : NotFound(),
                ("POST", ["shares"]) => CreateShare(body!),
                ("PUT", ["shares", var id]) => UpdateShare(id, body!),
                ("DELETE", ["shares", var id]) => DeleteShare(id),
                ("GET", ["changes"]) => Changes(query["since"]),
                ("GET", ["legacy-ids"]) => LegacyIds is null
                    ? Answer(HttpStatusCode.NotFound, new { error = "not_found" })
                    : Answer(HttpStatusCode.OK, new { ids = LegacyIds.Select(l => new { kind = l.Kind, oldKey = l.OldKey, newId = l.NewId }) }),
                ("GET", ["notes", var id]) => Live(id) is { } note ? Answer(HttpStatusCode.OK, Record(note)) : NotFound(),
                ("POST", ["notes"]) => Create(body!, SourceOf(device)),
                ("PUT", ["notes", var id]) => Update(id, body!, SourceOf(device)),
                ("DELETE", ["notes", var id]) => Delete(id, query["base"]),
                ("POST", ["notes", var id, "protect"]) => Protect(id, body!, SourceOf(device)),
                ("POST", ["notes", var id, "unprotect"]) => Unprotect(id, body!, SourceOf(device)),
                ("POST", ["folders"]) => CreateFolder(body!),
                ("DELETE", ["folders", var id]) => DeleteFolder(id),
                _ => NotFound(),
            };
        }
    }

    // ---- sharing ----

    private HttpResponseMessage Shared()
    {
        var folders = AllFolders.Values.Where(f => !f.Deleted && f.Owner is not null).ToList();
        var ids = folders.Select(f => f.Id).ToHashSet();
        return Answer(HttpStatusCode.OK, new
        {
            folders = folders.Select(f => new { id = f.Id, parentId = f.ParentId is { } p && ids.Contains(p) ? p : (long?)null, name = f.Name, owner = f.Owner, permission = f.Permission }),
            notes = AllNotes.Values.Where(n => !n.Deleted && n.Owner is not null).Select(n => new
            {
                id = n.Id,
                folderId = n.FolderId is { } f && ids.Contains(f) ? f : (long?)null,
                title = n.Title,
                type = n.Type,
                owner = n.Owner,
                permission = n.FolderId is { } folder && AllFolders.TryGetValue(folder, out var shared) ? shared.Permission : n.Permission,
                revision = Text(n.Updated),
            }),
        });
    }

    private Note? OwnNote(string id) => Live(id) is { Owner: null } note ? note : null;

    private Folder? OwnFolder(string id) => long.TryParse(id, out var value) && AllFolders.TryGetValue(value, out var folder) && !folder.Deleted && folder.Owner is null ? folder : null;

    private IEnumerable<object> SharesOf(long? noteId, long? folderId)
        => Shares.Where(s => s.NoteId == noteId && s.FolderId == folderId).OrderByDescending(s => s.Created).Select(s => ShareRecord(s, null)).ToList();

    private IEnumerable<object> MyShares()
        => Shares.Where(s => s.NoteId is { } n ? Live(n) is not null : AllFolders.TryGetValue(s.FolderId!.Value, out var f) && !f.Deleted)
            .OrderByDescending(s => s.Created)
            .Select(s => ShareRecord(s, s.NoteId is { } n ? AllNotes[n].Title : AllFolders[s.FolderId!.Value].Name))
            .ToList();

    private HttpResponseMessage CreateShare(JsonNode body)
    {
        var noteId = body["noteId"]?.GetValue<long?>();
        var folderId = noteId is null ? body["folderId"]?.GetValue<long?>() : null;
        if ((noteId is { } n && OwnNote(n.ToString(CultureInfo.InvariantCulture)) is null) || (folderId is { } f && OwnFolder(f.ToString(CultureInfo.InvariantCulture)) is null)
            || (noteId is null && folderId is null))
        {
            return NotFound();
        }

        var kind = body["kind"]?.GetValue<string>();
        var until = body["until"]?.GetValue<string>();
        if (until is { Length: > 0 } && string.CompareOrdinal(until, DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) < 0)
        {
            return Invalid("until", "Der letzte Tag liegt in der Vergangenheit.");
        }

        if (kind == "person")
        {
            var userName = body["userName"]?.GetValue<string>()?.Trim() ?? string.Empty;
            if (!People.ContainsKey(userName))
            {
                return Invalid("userName", "Mit diesem Namen lässt sich nicht teilen.");
            }

            var permission = body["permission"]?.GetValue<string>() == "edit" ? "edit" : "read";
            if (Shares.FirstOrDefault(s => s.Kind == "person" && s.UserName == userName && s.NoteId == noteId && s.FolderId == folderId) is { } existing)
            {
                existing.Permission = permission;
                existing.Until = until;
                return Answer(HttpStatusCode.Created, ShareRecord(existing, null));
            }

            var share = new Share { Id = ++_nextId, Kind = "person", NoteId = noteId, FolderId = folderId, UserName = userName, Permission = permission, Until = until, Created = ++_clock };
            Shares.Add(share);
            return Answer(HttpStatusCode.Created, ShareRecord(share, null));
        }

        if (kind == "link")
        {
            var password = body["password"]?.GetValue<string>();
            if (password is { Length: < 4 })
            {
                return Invalid("password", "Mindestens 4 Zeichen.");
            }

            var share = new Share
            {
                Id = ++_nextId, Kind = "link", NoteId = noteId, FolderId = folderId, Until = until, Password = password,
                AllowDownload = body["allowDownload"]?.GetValue<bool>() ?? true, Label = body["label"]?.GetValue<string>(), Created = ++_clock,
            };
            Shares.Add(share);
            return Answer(HttpStatusCode.Created, ShareRecord(share, null));
        }

        return Invalid("kind", "person oder link");
    }

    private HttpResponseMessage UpdateShare(string id, JsonNode body)
    {
        if (Shares.FirstOrDefault(s => s.Id.ToString(CultureInfo.InvariantCulture) == id) is not { } share)
        {
            return NotFound();
        }

        if (body["permission"]?.GetValue<string>() is { } permission)
        {
            share.Permission = permission == "edit" ? "edit" : "read";
        }

        if (body["until"]?.GetValue<string>() is { } until)
        {
            share.Until = until.Length == 0 ? null : until;
        }

        if (body["label"]?.GetValue<string>() is { } label)
        {
            share.Label = label;
        }

        return Answer(HttpStatusCode.OK, ShareRecord(share, null));
    }

    private HttpResponseMessage DeleteShare(string id)
    {
        var removed = Shares.RemoveAll(s => s.Id.ToString(CultureInfo.InvariantCulture) == id);
        return removed == 0 ? NotFound() : new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private object ShareRecord(Share share, string? title) => new
    {
        id = share.Id,
        kind = share.Kind,
        noteId = share.NoteId,
        folderId = share.FolderId,
        userName = share.UserName,
        name = share.UserName is { } user ? People[user] : null,
        permission = share.Kind == "link" ? "read" : share.Permission,
        until = share.Until,
        hasPassword = share.Password is not null,
        allowDownload = share.Kind == "link" && share.AllowDownload,
        label = share.Label,
        url = share.Kind == "link" ? $"https://notes.example.test/s/{share.Id}" : null,
        views = 0,
        title,
    };

    private static HttpResponseMessage Invalid(string field, string message) => Answer((HttpStatusCode)422, new { error = "invalid", field, message });

    private static string? SourceOf(string userAgent) => userAgent.Length == 0 ? null : "device";

    private HttpResponseMessage Start(JsonNode? body)
    {
        var name = body?["deviceName"]?.GetValue<string>() ?? string.Empty;
        LastClient = body?["client"]?.GetValue<string>();
        var code = new Code(Guid.NewGuid().ToString("N"), $"CODE-{_codes.Count + 1:0000}", name);
        _codes[code.DeviceCode] = code;
        LastUserCode = code.UserCode;
        return Answer(HttpStatusCode.OK, new
        {
            deviceCode = code.DeviceCode,
            userCode = code.UserCode,
            verificationUrl = $"https://notes.example.test/Account/Apps/Link?code={code.UserCode}",
            interval = 3,
            expiresIn = 600,
        });
    }

    private HttpResponseMessage Poll(JsonNode? body)
    {
        var deviceCode = body?["deviceCode"]?.GetValue<string>() ?? string.Empty;
        if (!_codes.TryGetValue(deviceCode, out var code) || code.State == "fetched")
        {
            return Answer(HttpStatusCode.BadRequest, new { error = "expired_token" });
        }

        switch (code.State)
        {
            case "pending":
                return Answer((HttpStatusCode)428, new { error = "authorization_pending" });
            case "denied":
                return Answer(HttpStatusCode.BadRequest, new { error = "access_denied" });
        }

        code.State = "fetched";
        var token = "mno_" + Guid.NewGuid().ToString("N");
        _tokens.Add(token);
        return Answer(HttpStatusCode.OK, new { token, accountName = PersonName });
    }

    private void SetState(string userCode, string state)
    {
        lock (_gate)
        {
            _codes.Values.Single(c => c.UserCode == userCode).State = state;
        }
    }

    private HttpResponseMessage Changes(string? since)
    {
        var from = long.TryParse(since, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : 0;
        var notes = AllNotes.Values.Where(n => n.Updated > from && n.Owner is null).OrderBy(n => n.Updated).ToList();
        var folders = AllFolders.Values.Where(f => f.Updated > from && f.Owner is null).OrderBy(f => f.Updated).ToList();
        var last = notes.Select(n => n.Updated).Concat(folders.Select(f => f.Updated)).DefaultIfEmpty(from).Max();
        return Answer(HttpStatusCode.OK, new
        {
            revision = Text(Math.Max(last, from)),
            more = false,
            notes = notes.Where(n => !n.Deleted).Select(Record),
            folders = folders.Where(f => !f.Deleted).Select(FolderRecord),
            deletedNotes = notes.Where(n => n.Deleted).Select(n => n.Id),
            deletedFolders = folders.Where(f => f.Deleted).Select(f => f.Id),
        });
    }

    private HttpResponseMessage Create(JsonNode body, string? source)
    {
        var type = body["type"]?.GetValue<string>() ?? "markdown";
        var folderId = body["folderId"]?.GetValue<long?>();
        if (folderId is { } f && !AllFolders.ContainsKey(f))
        {
            return Answer((HttpStatusCode)422, new { error = "invalid", field = "folderId", message = "Ordner fehlt" });
        }

        var note = new Note
        {
            Id = ++_nextId,
            Title = body["title"]?.GetValue<string>()?.Trim() ?? string.Empty,
            Type = type,
            FolderId = folderId,
            Content = type == "protected" ? null : body["content"]?.GetValue<string>() ?? string.Empty,
            Bytes = type == "protected" ? body["bytes"]?.GetValue<string>() : null,
            Source = source,
            Updated = ++_clock,
        };
        AllNotes[note.Id] = note;
        return Answer(HttpStatusCode.Created, Record(note));
    }

    private HttpResponseMessage Update(string id, JsonNode body, string? source)
    {
        if (Live(id) is not { } note)
        {
            return NotFound();
        }

        if (note.Owner is not null && Permission(note) != "edit")
        {
            return Answer(HttpStatusCode.Forbidden, new { error = "forbidden", message = "Nur zum Lesen freigegeben." });
        }

        if (Stale(note, body) is { } stale)
        {
            return stale;
        }

        var content = body["content"]?.GetValue<string>();
        if (content is not null && note.Type == "protected")
        {
            return Answer(HttpStatusCode.Conflict, new { error = "protected", message = "geschützt", current = Record(note) });
        }

        if (body["bytes"]?.GetValue<string>() is { } bytes)
        {
            if (note.Type != "protected")
            {
                return Answer((HttpStatusCode)422, new { error = "invalid", field = "bytes", message = "erst schützen" });
            }

            note.Bytes = bytes;
        }

        if (body["title"]?.GetValue<string>() is { } title)
        {
            note.Title = title.Trim();
        }

        if (body["noFolder"]?.GetValue<bool>() == true)
        {
            note.FolderId = null;
        }
        else if (body["folderId"]?.GetValue<long?>() is { } folderId)
        {
            note.FolderId = folderId;
        }

        if (content is not null)
        {
            note.Content = content;
        }

        note.Source = source;
        note.Updated = ++_clock;
        return Answer(HttpStatusCode.OK, Record(note));
    }

    private HttpResponseMessage Delete(string id, string? @base)
    {
        if (Live(id) is not { } note)
        {
            return NotFound();
        }

        if (@base is not null && @base != Text(note.Updated))
        {
            return Answer(HttpStatusCode.Conflict, new { error = "conflict", message = "geändert", current = Record(note) });
        }

        note.Deleted = true;
        note.Updated = ++_clock;
        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private HttpResponseMessage Protect(string id, JsonNode body, string? source)
    {
        if (Live(id) is not { } note)
        {
            return NotFound();
        }

        if (Stale(note, body) is { } stale)
        {
            return stale;
        }

        note.Type = "protected";
        note.Content = null;
        note.Bytes = body["bytes"]!.GetValue<string>();
        note.Source = source;
        note.Updated = ++_clock;
        return Answer(HttpStatusCode.OK, Record(note));
    }

    private HttpResponseMessage Unprotect(string id, JsonNode body, string? source)
    {
        if (Live(id) is not { } note)
        {
            return NotFound();
        }

        if (Stale(note, body) is { } stale)
        {
            return stale;
        }

        note.Type = "markdown";
        note.Bytes = null;
        note.Content = body["content"]?.GetValue<string>() ?? string.Empty;
        note.Source = source;
        note.Updated = ++_clock;
        return Answer(HttpStatusCode.OK, Record(note));
    }

    private HttpResponseMessage CreateFolder(JsonNode body)
    {
        var folder = new Folder
        {
            Id = ++_nextId,
            Name = body["name"]!.GetValue<string>().Trim(),
            ParentId = body["parentId"]?.GetValue<long?>(),
            Updated = ++_clock,
        };
        AllFolders[folder.Id] = folder;
        return Answer(HttpStatusCode.Created, FolderRecord(folder));
    }

    private HttpResponseMessage DeleteFolder(string id)
    {
        if (!long.TryParse(id, out var folderId) || !AllFolders.TryGetValue(folderId, out var folder) || folder.Deleted)
        {
            return NotFound();
        }

        var tree = new HashSet<long> { folderId };
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var child in Folders.Where(f => f.ParentId is { } p && tree.Contains(p) && !tree.Contains(f.Id)).ToList())
            {
                grew |= tree.Add(child.Id);
            }
        }

        foreach (var gone in AllFolders.Values.Where(f => tree.Contains(f.Id)))
        {
            gone.Deleted = true;
            gone.Updated = ++_clock;
        }

        foreach (var note in Notes.Where(n => n.FolderId is { } f && tree.Contains(f)).ToList())
        {
            note.Deleted = true;
            note.Updated = ++_clock;
        }

        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private HttpResponseMessage? Stale(Note note, JsonNode body)
    {
        var @base = body["base"]?.GetValue<string>();
        if (string.IsNullOrEmpty(@base))
        {
            return Answer((HttpStatusCode)422, new { error = "invalid", field = "base", message = "base fehlt" });
        }

        return @base == Text(note.Updated) ? null : Answer(HttpStatusCode.Conflict, new { error = "conflict", message = "geändert", current = Record(note) });
    }

    private string Permission(Note note) => note.FolderId is { } f && AllFolders.TryGetValue(f, out var folder) && folder.Owner is not null ? folder.Permission : note.Permission;

    private Note? Live(string id) => long.TryParse(id, out var value) ? Live(value) : null;

    private Note? Live(long id) => AllNotes.TryGetValue(id, out var note) && !note.Deleted ? note : null;

    private static object Record(Note note) => new
    {
        id = note.Id,
        folderId = note.FolderId,
        title = note.Title,
        type = note.Type,
        content = note.Content,
        bytes = note.Bytes,
        hash = note.Bytes is { } bytes ? NoteItems.HashOf(Convert.FromBase64String(bytes)) : NoteItems.HashOf(note.Content ?? string.Empty),
        revision = Text(note.Updated),
        source = note.Source,
        size = note.Content?.Length ?? note.Bytes?.Length ?? 0,
        favorite = false,
        tags = Array.Empty<string>(),
    };

    private static object FolderRecord(Folder folder) => new { id = folder.Id, parentId = folder.ParentId, name = folder.Name, revision = Text(folder.Updated) };

    private static string Text(long revision) => revision.ToString(CultureInfo.InvariantCulture);

    private static HttpResponseMessage NotFound() => Answer(HttpStatusCode.NotFound, new { error = "not_found", message = "Nicht gefunden" });

    private static HttpResponseMessage Answer(HttpStatusCode status, object body)
        => new(status) { Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json") };
}
