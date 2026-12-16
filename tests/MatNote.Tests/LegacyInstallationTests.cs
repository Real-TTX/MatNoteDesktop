using MatDesktop;
using MatNote.Core.Business;
using MatNote.Core.Infrastructure;
using MatNote.Core.Models;
using MatNote.Core.Platform.Windows;

namespace MatNote.Tests;

/// <summary>
/// The take-over of ThixNote (MatNote until 1.1: LegacyInstallation with MatDesktop's MatLegacyInstall, ThixNoteTakeover): ThixNote's names, its data folder
/// moved, its default notes folder kept for the settings and every library, its file types as the first install's choice and then removed, a device token
/// ThixNote protected read by MatNote, and a test run never taking anything over. Every place is a folder or registry key of the test.
/// </summary>
public sealed class LegacyInstallationTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose()
    {
        ThixNoteTakeover.UseOldDefaultNotesFolderForTests(null);
        if (OperatingSystem.IsWindows())
        {
            InstallService.UseLocationsForTests(null);
            InstallService.RemoveTestRegistry();
        }

        _data.Dispose();
    }

    [Fact]
    public void The_old_names_are_thixnotes()
    {
        Assert.Equal("ThixNote", LegacyInstallation.Names.OldProduct);
        Assert.Equal("MatNote", LegacyInstallation.Names.NewProduct);
        Assert.Equal("info.schmoldt.thixnote", LegacyInstallation.Names.OldBundleId);
        Assert.Equal("info.schmoldt.matnote.desktop", MacAppBundle.BundleId);
        Assert.Equal("matnote-update.json", UpdateService.ManifestFileName);
    }

    [Fact]
    public void ThixNotes_data_folder_becomes_matnotes()
    {
        var places = MatLegacyPlaces.ForTests(LegacyInstallation.Names, Path.Combine(_data.Folder, "legacy"));
        Directory.CreateDirectory(Path.Combine(places.DataDirectory, "logs"));
        File.WriteAllText(Path.Combine(places.DataDirectory, "settings.json"), "{}");
        File.WriteAllText(Path.Combine(places.DataDirectory, "sync-index.json"), "{}");
        File.WriteAllText(Path.Combine(places.DataDirectory, "matnote-state-main.json"), "{}");
        var target = Path.Combine(_data.Folder, "new-data");

        var legacy = new MatLegacyInstall(LegacyInstallation.Names, target, places);
        Assert.Equal(MatLegacyAdoption.Adopted, legacy.AdoptData(Path.GetFileName(AppPaths.SettingsFile)));
        Assert.True(File.Exists(Path.Combine(target, "settings.json")));
        Assert.True(File.Exists(Path.Combine(target, "sync-index.json")));
        Assert.True(File.Exists(Path.Combine(target, "matnote-state-main.json")));
        Assert.False(Directory.Exists(Path.Combine(target, "logs")));
    }

    [Fact]
    public void ThixNotes_default_notes_folder_is_written_into_the_settings_and_the_libraries()
    {
        var old = Path.Combine(_data.Folder, "Dokumente", "ThixNote");
        Directory.CreateDirectory(old);
        ThixNoteTakeover.UseOldDefaultNotesFolderForTests(old);
        var elsewhere = Path.Combine(_data.Folder, "Server-Notizen");
        SettingsStore.Update(settings => settings with
        {
            NotesFolder = string.Empty,
            ActiveLibraryId = "main",
            Libraries = [new LibrarySettings { Id = "main", Name = "Dieser Computer" }, new LibrarySettings { Id = "b", Name = "Server", NotesFolder = elsewhere }],
        });

        Assert.True(ThixNoteTakeover.PinNotesFolder());
        SettingsStore.Reset();
        var settings = SettingsService.Get();
        Assert.Equal(old, settings.NotesFolder);
        Assert.Equal(old, SettingsService.NotesFolder);
        Assert.Equal(old, settings.Libraries.Single(library => library.Id == "main").NotesFolder);
        Assert.Equal(elsewhere, settings.Libraries.Single(library => library.Id == "b").NotesFolder);
        Assert.Equal(old, LibraryService.FolderOf(LibraryService.All().Single(library => library.Id == "main")));

        // once pinned, nothing to do
        Assert.False(ThixNoteTakeover.PinNotesFolder());
    }

    [Fact]
    public void A_notes_folder_chosen_in_ThixNote_stays_and_a_missing_default_folder_is_not_pinned()
    {
        var chosen = Path.Combine(_data.Folder, "Meine Notizen");
        ThixNoteTakeover.UseOldDefaultNotesFolderForTests(Path.Combine(_data.Folder, "Dokumente", "ThixNote"));
        SettingsStore.Update(settings => settings with { NotesFolder = chosen });

        Assert.False(ThixNoteTakeover.PinNotesFolder()); // Dokumente/ThixNote is not there
        Assert.Equal(chosen, SettingsService.Get().NotesFolder);

        Directory.CreateDirectory(ThixNoteTakeover.OldDefaultNotesFolder);
        Assert.False(ThixNoteTakeover.PinNotesFolder()); // nothing at the default
        Assert.Equal(chosen, SettingsService.Get().NotesFolder);
    }

    [Fact]
    public void ThixNotes_file_types_are_the_first_choice_and_then_go()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var program = Path.Combine(_data.Folder, "Programs");
        InstallService.UseLocationsForTests(program);
        var types = InstallerOptions.Config.FileTypes;
        var md = types.Single(type => type.Extension == ".md");
        var txts = types.Single(type => type.Extension == ".txts");
        FileAssociations.Register("ThixNote", Path.Combine(_data.Folder, "ThixNote", "ThixNote.exe"), types, [md, txts]);

        Assert.Equal([".md", ".txts"], ThixNoteTakeover.OldFileTypes()!.Order());
        Assert.True(FileAssociations.HasEntries("ThixNote", "ThixNote.exe", types.Select(type => type.Extension)));

        // MatNote takes .md over, then ThixNote's entries go – MatNote's handler stays
        FileAssociations.Register("MatNote", Path.Combine(program, "MatNote.exe"), types, [md]);
        ThixNoteTakeover.RemoveOldFileTypes();

        Assert.False(FileAssociations.HasEntries("ThixNote", "ThixNote.exe", types.Select(type => type.Extension)));
        Assert.Null(ThixNoteTakeover.OldFileTypes());
        Assert.Equal("MatNote.md", FileAssociations.HandlerOf(".md"));
        Assert.Null(FileAssociations.HandlerOf(".txts"));
    }

    [Fact]
    public void A_device_token_ThixNote_protected_is_read()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var old = TokenStore.ProtectAsThixNoteForTests("geheim");
        Assert.Equal("geheim", TokenStore.UnprotectForTests(old));
    }

    [Fact]
    public void A_run_with_its_own_data_folder_takes_nothing_over()
    {
        Assert.True(AppPaths.HasOverride);
        Assert.False(LegacyInstallation.AppliesTo(Path.Combine(_data.Folder, "MatNote.exe")));
        Assert.True(LegacyInstallation.TakeOver(Path.Combine(_data.Folder, "MatNote.exe")));
    }
}
