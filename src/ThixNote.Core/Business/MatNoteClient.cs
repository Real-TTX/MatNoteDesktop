using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using MatCloud.Contract;
using ThixNote.Core.Models;

namespace ThixNote.Core.Business;

/// <summary>A note as MatNote's API for apps gives it (MatNote docs/APP-API.md). <see cref="Revision"/>: microseconds of its last change, as text.</summary>
internal sealed record MatNoteNote(
    long Id, long? FolderId, string Title, string Type, string? Content, string? Bytes, string Hash, string Revision, string? Source, long Size, bool Favorite);

/// <summary>A folder of the person.</summary>
internal sealed record MatNoteFolder(long Id, long? ParentId, string Name, string Revision);

/// <summary>What changed since a revision (the person's own notes and folders).</summary>
internal sealed record MatNoteChanges(string Revision, bool More, List<MatNoteNote> Notes, List<MatNoteFolder> Folders, List<long> DeletedNotes, List<long> DeletedFolders);

/// <summary>Who signed in, and where.</summary>
internal sealed record MatNoteMe(MatNotePerson Person, MatNoteServer? Server, List<string>? Features);

internal sealed record MatNotePerson(long Id, string Name);

internal sealed record MatNoteServer(string Name, string Kind);

/// <summary>
/// A share of the person's own note or folder: <see cref="Kind"/> <c>person</c> (the sign-in name the owner typed and the display name) or <c>link</c> (its address,
/// label, password yes/no, downloads, views); <see cref="Until"/> the last day (yyyy-MM-dd); <see cref="Title"/> only in the list of all shares.
/// </summary>
internal sealed record MatNoteShare(
    long Id, string Kind, long? NoteId, long? FolderId, string? UserName, string? Name, string Permission, string? Until, bool HasPassword, bool AllowDownload,
    string? Label, string? Url, int Views, string? Title);

/// <summary>What others share with the person: folders as a tree (<see cref="MatNoteSharedFolder.ParentId"/> inside what is shared) and notes.</summary>
internal sealed record MatNoteShared(List<MatNoteSharedFolder> Folders, List<MatNoteSharedNote> Notes);

internal sealed record MatNoteSharedFolder(long Id, long? ParentId, string Name, string Owner, string Permission);

internal sealed record MatNoteSharedNote(long Id, long? FolderId, string Title, string Type, string Owner, string Permission, string Revision);

/// <summary>The start of a device sign-in: the code the person compares in the browser.</summary>
public sealed record MatNoteDeviceStart(string DeviceCode, string UserCode, string VerificationUrl, int Interval, int ExpiresIn);

/// <summary>An old key of MatCloud's general sync and the id MatNote gave the note or folder.</summary>
internal sealed record MatNoteLegacyId(string Kind, string OldKey, long NewId);

/// <summary>A change MatNote refused because the note changed meanwhile (409): the note as it is now.</summary>
internal sealed class MatNoteConflict(MatNoteNote current, string error) : Exception("The note changed on the server meanwhile.")
{
    public MatNoteNote Current { get; } = current;

    /// <summary><c>conflict</c>, or <c>protected</c> (a plain text over a protected note).</summary>
    public string Error { get; } = error;
}

/// <summary>
/// MatNote's API for apps (<c>&lt;server&gt;/api/apps/v1</c>, MatNote docs/APP-API.md): the device sign-in, the change feed, notes and folders. Errors are
/// <see cref="CloudException"/>s (with MatNote's message and field), a refused change of a note that changed meanwhile is a <see cref="MatNoteConflict"/>.
/// Never logs a title or a text.
/// </summary>
internal sealed class MatNoteClient : IDisposable
{
    public const string ApiPath = "/api/apps/v1/";

    /// <summary>The same API in MatCloud, when it runs MatNote's module (MatNote docs/APP-API.md): signed in with MatCloud's device token of the app note.</summary>
    public const string CloudApiPath = "/api/v1/note/";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly HttpClient _http;

    public MatNoteClient(string serverUrl, string? token, string userAgent, HttpMessageHandler? handler = null, string apiPath = ApiPath)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.BaseAddress = new Uri(serverUrl.TrimEnd('/') + apiPath);
        _http.Timeout = MatCloudClient.RequestTimeout;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        if (token is not null)
        {
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
    }

    // ---- sign-in ----

    public async Task<MatNoteDeviceStart> StartDeviceSignInAsync(string client, string deviceName, CancellationToken ct)
        => await SendAsync<MatNoteDeviceStart>(HttpMethod.Post, "device/start", new { client, deviceName }, ct);

    /// <summary>The token and the name of the account once the person allowed the device; null while they have not decided.</summary>
    public async Task<(string Token, string AccountName)?> PollDeviceSignInAsync(string deviceCode, CancellationToken ct)
    {
        using var response = await _http.PostAsJsonAsync("device/poll", new { deviceCode }, Json, ct);
        if ((int)response.StatusCode == 428)
        {
            return null;
        }

        await EnsureAsync(response, ct);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
        return (body.GetProperty("token").GetString()!, body.TryGetProperty("accountName", out var name) ? name.GetString() ?? string.Empty : string.Empty);
    }

    // ---- the person's notes and folders ----

    public Task<MatNoteMe> MeAsync(CancellationToken ct) => SendAsync<MatNoteMe>(HttpMethod.Get, "me", null, ct);

    public Task<MatNoteChanges> ChangesAsync(string? since, CancellationToken ct)
        => SendAsync<MatNoteChanges>(HttpMethod.Get, since is null ? "changes" : $"changes?since={Uri.EscapeDataString(since)}", null, ct);

    public Task<MatNoteNote> GetNoteAsync(long id, CancellationToken ct) => SendAsync<MatNoteNote>(HttpMethod.Get, $"notes/{id}", null, ct);

    public Task<MatNoteNote> CreateNoteAsync(string title, string type, long? folderId, string? content, string? bytes, CancellationToken ct)
        => SendAsync<MatNoteNote>(HttpMethod.Post, "notes", new { title, type, folderId, content, bytes }, ct);

    /// <summary>A change with the revision the app saw; null fields are not changed.</summary>
    public Task<MatNoteNote> UpdateNoteAsync(long id, string? @base, string? title, long? folderId, bool? noFolder, string? content, string? bytes, CancellationToken ct)
        => SendAsync<MatNoteNote>(HttpMethod.Put, $"notes/{id}", new { @base, title, folderId, noFolder, content, bytes }, ct);

    public async Task DeleteNoteAsync(long id, string? @base, CancellationToken ct)
        => await SendAsync<JsonElement?>(HttpMethod.Delete, @base is null ? $"notes/{id}" : $"notes/{id}?base={Uri.EscapeDataString(@base)}", null, ct);

    public Task<MatNoteNote> ProtectAsync(long id, string? @base, string bytes, CancellationToken ct)
        => SendAsync<MatNoteNote>(HttpMethod.Post, $"notes/{id}/protect", new { @base, bytes }, ct);

    public Task<MatNoteNote> UnprotectAsync(long id, string? @base, string content, CancellationToken ct)
        => SendAsync<MatNoteNote>(HttpMethod.Post, $"notes/{id}/unprotect", new { @base, content }, ct);

    public Task<MatNoteFolder> CreateFolderAsync(string name, long? parentId, CancellationToken ct)
        => SendAsync<MatNoteFolder>(HttpMethod.Post, "folders", new { name, parentId }, ct);

    public async Task DeleteFolderAsync(long id, CancellationToken ct) => await SendAsync<JsonElement?>(HttpMethod.Delete, $"folders/{id}", null, ct);

    // ---- sharing (MatNote docs/APP-API.md; never a list of people) ----

    public Task<MatNoteShared> SharedAsync(CancellationToken ct) => SendAsync<MatNoteShared>(HttpMethod.Get, "shared", null, ct);

    public async Task<List<MatNoteShare>> SharesOfAsync(long? noteId, long? folderId, CancellationToken ct)
        => (await SendAsync<SharesBody>(HttpMethod.Get, noteId is { } note ? $"notes/{note}/shares" : $"folders/{folderId}/shares", null, ct)).Shares;

    /// <summary>Every share of the person's own notes and folders (a MatNote with the feature <c>myShares</c>).</summary>
    public async Task<List<MatNoteShare>> MySharesAsync(CancellationToken ct) => (await SendAsync<SharesBody>(HttpMethod.Get, "shares", null, ct)).Shares;

    public Task<MatNoteShare> CreateShareAsync(object body, CancellationToken ct) => SendAsync<MatNoteShare>(HttpMethod.Post, "shares", body, ct);

    /// <summary>A change of a share: only what is in the body changes (<c>until: ""</c> = no end).</summary>
    public Task<MatNoteShare> UpdateShareAsync(long id, object body, CancellationToken ct) => SendAsync<MatNoteShare>(HttpMethod.Put, $"shares/{id}", body, ct);

    public async Task DeleteShareAsync(long id, CancellationToken ct) => await SendAsync<JsonElement?>(HttpMethod.Delete, $"shares/{id}", null, ct);

    /// <summary>The old keys of MatCloud's general sync and their new ids (MatCloud with MatNote's module; a standalone MatNote has none).</summary>
    public async Task<List<MatNoteLegacyId>> LegacyIdsAsync(CancellationToken ct)
    {
        var body = await SendAsync<JsonElement>(HttpMethod.Get, "legacy-ids", null, ct);
        return body.TryGetProperty("ids", out var ids) ? ids.Deserialize<List<MatNoteLegacyId>>(Json) ?? [] : [];
    }

    public void Dispose() => _http.Dispose();

    private sealed record SharesBody(List<MatNoteShare> Shares);

    // ---- plumbing ----

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType(), options: Json);
        }

        using var response = await _http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            var conflict = await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
            if (conflict.TryGetProperty("current", out var current) && current.ValueKind == JsonValueKind.Object && current.TryGetProperty("title", out _))
            {
                throw new MatNoteConflict(current.Deserialize<MatNoteNote>(Json)!, conflict.TryGetProperty("error", out var e) ? e.GetString() ?? "conflict" : "conflict");
            }
        }

        await EnsureAsync(response, ct);
        if (response.StatusCode == HttpStatusCode.NoContent || response.Content.Headers.ContentLength == 0)
        {
            return default!;
        }

        return (await response.Content.ReadFromJsonAsync<T>(Json, ct))!;
    }

    private static async Task EnsureAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        string message = F("Der Server antwortet mit {0}.", "The server answers with {0}.", (int)response.StatusCode), field = null!;
        try
        {
            var error = await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
            if (error.ValueKind == JsonValueKind.Object)
            {
                message = error.TryGetProperty("message", out var m) && m.GetString() is { Length: > 0 } text ? text : message;
                field = error.TryGetProperty("field", out var f) ? f.GetString()! : null!;
                if (error.TryGetProperty("error", out var code) && code.GetString() is "access_denied" or "expired_token")
                {
                    throw new BusinessException(code.GetString() == "access_denied" ? T("Die Anmeldung wurde im Browser abgelehnt.", "The sign-in was declined in the browser.") : T("Der Code ist abgelaufen – bitte erneut anmelden.", "The code has expired – please sign in again."), nameof(CloudSettings.ServerUrl));
                }
            }
        }
        catch (JsonException)
        {
            // a page instead of JSON: not MatNote (or an old one), the status says enough
        }

        throw new CloudException(response.StatusCode, message, field);
    }
}
