using ThixNote.Core.Business;
using ThixNote.Core.Infrastructure;

namespace ThixNote.Tests;

/// <summary>
/// Two computers against a REAL MatNote server (e.g. <c>dotnet run --project ../MatNote/src/MatNote</c>): runs only when <c>THIXNOTE_MATNOTE_URL</c> names
/// the server and <c>THIXNOTE_MATNOTE_TOKEN</c> a device token of an account (signed in once in the browser: <c>device/start</c>, allowed on
/// /Account/Apps/Link, <c>device/poll</c>). Everything happens in a folder of its own, which goes into MatNote's trash at the end.
/// </summary>
public sealed class MatNoteEndToEndTests : IDisposable
{
    private static readonly string? Url = Environment.GetEnvironmentVariable("THIXNOTE_MATNOTE_URL");
    private static readonly string? Token = Environment.GetEnvironmentVariable("THIXNOTE_MATNOTE_TOKEN");

    private readonly TestData _data = new();

    public void Dispose()
    {
        SyncService.HandlerForTests = null;
        _data.Dispose();
    }

    [Fact]
    public async Task Two_computers_keep_their_notes_the_same_through_a_real_MatNote()
    {
        if (string.IsNullOrEmpty(Url) || string.IsNullOrEmpty(Token))
        {
            return; // no server configured: nothing to check here
        }

        SyncService.HandlerForTests = null;
        var run = "E2E-" + Guid.NewGuid().ToString("N")[..8];
        var desktop = new Computer(Path.Combine(_data.Folder, "desktop"), run + "-Desktop");
        var laptop = new Computer(Path.Combine(_data.Folder, "laptop"), run + "-Laptop");
        try
        {
            desktop.Use();
            var folder = Path.Combine(desktop.Notes, run);
            Directory.CreateDirectory(Path.Combine(folder, "Unterordner"));
            var plan = NoteLibrary.CreateNote(folder, "Plan", "# Plan\n\n- Meilensteine");
            NoteLibrary.CreateNote(folder, "Liste", "eins");
            var secret = NoteContent.Protect(NoteLibrary.CreateNote(folder, "WLAN", "Kennwort 42"), "Kennwort 42", "pw-1234");
            NoteContent.Lock(secret);
            await desktop.ConnectAsync();
            await desktop.SyncAsync();

            await laptop.ConnectAsync();
            await laptop.SyncAsync();
            Assert.Equal("# Plan\n\n- Meilensteine", laptop.Read(run + "/Plan.md"));
            Assert.True(Directory.Exists(laptop.PathOf(run + "/Unterordner")), "the empty sub folder did not travel");
            Assert.Equal("Kennwort 42", NoteContent.Unlock(laptop.PathOf(run + "/WLAN.txts"), "pw-1234"));
            NoteContent.Lock(laptop.PathOf(run + "/WLAN.txts"));

            // changed on the laptop
            laptop.Use();
            NoteContent.Write(laptop.PathOf(run + "/Plan.md"), "# Plan\n\n- Meilensteine\n- Termine");
            await laptop.SyncAsync();
            await desktop.SyncAsync();
            Assert.Equal("# Plan\n\n- Meilensteine\n- Termine", desktop.Read(run + "/Plan.md"));

            // renamed and moved into the sub folder on the desktop
            desktop.Use();
            var renamed = NoteLibrary.Rename(plan, "Projektplan");
            File.Move(renamed, Path.Combine(folder, "Unterordner", "Projektplan.md"));
            await desktop.SyncAsync();
            await laptop.SyncAsync();
            Assert.False(File.Exists(laptop.PathOf(run + "/Plan.md")));
            Assert.Equal("# Plan\n\n- Meilensteine\n- Termine", laptop.Read(run + "/Unterordner/Projektplan.md"));

            // changed on both: both versions stay
            desktop.Use();
            NoteContent.Write(desktop.PathOf(run + "/Liste.md"), "eins\nzwei (Desktop)");
            laptop.Use();
            NoteContent.Write(laptop.PathOf(run + "/Liste.md"), "eins\nzwei (Laptop)");
            await desktop.SyncAsync();
            await laptop.SyncAsync();
            await desktop.SyncAsync();
            foreach (var computer in new[] { desktop, laptop })
            {
                Assert.Equal("eins\nzwei (Desktop)", computer.Read(run + "/Liste.md"));
                Assert.Equal("eins\nzwei (Laptop)", computer.Read($"{run}/Liste (Konflikt {run}-Laptop).md"));
            }

            // the protection removed on purpose on the laptop
            laptop.Use();
            var copy = laptop.PathOf(run + "/WLAN.txts");
            NoteContent.Unlock(copy, "pw-1234");
            NoteContent.Unprotect(copy);
            await laptop.SyncAsync();
            await desktop.SyncAsync();
            Assert.False(File.Exists(desktop.PathOf(run + "/WLAN.txts")));
            Assert.Equal("Kennwort 42", desktop.Read(run + "/WLAN.md"));

            // deleted on the laptop: gone on the desktop too
            laptop.Use();
            NoteLibrary.MoveToTrash(laptop.PathOf(run + "/Unterordner/Projektplan.md"));
            await laptop.SyncAsync();
            await desktop.SyncAsync();
            Assert.False(File.Exists(desktop.PathOf(run + "/Unterordner/Projektplan.md")));

            // and nothing more goes up by itself: a third round on each changes no file
            var before = Snapshot(desktop.Notes);
            await desktop.SyncAsync();
            await laptop.SyncAsync();
            await desktop.SyncAsync();
            Assert.Equal(before, Snapshot(desktop.Notes));
        }
        finally
        {
            // the run's folder into MatNote's trash, then both computers forget the token
            desktop.Use();
            if (SyncService.IsConnected)
            {
                var folder = Path.Combine(desktop.Notes, run);
                foreach (var file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
                {
                    NoteLibrary.MoveToTrash(file);
                }

                Directory.Delete(folder, recursive: true);
                await desktop.SyncAsync();
            }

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

    private static string Snapshot(string folder)
        => string.Join("\n", Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(f => Path.GetRelativePath(folder, f) + "=" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))));

    /// <summary>One computer: its own data folder (settings with the token, the sync index, the transport's state) and notes folder.</summary>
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
            await SyncService.ConnectServerAsync(SyncService.NormalizeServerUrl(Url), name, Token!);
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
