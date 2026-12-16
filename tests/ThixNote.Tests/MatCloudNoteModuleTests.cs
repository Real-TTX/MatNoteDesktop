using System.Net;
using ThixNote.Core.Business;
using ThixNote.Core.Infrastructure;
using ThixNote.Domain;

namespace ThixNote.Tests;

/// <summary>
/// A library in MatCloud whose cloud gets MatNote's module (MatCloud#9, MatNote docs/APP-API.md): before, its notes travel through the general sync; once the
/// cloud answers <c>me</c> at /api/v1/note, through MatNote's API there with MatCloud's device token – the old notes moved into MatNote, their keys from
/// <c>legacy-ids</c>, so no note comes twice and none goes up again; sharing and links work as on a MatNote server.
/// </summary>
public sealed class MatCloudNoteModuleTests : IDisposable
{
    private const string Server = "https://cloud.example.test";

    private readonly TestData _data = new();
    private readonly FakeCloud _cloud = new();
    private readonly FakeMatNote _module = new();
    private readonly CloudWithNoteModule _host;
    private readonly string _folder;

    public MatCloudNoteModuleTests()
    {
        _host = new CloudWithNoteModule(_cloud, _module);
        SyncService.HandlerForTests = () => _host;
        SyncService.ResetForTests();
        ShareService.ResetForTests();
        _folder = Path.Combine(_data.Folder, "anna-pc");
    }

    private string Notes => Path.Combine(_folder, "Notizen");

    public void Dispose()
    {
        SyncService.ResetForTests();
        _data.Dispose();
    }

    [Fact]
    public async Task A_MatCloud_library_moves_to_MatNotes_module_without_a_note_twice_and_shares_there()
    {
        Use();
        var plan = NoteLibrary.CreateNote(Notes, "Plan", "# Plan");
        var arbeit = NoteLibrary.CreateFolder(Notes, "Arbeit");
        NoteLibrary.CreateNote(arbeit, "Bericht", "Zahlen");
        await SyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, "ANNA-PC");
        await SyncService.SyncOnceAsync();

        // an older MatCloud: the general sync, no sharing, no links
        Assert.Equal(2, _cloud.Notes.Count());
        Assert.False(ShareService.IsAvailable);
        Assert.False(NoteLinks.IsAvailable);

        // MatCloud gets MatNote's module: the old notes move into it at the first visit, the next round speaks MatNote's API
        _host.MoveIntoModule();
        SyncService.ForgetNoteModules();
        var generalSync = _cloud.Items.Count;
        await SyncService.SyncOnceAsync();

        Assert.Equal(["Bericht.md", "Plan.md"], Directory.GetFiles(Notes, "*", SearchOption.AllDirectories).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(2, _module.Notes.Count());
        Assert.Contains("GET legacy-ids", _module.Requests);
        Assert.True(ShareService.IsAvailable);
        Assert.True(NoteLinks.IsAvailable);
        var planId = _module.Find("Plan").Id;
        Assert.Equal($"{Server}/Note/Notes/View?id={planId}", ShareService.BrowserUrlOf(planId));
        Assert.Equal(planId, ShareService.TargetOf(plan, isFolder: false).NoteId);

        // a change here goes to the same note in MatNote, never into the general sync any more
        NoteContent.Write(plan, "# Plan\n\n- neu");
        await SyncService.SyncOnceAsync();
        Assert.Equal("# Plan\n\n- neu", _module.AllNotes[planId].Content);
        Assert.Equal(2, _module.Notes.Count());
        Assert.Equal(generalSync, _cloud.Items.Count);

        // and a change in the browser comes down
        _module.Edit(planId, n => n.Content = "# Plan aus dem Browser");
        await SyncService.SyncOnceAsync();
        Assert.Equal("# Plan aus dem Browser", File.ReadAllText(plan));
        Assert.Empty(Directory.GetFiles(Notes, "*Konflikt*", SearchOption.AllDirectories));
    }

    private void Use()
    {
        AppPaths.UseDirectoryForTests(_folder);
        SettingsStore.Reset();
        NoteSync.Reset();
        Directory.CreateDirectory(Notes);
    }

    /// <summary>
    /// MatCloud with or without MatNote's module: /api/v1/note/… is MatNote's API for apps (MatCloud's device tokens of the app note), answered 404 while the
    /// cloud has no module; every other address is MatCloud's.
    /// </summary>
    private sealed class CloudWithNoteModule(FakeCloud cloud, FakeMatNote module) : HttpMessageHandler
    {
        private const string Prefix = "/api/v1/note/";
        private readonly HttpMessageInvoker _cloud = new(cloud, disposeHandler: false);
        private readonly HttpMessageInvoker _module = new(module, disposeHandler: false);
        private bool _hasModule;

        /// <summary>What MatCloud does at the account's first visit: its old notes and folders into MatNote, the old keys kept for <c>legacy-ids</c>.</summary>
        public void MoveIntoModule()
        {
            var folders = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            long? FolderOf(string? path)
            {
                if (string.IsNullOrEmpty(path))
                {
                    return null;
                }

                long? parent = null;
                var walked = string.Empty;
                foreach (var name in path.Split('/'))
                {
                    walked = walked.Length == 0 ? name : walked + "/" + name;
                    if (!folders.TryGetValue(walked, out var id))
                    {
                        id = module.AddFolder(name, parent).Id;
                        folders[walked] = id;
                        module.LegacyIds!.Add(("folder", walked, id));
                    }

                    parent = id;
                }

                return parent;
            }

            foreach (var ((collection, key), item) in cloud.Items.Where(i => !i.Value.IsDeleted).OrderBy(i => i.Key.Collection, StringComparer.Ordinal))
            {
                if (collection == NoteItems.FoldersCollection)
                {
                    FolderOf(key);
                    continue;
                }

                var data = NoteItems.Parse(item.Data)!;
                var slash = data.Path.LastIndexOf('/');
                var extension = Path.GetExtension(data.Path).ToLowerInvariant();
                var type = extension == ".txts" ? "protected" : extension == ".txt" ? "text" : "markdown";
                var note = module.AddNote(Path.GetFileNameWithoutExtension(data.Path), type, data.Content, FolderOf(slash > 0 ? data.Path[..slash] : null), data.Bytes);
                module.LegacyIds!.Add(("note", key, note.Id));
            }

            _hasModule = true;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (!path.StartsWith(Prefix, StringComparison.Ordinal))
            {
                return await _cloud.SendAsync(request, cancellationToken);
            }

            if (!_hasModule)
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{\"message\":\"Nicht gefunden.\"}") };
            }

            var token = request.Headers.Authorization?.Parameter;
            if (token is not null && cloud.KnowsToken(token))
            {
                module.AcceptToken(token);
            }

            request.RequestUri = new UriBuilder(request.RequestUri) { Path = "/api/apps/v1/" + path[Prefix.Length..] }.Uri;
            return await _module.SendAsync(request, cancellationToken);
        }
    }
}
