using MatCloud.Contract;
using MatNote.Core.Business;
using MatNote.Core.Infrastructure;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace MatNote.Tests;

/// <summary>
/// Every test gets its own data folder (settings, logs and the notes in "Notizen" inside it), no machine policies, no
/// cloud and a trash of its own. Nothing a test does touches the real notes, settings, registry values, Keychain or recycle bin.
/// </summary>
internal sealed class TestData : IDisposable
{
    public TestData(bool withSampleNotes = false)
    {
        UiTestApp.BeginTest();
        Folder = Path.Combine(Path.GetTempPath(), "matnote-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
        AppPaths.UseDirectoryForTests(Folder);
        SettingsStore.Reset();
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        AutostartService.UseInMemoryEntry(false); // never the Run key or a LaunchAgent of the user
        UpdateService.SetStateForTests(null);
        UseNoCloud();
        CloudHandoff.Folder = Path.Combine(Folder, "handoff"); // never the sign-in a real MatLauncher left
        NoteLibrary.UseTrashForTests(TrashFolder);
        Notes = withSampleNotes ? SampleNotes.Create(AppPaths.DefaultNotesFolder) : new Dictionary<string, string>();
    }

    public string Folder { get; }

    public string NotesFolder => AppPaths.DefaultNotesFolder;

    /// <summary>The sample notes by their keys (SampleNotes.Plan …), when asked for.</summary>
    public IReadOnlyDictionary<string, string> Notes { get; }

    /// <summary>What goes into the trash (NoteLibrary.MoveToTrash): a folder of the test, never the recycle bin of the system.</summary>
    public string TrashFolder => Path.Combine(Folder, "Papierkorb");

    public void Dispose()
    {
        try
        {
            UiTestApp.CloseWindows();
        }
        finally
        {
            Restore();
        }
    }

    private void Restore()
    {
        foreach (var path in Notes.Values)
        {
            EncryptionSession.Forget(path);
        }

        UseNoCloud();
        CloudHandoff.Folder = CloudHandoff.DefaultFolder();
        NoteLibrary.UseTrashForTests(null);
        UpdateService.SetStateForTests(null);
        AutostartService.UseInMemoryEntry(null);
        AccessPolicy.UsePolicyReaderForTests(null);
        SettingsStore.Reset();
        AppPaths.UseDirectoryForTests(null);
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>No cloud: no loop, no handler, tokens only in the settings of the test (never DPAPI or the Keychain).</summary>
    private static void UseNoCloud()
    {
        SyncService.ResetForTests();
        SyncService.HandlerForTests = null;
        SyncService.LoopDisabledForTests = true;
        TokenStore.UseMemoryForTests(true);
    }
}
