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
/// <c>protected</c> for a text over a protected note), protect / unprotect, legacy ids and 401 for a disconnected device. One person.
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
    }

    public sealed class Folder
    {
        public long Id { get; init; }
        public long? ParentId { get; set; }
        public string Name { get; set; } = string.Empty;
        public long Updated { get; set; }
        public bool Deleted { get; set; }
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

    public IEnumerable<Note> Notes => AllNotes.Values.Where(n => !n.Deleted);

    public IEnumerable<Folder> Folders => AllFolders.Values.Where(f => !f.Deleted);

    /// <summary>What <c>legacy-ids</c> answers; null: 404 (an older MatNote).</summary>
    public List<(string Kind, string OldKey, long NewId)>? LegacyIds { get; set; } = [];

    /// <summary>The user code of the last sign-in started.</summary>
    public string? LastUserCode { get; private set; }

    public string? LastClient { get; private set; }

    /// <summary>Every request, "METHOD path" (no bodies).</summary>
    public List<string> Requests { get; } = [];

    public long Revision => _clock;

    public void Approve(string userCode) => SetState(userCode, "approved");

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
                    features = new[] { "shares", "links", "sharedFolders" },
                }),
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
        var notes = AllNotes.Values.Where(n => n.Updated > from).OrderBy(n => n.Updated).ToList();
        var folders = AllFolders.Values.Where(f => f.Updated > from).OrderBy(f => f.Updated).ToList();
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
