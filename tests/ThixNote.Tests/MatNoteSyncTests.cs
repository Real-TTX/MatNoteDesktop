using System.Text;
using ThixNote.Core.Business;
using ThixNote.Core.Infrastructure;
using ThixNote.Core.Models;

namespace ThixNote.Tests;

/// <summary>
/// A library on a MatNote server (docs/MATNOTE-CLIENT.md) against <see cref="FakeMatNote"/>: the sign-in in the browser, two computers that keep their
/// notes and folders the same through MatNote's API for apps, changes in the browser, conflicts, protected notes, notes that are no files, a device
/// disconnected on the server, and the libraries of one computer side by side.
/// </summary>
public sealed class MatNoteSyncTests : IDisposable
{
    private const string Server = "https://notes.example.test";

    private readonly TestData _data = new();
    private readonly FakeMatNote _server = new();
    private readonly Device _anna;
    private readonly Device _laptop;

    public MatNoteSyncTests()
    {
        SyncService.HandlerForTests = () => _server;
        SyncService.ServerPollIntervalForTests = TimeSpan.FromMilliseconds(20);
        ShareService.ResetForTests();
        _anna = new Device(this, Path.Combine(_data.Folder, "anna-pc"), "ANNA-PC");
        _laptop = new Device(this, Path.Combine(_data.Folder, "laptop"), "LAPTOP");
    }

    public void Dispose()
    {
        SyncService.ServerPollIntervalForTests = null;
        _data.Dispose();
    }

    [Fact]
    public async Task Signing_in_at_a_server_waits_for_the_browser_and_connects_the_library()
    {
        _anna.Use();
        var signIn = await SyncService.StartServerSignInAsync("notes.example.test/", "ANNA-PC");
        Assert.Equal(Server, signIn.ServerUrl);
        Assert.Equal(_server.LastUserCode, signIn.Start.UserCode);
        Assert.Equal(SyncService.MatNoteClientName, _server.LastClient);
        Assert.StartsWith($"{Server}/Account/Apps/Link?code=", signIn.Start.VerificationUrl, StringComparison.Ordinal);

        var waiting = SyncService.FinishServerSignInAsync(signIn);
        await Task.Delay(200);
        Assert.False(waiting.IsCompleted);
        _server.Approve(signIn.Start.UserCode);
        await waiting.WaitAsync(TimeSpan.FromSeconds(10));

        var cloud = SettingsService.Get().Cloud;
        Assert.True(cloud.IsConnected);
        Assert.Equal(CloudKind.MatNote, cloud.Kind);
        Assert.Equal(FakeMatNote.PersonName, cloud.DisplayName);
        Assert.Equal("ANNA-PC", cloud.DeviceName);
        Assert.DoesNotContain("mno_", File.ReadAllText(AppPaths.SettingsFile), StringComparison.Ordinal);

        await SyncService.DisconnectAsync();
        Assert.False(SettingsService.Get().Cloud.IsConnected);
    }

    [Fact]
    public async Task A_sign_in_refused_in_the_browser_connects_nothing_and_an_old_server_is_named()
    {
        _anna.Use();
        var refused = await SyncService.StartServerSignInAsync(Server, "ANNA-PC");
        _server.Deny(refused.Start.UserCode);
        var error = await Assert.ThrowsAsync<BusinessException>(() => SyncService.FinishServerSignInAsync(refused).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Contains("abgelehnt", error.Message, StringComparison.Ordinal);
        Assert.False(SettingsService.Get().Cloud.IsConnected);

        SyncService.HandlerForTests = () => new NotFoundHandler();
        var old = await Assert.ThrowsAsync<BusinessException>(() => SyncService.StartServerSignInAsync(Server, "ANNA-PC"));
        Assert.Equal(nameof(CloudSettings.ServerUrl), old.Field);
        Assert.Contains("MatNote", old.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_computers_keep_new_changed_renamed_moved_and_deleted_notes_the_same()
    {
        _anna.Use();
        var plan = NoteLibrary.CreateNote(_anna.Notes, "Plan", "# Plan\n\n- Meilensteine");
        NoteLibrary.CreateFolder(_anna.Notes, "Leer");
        await _anna.ConnectAsync();
        await _anna.SyncAsync();
        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();

        var note = Assert.Single(_server.Notes);
        Assert.Equal(("Plan", "markdown", "# Plan\n\n- Meilensteine"), (note.Title, note.Type, note.Content));
        Assert.Contains(_server.Folders, f => f.Name == "Leer");
        Assert.Equal("# Plan\n\n- Meilensteine", _laptop.Read("Plan.md"));
        Assert.True(Directory.Exists(Path.Combine(_laptop.Notes, "Leer")), "the empty folder did not travel");

        // Changed on the laptop
        _laptop.Use();
        NoteContent.Write(_laptop.PathOf("Plan.md"), "# Plan\n\n- Meilensteine\n- Termine");
        await _laptop.SyncAsync();
        await _anna.SyncAsync();
        Assert.Equal("# Plan\n\n- Meilensteine\n- Termine", _anna.Read("Plan.md"));
        Assert.Equal(note.Id, Assert.Single(_server.Notes).Id);

        // Renamed in ThixNote on Anna's computer and moved into a folder outside ThixNote: the same note on the server, in a new folder
        _anna.Use();
        var renamed = NoteLibrary.Rename(plan, "Projektplan");
        Directory.CreateDirectory(Path.Combine(_anna.Notes, "Arbeit"));
        File.Move(renamed, Path.Combine(_anna.Notes, "Arbeit", "Projektplan.md"));
        await _anna.SyncAsync();
        await _laptop.SyncAsync();
        var moved = Assert.Single(_server.Notes);
        Assert.Equal(note.Id, moved.Id);
        Assert.Equal("Projektplan", moved.Title);
        Assert.Equal("Arbeit", _server.AllFolders[moved.FolderId!.Value].Name);
        Assert.False(File.Exists(_laptop.PathOf("Plan.md")));
        Assert.Equal("# Plan\n\n- Meilensteine\n- Termine", _laptop.Read("Arbeit/Projektplan.md"));

        // Deleted on the laptop: in MatNote's trash, and in the trash on Anna's computer
        _laptop.Use();
        NoteLibrary.MoveToTrash(_laptop.PathOf("Arbeit/Projektplan.md"));
        await _laptop.SyncAsync();
        await _anna.SyncAsync();
        Assert.Empty(_server.Notes);
        Assert.True(_server.AllNotes[note.Id].Deleted);
        Assert.False(File.Exists(_anna.PathOf("Arbeit/Projektplan.md")));
        Assert.True(File.Exists(Path.Combine(_data.TrashFolder, "Projektplan.md")), "the note is not in the trash");

        // And nothing goes up again by itself.
        var revision = _server.Revision;
        await _anna.SyncAsync();
        await _laptop.SyncAsync();
        Assert.Equal(revision, _server.Revision);
    }

    [Fact]
    public async Task A_note_changed_on_both_computers_keeps_both_versions()
    {
        _anna.Use();
        NoteLibrary.CreateNote(_anna.Notes, "Einkauf", "Milch");
        await _anna.ConnectAsync();
        await _anna.SyncAsync();
        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();

        _anna.Use();
        NoteContent.Write(_anna.PathOf("Einkauf.md"), "Milch\nBrot");
        _laptop.Use();
        NoteContent.Write(_laptop.PathOf("Einkauf.md"), "Milch\nEier");

        await _anna.SyncAsync();   // Anna's version reaches the server first …
        await _laptop.SyncAsync(); // … the laptop finds it there and keeps its own next to it
        await _anna.SyncAsync();

        foreach (var device in new[] { _anna, _laptop })
        {
            Assert.Equal("Milch\nBrot", device.Read("Einkauf.md"));
            Assert.Equal("Milch\nEier", device.Read("Einkauf (Konflikt LAPTOP).md"));
        }

        Assert.Equal(["Einkauf", "Einkauf (Konflikt LAPTOP)"], _server.Notes.Select(n => n.Title).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_change_that_reaches_the_server_between_pull_and_push_becomes_a_conflict_copy()
    {
        _anna.Use();
        NoteLibrary.CreateNote(_anna.Notes, "Liste", "eins");
        await _anna.ConnectAsync();
        await _anna.SyncAsync();

        // Anna changes it here, and in the browser someone changes it before her computer pushes
        var id = Assert.Single(_server.Notes).Id;
        _anna.Use();
        NoteContent.Write(_anna.PathOf("Liste.md"), "eins\nzwei (PC)");
        _server.Edit(id, n => n.Content = "eins\nzwei (Browser)");
        await _anna.SyncAsync();
        await _anna.SyncAsync();

        Assert.Equal("eins\nzwei (Browser)", _anna.Read("Liste.md"));
        Assert.Equal("eins\nzwei (PC)", _anna.Read("Liste (Konflikt ANNA-PC).md"));
        Assert.Equal(2, _server.Notes.Count());
    }

    [Fact]
    public async Task Changes_in_the_browser_come_down_and_notes_that_are_no_files_stay_on_the_server()
    {
        _anna.Use();
        await _anna.ConnectAsync();
        var work = _server.AddFolder("Arbeit");
        var plan = _server.AddNote("Plan", "markdown", "# Plan", work.Id);
        _server.AddNote("Notiz", "text", "nur Text");
        _server.AddNote("Bericht", "richtext", "<p>reich</p>");
        _server.AddNote("Tabelle", "xlsx", null);
        _server.AddNote("Pfad/mit:Zeichen", "markdown", "seltsam");
        await _anna.SyncAsync();

        Assert.Equal("# Plan", _anna.Read("Arbeit/Plan.md"));
        Assert.Equal("nur Text", _anna.Read("Notiz.txt"));
        Assert.Equal(3, Directory.GetFiles(_anna.Notes, "*", SearchOption.AllDirectories).Length);
        Assert.Equal("seltsam", Assert.Single(Directory.GetFiles(_anna.Notes, "Pfad*")) is { } odd ? File.ReadAllText(odd) : null);

        // The folder renamed in the browser: the note follows it here
        _server.EditFolder(work.Id, f => f.Name = "Job");
        await _anna.SyncAsync();
        Assert.Equal("# Plan", _anna.Read("Job/Plan.md"));
        Assert.False(File.Exists(_anna.PathOf("Arbeit/Plan.md")));

        // A note that became rich text in the browser is no file any more: it leaves this folder (into the trash), the server keeps it
        _server.Edit(plan.Id, n => (n.Type, n.Content) = ("richtext", "<p># Plan</p>"));
        await _anna.SyncAsync();
        Assert.False(File.Exists(_anna.PathOf("Job/Plan.md")));
        Assert.False(_server.AllNotes[plan.Id].Deleted);

        // Two notes of one folder with the same title get two file names here, and neither is renamed on the server
        _server.AddNote("Doppelt", "markdown", "eins");
        _server.AddNote("Doppelt", "markdown", "zwei");
        await _anna.SyncAsync();
        Assert.Equal(["eins", "zwei"], new[] { _anna.Read("Doppelt.md"), _anna.Read("Doppelt (2).md") }.Order(StringComparer.Ordinal));
        await _anna.SyncAsync();
        Assert.All(_server.Notes.Where(n => n.Title.StartsWith("Doppelt", StringComparison.Ordinal)), n => Assert.Equal("Doppelt", n.Title));
    }

    [Fact]
    public async Task A_protected_note_travels_only_as_its_encrypted_bytes_and_keeps_its_id()
    {
        _anna.Use();
        var plain = NoteLibrary.CreateNote(_anna.Notes, "Konto", "IBAN DE00 1234");
        await _anna.ConnectAsync();
        await _anna.SyncAsync();
        var id = Assert.Single(_server.Notes).Id;

        _anna.Use();
        var secret = NoteContent.Protect(plain, "IBAN DE00 1234", "pw-1234");
        NoteContent.Lock(secret);
        await _anna.SyncAsync();

        var note = Assert.Single(_server.Notes);
        Assert.Equal((id, "protected", (string?)null), (note.Id, note.Type, note.Content));
        Assert.Equal(File.ReadAllBytes(secret), Convert.FromBase64String(note.Bytes!));

        await _laptop.ConnectAsync();
        await _laptop.SyncAsync();
        var copy = _laptop.PathOf("Konto.txts");
        Assert.Equal("IBAN DE00 1234", NoteContent.Unlock(copy, "pw-1234"));

        // The protection removed on purpose on the laptop: the note is plain again on the server and on Anna's computer
        _laptop.Use();
        NoteContent.Unprotect(copy);
        await _laptop.SyncAsync();
        Assert.Equal(("markdown", "IBAN DE00 1234"), (_server.AllNotes[id].Type, _server.AllNotes[id].Content));
        await _anna.SyncAsync();
        Assert.False(File.Exists(secret));
        Assert.Equal("IBAN DE00 1234", Assert.Single(Directory.GetFiles(_anna.Notes, "Konto.*")) is { } file ? File.ReadAllText(file) : null);
        Assert.Single(_server.Notes);
    }

    [Fact]
    public async Task A_plain_text_never_replaces_a_note_protected_on_the_server()
    {
        _anna.Use();
        NoteLibrary.CreateNote(_anna.Notes, "Geheim", "alt");
        await _anna.ConnectAsync();
        await _anna.SyncAsync();
        var id = Assert.Single(_server.Notes).Id;

        // protected in the browser while Anna changes the plain text here
        var bytes = Convert.ToBase64String(Encoding.UTF8.GetBytes("QNSEC1-not-really"));
        _server.Edit(id, n => (n.Type, n.Content, n.Bytes) = ("protected", null, bytes));
        _anna.Use();
        NoteContent.Write(_anna.PathOf("Geheim.md"), "neu");
        await _anna.SyncAsync();
        await _anna.SyncAsync();

        Assert.Equal(("protected", bytes), (_server.AllNotes[id].Type, _server.AllNotes[id].Bytes));
        Assert.Equal("neu", _anna.Read("Geheim (Konflikt ANNA-PC).md"));
        Assert.True(File.Exists(_anna.PathOf("Geheim.txts")));
    }

    [Fact]
    public async Task A_device_disconnected_on_the_server_signs_the_library_out()
    {
        _anna.Use();
        await _anna.ConnectAsync();
        await _anna.SyncAsync();

        _server.DisconnectAll();
        await _anna.SyncAsync();

        Assert.False(SettingsService.Get().Cloud.IsConnected);
        Assert.Equal(CloudState.SignedOut, SyncService.Status.State);

        // It stays a library of that server: Einstellungen › Verbindungen offers the server's sign-in again.
        Assert.Equal((Server, CloudKind.MatNote), (SettingsService.Get().Cloud.ServerUrl, SettingsService.Get().Cloud.Kind));
    }

    [Fact]
    public async Task The_libraries_of_a_computer_sync_on_their_own()
    {
        _anna.Use();
        NoteLibrary.CreateNote(_anna.Notes, "Privat", "nur hier");
        Assert.Equal([LibraryService.MainId], LibraryService.All().Select(l => l.Id));
        Assert.Equal("Dieser Computer", LibraryService.Active.Name);

        // a second library, on the server
        var workFolder = Path.Combine(_anna.Folder, "Arbeit");
        var work = LibraryService.Add("Arbeit", workFolder);
        LibraryService.Open(work.Id);
        Assert.True(NoteLibrary.IsSamePath(workFolder, SettingsService.NotesFolder));
        Assert.False(SyncService.IsConnected);
        await _anna.SignInAsync();
        NoteLibrary.CreateNote(workFolder, "Plan", "Arbeit");
        await SyncService.SyncOnceAsync();
        Assert.Equal("Plan", Assert.Single(_server.Notes).Title);
        Assert.True(File.Exists(LibraryService.IndexFileOf(work.Id)));

        // back to this computer's notes: nothing of them goes to the server, the other library keeps its connection
        LibraryService.Open(LibraryService.MainId);
        Assert.True(NoteLibrary.IsSamePath(_anna.Notes, SettingsService.NotesFolder));
        Assert.False(SyncService.IsConnected);
        var libraries = LibraryService.All();
        Assert.Equal(["Dieser Computer", "Arbeit"], libraries.Select(l => l.Name));
        Assert.Equal(CloudKind.MatNote, libraries[1].Cloud.Kind);
        Assert.True(libraries[1].Cloud.IsConnected);

        // and again: the same notes, no duplicates; a change in the browser comes down
        LibraryService.Open(work.Id);
        Assert.True(SyncService.IsConnected);
        _server.Edit(_server.Find("Plan").Id, n => n.Content = "Arbeit, geändert");
        await SyncService.SyncOnceAsync();
        Assert.Equal("Arbeit, geändert", File.ReadAllText(Path.Combine(workFolder, "Plan.md")));
        Assert.Single(_server.Notes);
        Assert.Equal("nur hier", _anna.Read("Privat.md"));

        // "Trennen": the open library cannot go, another one can – its notes stay
        Assert.Throws<BusinessException>(() => LibraryService.Remove(work.Id));
        LibraryService.Open(LibraryService.MainId);
        LibraryService.Remove(work.Id);
        Assert.Single(LibraryService.All());
        Assert.False(File.Exists(LibraryService.IndexFileOf(work.Id)));
        Assert.False(File.Exists(LibraryService.TransportStateFileOf(work.Id)));
        Assert.True(File.Exists(Path.Combine(workFolder, "Plan.md")));
    }

    [Fact]
    public void An_installation_of_before_is_one_library_that_keeps_its_cloud_and_its_index()
    {
        _anna.Use();
        SettingsService.UpdateCloud(_ => new CloudSettings { ServerUrl = "https://cloud.example.test", UserName = "anna", DeviceName = "ANNA-PC", DeviceId = 4 });

        var main = Assert.Single(LibraryService.All());
        Assert.Equal((LibraryService.MainId, "MatCloud"), (main.Id, main.Name));
        Assert.Equal(CloudKind.MatCloud, main.Cloud.Kind);
        Assert.True(NoteLibrary.IsSamePath(_anna.Notes, main.NotesFolder));
        Assert.Equal(AppPaths.SyncIndexFile, LibraryService.IndexFileOf(LibraryService.MainId));

        // another library opened and closed again: the connection of before comes back with it
        var other = LibraryService.Add("Lokal", Path.Combine(_anna.Folder, "Lokal"));
        LibraryService.Open(other.Id);
        Assert.False(SettingsService.Get().Cloud.IsConnected);
        LibraryService.Open(LibraryService.MainId);
        Assert.Equal(("https://cloud.example.test", 4L), (SettingsService.Get().Cloud.ServerUrl, SettingsService.Get().Cloud.DeviceId));
        Assert.Equal("MatCloud", LibraryService.Active.Name);
    }

    [Fact]
    public void A_library_needs_a_name_and_a_folder_of_its_own()
    {
        _anna.Use();
        Assert.Equal(nameof(LibrarySettings.Name), Assert.Throws<BusinessException>(() => LibraryService.Add(" ", Path.Combine(_anna.Folder, "x"))).Field);
        Assert.Equal(nameof(LibrarySettings.NotesFolder), Assert.Throws<BusinessException>(() => LibraryService.Add("X", "relativ")).Field);
        Assert.Equal(nameof(LibrarySettings.NotesFolder), Assert.Throws<BusinessException>(() => LibraryService.Add("X", _anna.Notes)).Field);
    }

    [Fact]
    public void A_new_library_is_offered_a_folder_named_after_it_that_no_one_uses()
    {
        _anna.Use();
        Assert.Equal(Path.Combine(_anna.Folder, "ThixNote Arbeit"), LibraryService.SuggestFolder("  Arbeit "));
        Assert.Equal(Path.Combine(_anna.Folder, "ThixNote A b"), LibraryService.SuggestFolder("A/b"));
        Directory.CreateDirectory(Path.Combine(_anna.Folder, "ThixNote Arbeit"));
        Assert.Equal(Path.Combine(_anna.Folder, "ThixNote Arbeit (2)"), LibraryService.SuggestFolder("Arbeit"));
        LibraryService.Add("Arbeit 2", Path.Combine(_anna.Folder, "ThixNote Arbeit (2)"));
        Assert.Equal(Path.Combine(_anna.Folder, "ThixNote Arbeit (3)"), LibraryService.SuggestFolder("Arbeit"));

        Assert.True(NoteLibrary.IsInFolder(_anna.Notes, Path.Combine(_anna.Notes, "Ordner", "a.md")));
        Assert.False(NoteLibrary.IsInFolder(_anna.Notes, _anna.Notes + " Arbeit" + Path.DirectorySeparatorChar + "a.md"));
        Assert.False(NoteLibrary.IsInFolder(_anna.Notes, _anna.Notes));
    }

    [Fact]
    public async Task Notes_shared_with_the_person_are_read_and_written_on_the_server_and_never_become_files()
    {
        await _anna.ConnectAsync();
        NoteLibrary.CreateNote(_anna.Notes, "Eigene", "meins");
        await _anna.SyncAsync();
        var rezepte = _server.ShareFolderWithAnna("Bea Brandt", "Rezepte", "edit");
        var kuchen = _server.ShareFolderWithAnna("Bea Brandt", "Kuchen", "edit", rezepte.Id);
        var apfel = _server.ShareWithAnna("Bea Brandt", "Apfelkuchen", "# Apfelkuchen", folderId: kuchen.Id);
        var regeln = _server.ShareWithAnna("Carl", "Regeln", "Lesen ja, schreiben nein");
        _server.ShareWithAnna("Carl", "Budget", "<p>x</p>", type: "richtext");

        var shared = await ShareService.SharedWithMeAsync();
        Assert.Equal(2, shared.Folders.Count);
        Assert.Null(shared.Folders.Single(f => f.Name == "Rezepte").ParentId);
        Assert.Equal(rezepte.Id, shared.Folders.Single(f => f.Name == "Kuchen").ParentId);
        Assert.Equal(3, shared.Notes.Count);
        var apfelShared = shared.Notes.Single(n => n.Title == "Apfelkuchen");
        Assert.Equal((kuchen.Id, "Bea Brandt", true), (apfelShared.FolderId!.Value, apfelShared.Owner, apfelShared.CanEdit));
        Assert.False(shared.Notes.Single(n => n.Title == "Budget").OpensHere);
        Assert.False(shared.Notes.Single(n => n.Title == "Regeln").CanEdit);

        // never in the notes folder, never in the sync
        await _anna.SyncAsync();
        Assert.Equal(["Eigene.md"], Directory.GetFiles(_anna.Notes, "*", SearchOption.AllDirectories).Select(Path.GetFileName));

        // written with the revision it was opened at; a change of somebody else meanwhile is never overwritten
        var opened = await ShareService.OpenAsync(apfelShared);
        Assert.Equal("# Apfelkuchen", opened.Text);
        var saved = await ShareService.SaveAsync(opened, "# Apfelkuchen\n\n200 g Mehl");
        Assert.Equal("# Apfelkuchen\n\n200 g Mehl", _server.AllNotes[apfel.Id].Content);
        _server.Edit(apfel.Id, n => n.Content = "Beas Fassung");
        var changed = await Assert.ThrowsAsync<SharedNoteChangedException>(() => ShareService.SaveAsync(saved, "meine Fassung"));
        Assert.Equal("Beas Fassung", changed.Current.Text);
        Assert.Equal("Beas Fassung", _server.AllNotes[apfel.Id].Content);

        // read only stays read only
        var readOnly = await ShareService.OpenAsync(shared.Notes.Single(n => n.Title == "Regeln"));
        await Assert.ThrowsAsync<BusinessException>(() => ShareService.SaveAsync(readOnly, "doch"));
        Assert.Equal("Lesen ja, schreiben nein", _server.AllNotes[regeln.Id].Content);
        await Assert.ThrowsAsync<BusinessException>(() => ShareService.OpenAsync(shared.Notes.Single(n => n.Title == "Budget")));
    }

    [Fact]
    public async Task The_person_shares_own_notes_and_folders_by_the_exact_name_and_by_link()
    {
        await _anna.ConnectAsync();
        var plan = NoteLibrary.CreateNote(_anna.Notes, "Plan", "# Plan");
        var arbeit = NoteLibrary.CreateFolder(_anna.Notes, "Arbeit");
        await _anna.SyncAsync();
        var waiting = NoteLibrary.CreateNote(_anna.Notes, "Noch nicht oben", "x");
        Assert.True(ShareService.IsAvailable);

        var note = ShareService.TargetOf(plan, isFolder: false);
        Assert.Equal((_server.Find("Plan").Id, "Plan"), (note.NoteId!.Value, note.Name));
        var folder = ShareService.TargetOf(arbeit, isFolder: true);
        Assert.Equal(_server.Folders.Single(f => f.Name == "Arbeit").Id, folder.FolderId);
        Assert.Throws<BusinessException>(() => ShareService.TargetOf(waiting, isFolder: false));
        Assert.Throws<BusinessException>(() => ShareService.TargetOf(Path.Combine(_data.Folder, "woanders.md"), isFolder: false));

        // a person by the exact sign-in name: an unknown one is refused at the field, the same person again changes their share
        Assert.Equal(ShareService.UserNameField, (await Assert.ThrowsAsync<BusinessException>(() => ShareService.ShareWithPersonAsync(note, "be", canEdit: false))).Field);
        Assert.Equal(ShareService.UserNameField, (await Assert.ThrowsAsync<BusinessException>(() => ShareService.ShareWithPersonAsync(note, "  ", canEdit: false))).Field);
        var bea = await ShareService.ShareWithPersonAsync(note, " bea ", canEdit: true);
        Assert.Equal(("Bea Brandt (bea)", true, false), (bea.Who, bea.CanEdit, bea.IsLink));
        var again = await ShareService.ShareWithPersonAsync(note, "bea", canEdit: false);
        Assert.Equal(bea.Id, again.Id);
        Assert.False(again.CanEdit);

        // a link: a short password and a day gone by are refused at their fields
        var yesterday = DateOnly.FromDateTime(DateTime.Now).AddDays(-1);
        Assert.Equal(ShareService.PasswordField, (await Assert.ThrowsAsync<BusinessException>(() => ShareService.CreateLinkAsync(note, new LinkOptions(Password: "abc")))).Field);
        Assert.Equal(ShareService.UntilField, (await Assert.ThrowsAsync<BusinessException>(() => ShareService.CreateLinkAsync(note, new LinkOptions(Until: yesterday)))).Field);
        var nextWeek = DateOnly.FromDateTime(DateTime.Now).AddDays(7);
        var link = await ShareService.CreateLinkAsync(note, new LinkOptions("geheim", nextWeek, AllowDownload: false, Label: "Team"));
        Assert.Equal((true, true, false, nextWeek, "Link „Team“"), (link.IsLink, link.HasPassword, link.AllowDownload, link.Until, link.Who));
        Assert.StartsWith("https://notes.example.test/s/", link.Url, StringComparison.Ordinal);
        var carl = await ShareService.ShareWithPersonAsync(folder, "carl", canEdit: true, nextWeek);

        Assert.Equal([link.Id, bea.Id], (await ShareService.SharesOfAsync(note)).Select(s => s.Id));
        Assert.True((await ShareService.ChangePermissionAsync(again, canEdit: true)).CanEdit);

        // "Von mir geteilt": all of them, newest first, with where they are here
        var mine = await ShareService.SharedByMeAsync();
        Assert.Equal([carl.Id, link.Id, bea.Id], mine.Select(s => s.Id));
        Assert.Equal(("Arbeit", Path.GetFullPath(arbeit)), (mine[0].Title, mine[0].LocalPath));
        Assert.Equal(("Plan", Path.GetFullPath(plan)), (mine[1].Title, mine[1].LocalPath));

        await ShareService.StopAsync(link);
        Assert.Equal([bea.Id], (await ShareService.SharesOfAsync(note)).Select(s => s.Id));

        // an older MatNote has no list of all shares
        _server.HasMyShares = false;
        ShareService.ResetForTests();
        Assert.Empty(await ShareService.SharedByMeAsync());
    }

    [Fact]
    public async Task Links_lead_to_the_note_files_here_or_to_the_browser_and_bring_the_linked_notes_into_the_text()
    {
        await _anna.ConnectAsync();
        var stil = NoteLibrary.CreateNote(_anna.Notes, "Stil", "Kurz und klar.");
        var prompts = NoteLibrary.CreateFolder(_anna.Notes, "Prompts");
        var review = NoteLibrary.CreateNote(prompts, "Code-Review", "x");
        var bericht = _server.AddNote("Bericht", "richtext", "<p>reich</p>", _server.AddFolder("Archiv").Id);
        await _anna.SyncAsync();
        var stilId = _server.Find("Stil").Id;
        var waiting = NoteLibrary.CreateNote(_anna.Notes, "Noch nicht oben", "y");

        Assert.True(NoteLinks.IsAvailable);
        Assert.Equal($"[Stil](note:{stilId})", NoteLinks.TokenFor(stil));
        Assert.Throws<BusinessException>(() => NoteLinks.TokenFor(waiting));

        // a note file here opens as a tab, any other note (another type, one somebody shares, one unknown) in MatNote's page
        Assert.Equal(Path.GetFullPath(stil), Path.GetFullPath(NoteLinks.Resolve(stilId).LocalPath!));
        Assert.Equal($"{Server}/Notes/View?id={bericht.Id}", NoteLinks.Resolve(bericht.Id).BrowserUrl);
        Assert.Equal($"{Server}/Notes/View?id=999", NoteLinks.Resolve(999).BrowserUrl);

        // "Notiz verlinken" offers the notes the server has – never the note that gets the link, never one not synced yet
        var all = NoteLinks.Candidates(null, review);
        Assert.Equal(["Bericht", "Stil"], all.Select(c => c.Title));
        Assert.Equal(("Archiv", true), (all[0].Folder, all[0].OpensInBrowser));
        Assert.Equal(["Code-Review"], NoteLinks.Candidates("code").Select(c => c.Title));
        Assert.Equal("Prompts", NoteLinks.Candidates("code")[0].Folder);

        // the list shows the note of another type, in its folder
        var other = Assert.Single(NoteLinks.OtherNotes());
        Assert.Equal((bericht.Id, "Bericht", "Rich Text", "Archiv"), (other.Id, other.Title, other.TypeText, other.Folder));

        // "Verlinkte Notizen einblenden" and "Kopieren": the linked note after the paragraph; a copy has the titles, never a link
        var text = $"Prüfe mit {NoteLinks.TokenOf(stilId, "Stil")} und {NoteLinks.TokenOf(bericht.Id, "Bericht")}.\n\nSprache: {{{{sprache|Deutsch}}}}";
        NoteContent.Write(review, text);
        Assert.Equal(
            $"Prüfe mit [Stil](note:{stilId}) und [Bericht](note:{bericht.Id}).\n\n---\n\n# Stil\n\nKurz und klar.\n\n---\n\nSprache: {{{{sprache|Deutsch}}}}",
            NoteLinks.ExpandInLibrary(review, text, isPlainText: false));
        Assert.Equal("Prüfe mit Stil und Bericht.\n\nSprache: {{sprache|Deutsch}}", NoteLinks.ForCopy(review, text, false, withLinkedNotes: false));
        Assert.Contains("# Stil\n\nKurz und klar.", NoteLinks.ForCopy(review, text, false, withLinkedNotes: true), StringComparison.Ordinal);

        // a note that links to itself never comes into its own text
        await _anna.SyncAsync();
        var reviewId = _server.Find("Code-Review").Id;
        var self = $"Ich: {NoteLinks.TokenOf(reviewId, "Code-Review")}";
        Assert.Equal(self, NoteLinks.ExpandInLibrary(review, self, false));

        // the note of another type was deleted in the browser: it leaves the list
        _server.Edit(bericht.Id, n => n.Deleted = true);
        await _anna.SyncAsync();
        Assert.Empty(NoteLinks.OtherNotes());
    }

    [Fact]
    public async Task A_library_synced_before_the_notes_of_other_types_were_kept_learns_them_once()
    {
        await _anna.ConnectAsync();
        _server.AddNote("Tabelle", "xlsx", null);
        NoteLibrary.CreateNote(_anna.Notes, "Plan", "# Plan");
        await _anna.SyncAsync();
        Assert.Single(NoteLinks.OtherNotes());

        // as a state of before 5c.4 had it: no notes of other types
        var file = LibraryService.TransportStateFile;
        var state = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        state.Remove("others");
        state.Remove("othersKnown");
        File.WriteAllText(file, state.ToJsonString());
        NoteSync.Reset();
        Assert.Empty(NoteLinks.OtherNotes());

        await _anna.SyncAsync();
        Assert.Equal("Tabelle", Assert.Single(NoteLinks.OtherNotes()).Title);
        Assert.Equal("# Plan", _anna.Read("Plan.md"));
    }

    [Fact]
    public void Links_need_a_library_on_a_server()
    {
        _anna.Use();
        Assert.False(NoteLinks.IsAvailable);
        Assert.True(NoteLinks.Resolve(5).IsMissing);
        Assert.Empty(NoteLinks.Candidates(null));
        Assert.Empty(NoteLinks.OtherNotes());
        Assert.Throws<BusinessException>(() => NoteLinks.TokenFor(NoteLibrary.CreateNote(_anna.Notes, "Lokal", "z")));
        Assert.Equal("Lokal ist [Stil](note:3)", NoteLinks.ExpandInLibrary("x.md", "Lokal ist [Stil](note:3)", false));
    }

    [Fact]
    public async Task Sharing_needs_a_library_on_a_server_that_still_knows_this_device()
    {
        _anna.Use();
        Assert.False(ShareService.IsAvailable);
        await Assert.ThrowsAsync<BusinessException>(() => ShareService.SharedWithMeAsync());

        await _anna.ConnectAsync();
        _server.DisconnectAll();
        await Assert.ThrowsAsync<BusinessException>(() => ShareService.SharedWithMeAsync());
        Assert.False(SettingsService.Get().Cloud.IsConnected);
        Assert.Equal(CloudState.SignedOut, SyncService.Status.State);
    }

    /// <summary>One computer: its data folder (settings, index, state) and its notes folder.</summary>
    private sealed class Device(MatNoteSyncTests tests, string folder, string name)
    {
        public string Folder => folder;

        public string Notes => Path.Combine(folder, "Notizen");

        public void Use()
        {
            AppPaths.UseDirectoryForTests(folder);
            SettingsStore.Reset();
            NoteSync.Reset();
            Directory.CreateDirectory(Notes);
        }

        public async Task ConnectAsync()
        {
            Use();
            await SignInAsync();
        }

        /// <summary>Signs the open library in at the server, allowed at once in "the browser".</summary>
        public async Task SignInAsync()
        {
            var signIn = await SyncService.StartServerSignInAsync(Server, name);
            tests._server.Approve(signIn.Start.UserCode);
            await SyncService.FinishServerSignInAsync(signIn);
        }

        public async Task SyncAsync()
        {
            Use();
            await SyncService.SyncOnceAsync();
        }

        public string PathOf(string relative) => Path.GetFullPath(Path.Combine(Notes, relative.Replace('/', Path.DirectorySeparatorChar)));

        public string Read(string relative) => File.ReadAllText(PathOf(relative));
    }

    private sealed class NotFoundHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound) { Content = new StringContent("<html></html>") });
    }
}
