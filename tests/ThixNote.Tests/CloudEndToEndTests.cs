using ThixNote.Core.Business;
using ThixNote.Core.Infrastructure;

namespace ThixNote.Tests;

/// <summary>
/// Two computers against a REAL MatCloud (e.g. the local stack of ../MatCloud): runs only when <c>THIXNOTE_CLOUD_URL</c>, <c>_USER</c> and
/// <c>_PASSWORD</c> name a cloud and an account with a password. Everything happens in a folder of its own, so notes the account already has do not matter;
/// both computers sign out at the end.
/// </summary>
public sealed class CloudEndToEndTests : IDisposable
{
    private static readonly string? Url = Environment.GetEnvironmentVariable("THIXNOTE_CLOUD_URL");
    private static readonly string? User = Environment.GetEnvironmentVariable("THIXNOTE_CLOUD_USER");
    private static readonly string? Password = Environment.GetEnvironmentVariable("THIXNOTE_CLOUD_PASSWORD");

    /// <summary>
    /// The move of a library into MatNote's module (MatCloud#9) in two runs against the same real MatCloud: <c>before</c> with a MatCloud without the module
    /// (the general sync), then the cloud gets the module, then <c>after</c>. <c>THIXNOTE_CLOUD_MOVE_DIR</c> keeps the computer between the runs.
    /// </summary>
    private static readonly string? MoveStep = Environment.GetEnvironmentVariable("THIXNOTE_CLOUD_MOVE");
    private static readonly string? MoveDir = Environment.GetEnvironmentVariable("THIXNOTE_CLOUD_MOVE_DIR");

    private readonly TestData _data = new();

    public void Dispose()
    {
        SyncService.HandlerForTests = null;
        _data.Dispose();
    }

    [Fact]
    public async Task Two_computers_keep_their_notes_the_same_through_a_real_MatCloud()
    {
        if (string.IsNullOrEmpty(Url) || string.IsNullOrEmpty(User) || string.IsNullOrEmpty(Password))
        {
            return; // no cloud configured: nothing to check here
        }

        SyncService.HandlerForTests = null;
        var run = "E2E-" + Guid.NewGuid().ToString("N")[..8];
        var desktop = new Computer(Path.Combine(_data.Folder, "desktop"), run + "-Desktop");
        var laptop = new Computer(Path.Combine(_data.Folder, "laptop"), run + "-Laptop");
        try
        {
            desktop.Use();
            Directory.CreateDirectory(Path.Combine(desktop.Notes, run));
            var plan = NoteLibrary.CreateNote(Path.Combine(desktop.Notes, run), "Plan", "# Plan\n\n- Meilensteine");
            await desktop.ConnectAsync();
            await desktop.SyncAsync();

            await laptop.ConnectAsync();
            await laptop.SyncAsync();
            Assert.Equal("# Plan\n\n- Meilensteine", laptop.Read(run + "/Plan.md"));

            // changed on the laptop
            laptop.Use();
            NoteContent.Write(laptop.PathOf(run + "/Plan.md"), "# Plan\n\n- Meilensteine\n- Termine");
            await laptop.SyncAsync();
            await desktop.SyncAsync();
            Assert.Equal("# Plan\n\n- Meilensteine\n- Termine", desktop.Read(run + "/Plan.md"));

            // renamed on the desktop
            desktop.Use();
            NoteLibrary.Rename(plan, "Projektplan");
            await desktop.SyncAsync();
            await laptop.SyncAsync();
            Assert.False(File.Exists(laptop.PathOf(run + "/Plan.md")));
            Assert.Equal("# Plan\n\n- Meilensteine\n- Termine", laptop.Read(run + "/Projektplan.md"));

            // deleted on the laptop: gone on the desktop too
            laptop.Use();
            NoteLibrary.MoveToTrash(laptop.PathOf(run + "/Projektplan.md"));
            await laptop.SyncAsync();
            await desktop.SyncAsync();
            Assert.False(File.Exists(desktop.PathOf(run + "/Projektplan.md")));
        }
        finally
        {
            foreach (var computer in new[] { desktop, laptop })
            {
                computer.Use();
                if (SyncService.IsConnected)
                {
                    await SyncService.DisconnectAsync();
                }
            }
        }
    }

    [Fact]
    public async Task A_library_moves_into_MatNotes_module_of_a_real_MatCloud()
    {
        if (string.IsNullOrEmpty(Url) || string.IsNullOrEmpty(User) || string.IsNullOrEmpty(Password) || MoveStep is not ("before" or "after") || string.IsNullOrEmpty(MoveDir))
        {
            return; // not asked for
        }

        SyncService.HandlerForTests = null;
        var desktop = new Computer(Path.Combine(MoveDir, "desktop"), "MOVE-Desktop");
        if (MoveStep == "before")
        {
            desktop.Use();
            var folder = NoteLibrary.CreateFolder(desktop.Notes, "Umzug");
            NoteLibrary.CreateNote(folder, "Plan", "# Plan\n\n- Meilensteine");
            NoteLibrary.CreateNote(desktop.Notes, "Einkauf", "Milch\nBrot");
            var secret = NoteLibrary.CreateNote(desktop.Notes, "Geheim", "Nur für mich");
            NoteContent.Protect(secret, "Nur für mich", "kennwort-1");
            await desktop.ConnectAsync();
            await desktop.SyncAsync();
            Assert.False(NoteLinks.IsAvailable, "a MatCloud without MatNote's module synced through MatNote's API");
            return;
        }

        // after: the same computer, the cloud now runs MatNote's module
        await desktop.SyncAsync();
        Assert.True(NoteLinks.IsAvailable, "the MatCloud with MatNote's module was not found");
        Assert.True(ShareService.IsAvailable);
        var files = Directory.GetFiles(desktop.Notes, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(desktop.Notes, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["Einkauf.md", "Geheim.txts", "Umzug/Plan.md"], files);
        Assert.Equal("# Plan\n\n- Meilensteine", desktop.Read("Umzug/Plan.md"));
        var plan = desktop.PathOf("Umzug/Plan.md");
        var target = ShareService.TargetOf(plan, isFolder: false);
        Assert.StartsWith(Url!.TrimEnd('/') + "/Note/Notes/View?id=", ShareService.BrowserUrlOf(target.NoteId!.Value), StringComparison.Ordinal);

        // a change goes up into the module, a second computer gets everything from there – the protected note as its bytes
        NoteContent.Write(plan, "# Plan\n\n- Meilensteine\n- nach dem Umzug");
        await desktop.SyncAsync();
        var laptop = new Computer(Path.Combine(MoveDir, "laptop"), "MOVE-Laptop");
        try
        {
            await laptop.ConnectAsync();
            await laptop.SyncAsync();
            Assert.Equal("# Plan\n\n- Meilensteine\n- nach dem Umzug", laptop.Read("Umzug/Plan.md"));
            Assert.Equal("Milch\nBrot", laptop.Read("Einkauf.md"));
            Assert.Equal("Nur für mich", NoteContent.Unlock(laptop.PathOf("Geheim.txts"), "kennwort-1"));
            Assert.Empty(Directory.GetFiles(laptop.Notes, "*Konflikt*", SearchOption.AllDirectories));
        }
        finally
        {
            foreach (var computer in new[] { desktop, laptop })
            {
                computer.Use();
                if (SyncService.IsConnected)
                {
                    await SyncService.DisconnectAsync();
                }
            }
        }
    }

    /// <summary>One computer: its own data folder (settings with its token, the sync index) and notes folder.</summary>
    private sealed class Computer(string folder, string name)
    {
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
            await SyncService.ConnectAsync(Url!, User!, Password!, name);
        }

        public async Task SyncAsync()
        {
            Use();
            await SyncService.SyncOnceAsync();
        }

        public string PathOf(string relative) => Path.GetFullPath(Path.Combine(Notes, relative.Replace('/', Path.DirectorySeparatorChar)));

        public string Read(string relative) => File.ReadAllText(PathOf(relative));
    }
}
