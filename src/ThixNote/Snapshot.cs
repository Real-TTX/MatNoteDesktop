using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using MatDesktop;
using ThixNote.Core.Business;
using ThixNote.Core.Infrastructure;
using ThixNote.Core.Models;
using ThixNote.Dialogs;
using ThixNote.ViewModels;

namespace ThixNote;

/// <summary>
/// "ThixNote --snapshot &lt;folder&gt;": draws the windows of ThixNote into PNG files without a screen (Avalonia headless with
/// Skia, the real windows, themes and fonts of the machine), in light and dark, at 1x and their natural size – the pictures
/// of the README (docs/images). It works in a temporary data folder (Program sets it) filled with the sample notes
/// (SampleNotes), with a pinned clock, version 1.1.0 on the release channel and a fixed computer name: no real note,
/// setting, registry value, network or update check is touched, and no path of this machine shows.
/// </summary>
internal static class Snapshot
{
    public const string Argument = "--snapshot";

    /// <summary>"--language en" draws the English pictures (German without it).</summary>
    public const string LanguageArgument = "--language";

    /// <summary>What every picture shows as version, channel and computer.</summary>
    public const string Version = "1.1.0";

    public const string Channel = "release";

    public const string MachineName = "ANNA-PC";

    /// <summary>"Now" in every picture (local time): Monday, 16 November 2026, 14:32.</summary>
    public static readonly DateTimeOffset Moment = new(new DateTime(2026, 11, 16, 14, 32, 0, DateTimeKind.Local));

    private const string ProgramFolder = @"C:\Users\Anna\AppData\Local\Programs\ThixNote";
    private const string DataFolder = @"C:\Users\Anna\AppData\Local\ThixNote";
    private const string NotesFolder = @"C:\Users\Anna\Documents\ThixNote";
    private const string CloudUrl = "https://cloud.example.com";
    private const string ServerUrl = "https://notes.example.com";

    private static readonly string[] Themes = ["light", "dark"];

    private static readonly string[] ThemedPictures =
    [
        "setup-welcome", "setup-options", "setup-progress", "setup-finish", "setup-update", "setup-uninstall",
        "main-notes", "main-preview", "main-locked", "main-compact", "main-folded", "main-settings",
        "main-settings-connections-signin", "main-settings-connections-code", "main-settings-connections", "main-about",
        "main-shared", "main-shared-mine", "main-links", "main-links-preview", "dialog-password", "dialog-rename", "dialog-share", "dialog-note-link",
        "dialog-parameters", "toast",
    ];

    /// <summary>Every file a snapshot writes.</summary>
    public static IReadOnlyList<string> FileNames { get; } = [.. ThemedPictures.SelectMany(name => Themes.Select(theme => $"{name}-{theme}.png"))];

    /// <summary>The command: sets Avalonia up headless, draws every picture into the folder, ends with 0 (all written) or 1.</summary>
    public static int Run(string[] args)
    {
        var index = Array.IndexOf(args, Argument);
        if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"Usage: ThixNote {Argument} <folder> [{LanguageArgument} de|en]");
            return 2;
        }

        var folder = Path.GetFullPath(args[index + 1]);
        // the pictures are German (docs/images) unless "--language en" asks for the English ones, whatever the language of the machine
        var language = Array.IndexOf(args, LanguageArgument) is var at and >= 0 && at + 1 < args.Length ? MatDesktop.MatLanguage.Normalize(args[at + 1]) ?? MatDesktop.MatLanguage.German : MatDesktop.MatLanguage.German;
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        AvaloniaSynchronizationContext.InstallIfNeeded();
        App.ApplyLanguage(language);

        int exitCode;
        try
        {
            var report = Render(folder);
            foreach (var file in report.Written)
            {
                Console.WriteLine($"written  {Path.Combine(folder, file)}");
            }

            foreach (var (file, reason) in report.Skipped)
            {
                Console.WriteLine($"skipped  {file}: {reason}");
            }

            exitCode = report.Written.Count + report.Skipped.Count == FileNames.Count ? 0 : 1;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Snapshot failed: {exception}");
            exitCode = 1;
        }

        // The temporary data folder goes again.
        try
        {
            Directory.Delete(AppPaths.DataDirectory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        return exitCode;
    }

    /// <summary>
    /// Draws every picture into <paramref name="folder"/> (Avalonia must run headless, the data folder must be a fresh one:
    /// the command and the UI tests take care of both). Existing files of the same names are replaced.
    /// </summary>
    public static SnapshotReport Render(string folder)
    {
        Directory.CreateDirectory(folder);
        var report = new SnapshotReport();
        var previousTheme = Application.Current!.RequestedThemeVariant;
        using (Isolate())
        {
            var notes = SampleNotes.Create(AppPaths.DefaultNotesFolder);
            SettingsService.Remember(settings => settings with
            {
                OpenFiles = [notes[SampleNotes.Plan], notes[SampleNotes.Shopping], notes[SampleNotes.Secret]],
                ActiveFile = notes[SampleNotes.Plan],
                Favorites = [notes[SampleNotes.Plan], notes[SampleNotes.Shopping]],
                WindowWidth = 1180,
                WindowHeight = 760,
                IsSidebarCollapsed = false,
                IsListHidden = false,
                EditorZoom = 100,
                WordWrap = true,
            });
            // the setting Language is the one the pictures are drawn in (the row shows it chosen, without "Restart now")
            SettingsService.Update(settings => settings with { Language = MatDesktop.MatLanguage.Setting });

            foreach (var theme in Themes)
            {
                Application.Current.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
                RenderSetup(folder, theme, report);
                RenderMainWindow(folder, theme, report);
                RenderToast(folder, theme, report);
            }
        }

        Application.Current.RequestedThemeVariant = previousTheme;
        return report;
    }

    private static void RenderSetup(string folder, string theme, SnapshotReport report)
    {
        foreach (var page in Enum.GetValues<SetupSnapshotPage>())
        {
            var name = $"setup-{page.ToString().ToLowerInvariant()}";
            if (!OperatingSystem.IsWindows())
            {
                report.Skipped.Add(($"{name}-{theme}.png", "the setup assistant exists on Windows only (macOS: the app bundle and the dmg)"));
                continue;
            }

            RenderSetupPage(folder, $"{name}-{theme}.png", page, report);
        }
    }

    /// <summary>
    /// One page of the setup with fixed values (MatSetupWindow, ThixNoteSetup.Create): nothing is installed, removed or asked
    /// from the system. Progress shows an installation two thirds along, Finish the end of one that worked.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RenderSetupPage(string folder, string file, SetupSnapshotPage page, SnapshotReport report)
    {
        var installed = page == SetupSnapshotPage.Update ? "1.0.5-20261114" : Version;
        var hold = new TaskCompletionSource();
        var window = Setup.ThixNoteSetup.Create(page == SetupSnapshotPage.Uninstall, page == SetupSnapshotPage.Update, installed, ProgramFolder, async run =>
        {
            if (page != SetupSnapshotPage.Progress)
            {
                return;
            }

            run.Progress.Report(new MatSetupReport(F("Installiere ThixNote nach {0}", "Installing ThixNote to {0}", ProgramFolder), MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport(T("Programmdatei kopiert", "Program file copied"), MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport(T("Startmenü-Eintrag angelegt", "Start menu entry created"), MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport(T("Öffnen mit ThixNote: .md, .txts", "Open with ThixNote: .md, .txts"), MatSetupStepState.Running, 65));
            await hold.Task;
        });
        window.Show();
        Settle(window);
        if (page == SetupSnapshotPage.Options)
        {
            window.GoTo(MatSetupStepKind.Options);
        }
        else if (page is SetupSnapshotPage.Progress or SetupSnapshotPage.Finish)
        {
            _ = window.RunAsync();
        }

        Settle(window);
        Save(window, folder, file, report);
        hold.TrySetResult();
        Settle(window);
        window.Close();
    }

    private static void RenderMainWindow(string folder, string theme, SnapshotReport report)
    {
        var window = new MainWindow { Width = 1180, Height = 760 };
        window.Show();
        Settle(window, waitLonger: true);
        var notes = window.Notes.ViewModel;
        Save(window, folder, $"main-notes-{theme}.png", report);

        notes.ActiveDocument!.TogglePreviewCommand.Execute(null);
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-preview-{theme}.png", report);
        notes.ActiveDocument!.TogglePreviewCommand.Execute(null);

        notes.ActiveDocument = notes.Documents.Single(document => document.IsEncrypted);
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-locked-{theme}.png", report);
        notes.ActiveDocument = notes.Documents[0];

        window.ShowNotes();
        window.ShowSettings();
        var settings = window.PageHost.Content as Pages.SettingsPage ?? throw new InvalidOperationException("no settings page");
        Settle(window);
        Save(window, folder, $"main-settings-{theme}.png", report);
        RenderConnectionsTab(window, settings, folder, theme, report);

        // The about page tells this machine's system and folders: the pictures show a typical installation instead.
        window.ShowAbout();
        var about = window.PageHost.Content as Pages.AboutPage ?? throw new InvalidOperationException("no about page");
        about.SystemText.Text = $"Microsoft Windows 10.0.26100 ({UpdateService.PlatformKey}), .NET 10.0.0";
        about.NotesText.Text = NotesFolder;
        about.DataText.Text = DataFolder;
        Settle(window);
        Save(window, folder, $"main-about-{theme}.png", report);

        window.ShowNotes();
        window.ToggleSidebar();
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-folded-{theme}.png", report);
        window.ToggleSidebar();
        Settle(window);

        _ = PasswordDialogSnapshot(window, folder, theme, report);
        _ = TextInputDialog.AskAsync(window, T("Notiz umbenennen", "Rename note"), T("Titel", "Title"), notes.ActiveDocument!.Title);
        Settle(window);
        var rename = window.OwnedWindows.OfType<TextInputDialog>().Single();
        Settle(rename);
        Save(rename, folder, $"dialog-rename-{theme}.png", report);
        rename.Close();
        Settle(window);

        // The compact view: Notepad – the logo and the tabs in the title bar, the formatting bar, the text, the status bar.
        notes.IsCompactMode = true;
        window.Width = 960;
        window.Height = 640;
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-compact-{theme}.png", report);
        notes.IsCompactMode = false;

        window.IsExiting = true;
        window.Close();
        Settle(window);
    }

    private static Task PasswordDialogSnapshot(Window owner, string folder, string theme, SnapshotReport report)
    {
        var dialog = PasswordDialog.ForSnapshot();
        var shown = dialog.ShowDialog(owner);
        Settle(dialog);
        Save(dialog, folder, $"dialog-password-{theme}.png", report);
        dialog.Close();
        Settle(owner);
        return shown;
    }

    private static void RenderToast(string folder, string theme, SnapshotReport report)
    {
        var toast = MatNotification.Show(
            T("Update verfügbar", "Update available"),
            T("Version 1.1.2 wird installiert, wenn du ThixNote schließt. Deine Notizen bleiben, wie sie sind.", "Version 1.1.2 will be installed when you close ThixNote. Your notes stay as they are."));
        Settle(toast);
        Save(toast, folder, $"toast-{theme}.png", report);
        toast.Close();
        Settle(toast);
    }

    /// <summary>Lets the dispatcher, the layout and the render timer run; longer for the Markdown preview and the images.</summary>
    internal static void Settle(TopLevel topLevel, bool waitLonger = false)
    {
        for (var round = 0; round < (waitLonger ? 40 : 8); round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(waitLonger ? 40 : 15);
        }

        Dispatcher.UIThread.RunJobs();
        topLevel.UpdateLayout();
    }

    /// <summary>The English check of the tests (LanguageTests): sees every window right before its picture is taken.</summary>
    internal static Action<TopLevel, string>? InspectForTests { get; set; }

    private static void Save(TopLevel topLevel, string folder, string name, SnapshotReport report)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        InspectForTests?.Invoke(topLevel, name);
        var frame = topLevel.CaptureRenderedFrame() ?? throw new InvalidOperationException($"{name}: no frame was rendered");
        frame.Save(Path.Combine(folder, name));
        report.Written.Add(name);
    }

    /// <summary>
    /// Einstellungen › Verbindungen with three libraries (the open one on this computer, one on a server, one in MatCloud) in three states: the
    /// sign-in at a server, the code that waits for the browser, and the open library connected. No server and no browser: the libraries, the code,
    /// the account and the state are fixed values; the settings forget them again.
    /// </summary>
    private static void RenderConnectionsTab(MainWindow window, Pages.SettingsPage settings, string folder, string theme, SnapshotReport report)
    {
        SettingsService.UpdateLibraries(current => current with
        {
            ActiveLibraryId = LibraryService.MainId,
            Libraries =
            [
                new LibrarySettings { Id = LibraryService.MainId, Name = T("Notizen", "Notes") },
                new LibrarySettings
                {
                    Id = "work", Name = T("Arbeit", "Work"), NotesFolder = NotesFolder + T(" Arbeit", " Work"),
                    Cloud = new CloudSettings { ServerUrl = "https://notes.firma.example", UserName = "12", DisplayName = "Anna Berger", DeviceName = MachineName, DeviceId = 1, Kind = CloudKind.MatNote },
                },
                new LibrarySettings
                {
                    Id = "home", Name = T("Privat", "Personal"), NotesFolder = NotesFolder + T(" Privat", " Personal"),
                    Cloud = new CloudSettings { ServerUrl = CloudUrl, UserName = "anna", DisplayName = "Anna Berger", DeviceName = MachineName, DeviceId = 7 },
                },
            ],
        });
        window.RefreshLibrary();
        settings.ShowTab(Pages.SettingsPage.ConnectionsTab);
        settings.ChooseConnectionForSnapshot(CloudKind.MatNote);
        settings.ServerUrlBox.Text = ServerUrl;
        settings.DeviceNameBox.Text = MachineName;
        Settle(window);
        Save(window, folder, $"main-settings-connections-signin-{theme}.png", report);

        settings.ShowLinkCodeForSnapshot("K7QF-M2XD", $"{ServerUrl}/Account/Apps/Link?code=K7QF-M2XD", CloudKind.MatNote);
        Settle(window);
        Save(window, folder, $"main-settings-connections-code-{theme}.png", report);
        settings.ShowLinkCodeForSnapshot(null);

        SettingsService.UpdateCloud(_ => new CloudSettings { ServerUrl = ServerUrl, UserName = "3", DisplayName = "Anna Berger", DeviceName = MachineName, DeviceId = 1, Kind = CloudKind.MatNote });
        SyncService.ShowStatusForSnapshot(new SyncStatus(CloudState.Online, T("Synchronisiert", "Synced"), Moment.AddMinutes(-1)));
        Settle(window);
        Save(window, folder, $"main-settings-connections-{theme}.png", report);
        RenderSharing(window, folder, theme, report);
        RenderLinks(window, folder, theme, report);

        ForgetCloud();
        window.RefreshLibrary();
        settings.ShowLinkCodeForSnapshot(null);
        settings.ShowTab(Pages.SettingsPage.GeneralTab);
        Settle(window);
    }

    /// <summary>
    /// Geteilt (a note of Bea open, then "Von mir geteilt") and the dialog Freigeben, with the open library on a server: fixed shares and people, no server.
    /// </summary>
    private static void RenderSharing(MainWindow window, string folder, string theme, SnapshotReport report)
    {
        window.RefreshLibrary();
        var pie = T("Apfelkuchen", "Apple pie");
        var withMe = new SharedWithMe(
            [new SharedFolder(41, null, T("Rezepte", "Recipes"), "Bea Brandt", CanEdit: true)],
            [
                new SharedNote(51, 41, pie, "markdown", "Bea Brandt", CanEdit: true),
                new SharedNote(52, 41, T("Linsensuppe", "Lentil soup"), "markdown", "Bea Brandt", CanEdit: true),
                new SharedNote(53, null, T("Teamregeln", "Team rules"), "markdown", "Carl Weber", CanEdit: false),
                new SharedNote(54, null, "Budget 2027", "richtext", "Carl Weber", CanEdit: false),
            ]);
        var open = new SharedNoteText(51, pie, "markdown",
            T("# Apfelkuchen\n\n## Zutaten\n\n- 200 g Mehl\n- 100 g Butter\n- 80 g Zucker\n- 4 Äpfel\n- 1 TL Zimt\n\n## Zubereitung\n\n1. Teig kneten und 30 Minuten kühlen.\n2. Äpfel schälen und in Spalten schneiden.\n3. Bei 180 °C etwa 45 Minuten backen.",
                "# Apple pie\n\n## Ingredients\n\n- 200 g flour\n- 100 g butter\n- 80 g sugar\n- 4 apples\n- 1 tsp cinnamon\n\n## Preparation\n\n1. Knead the dough and chill it for 30 minutes.\n2. Peel the apples and cut them into wedges.\n3. Bake at 180 °C for about 45 minutes."),
            "1", CanEdit: true);
        var plan = T("Projektplan Q1", "Project plan Q1");
        var work = T("Arbeit", "Work");
        var bea = new NoteShare(61, false, 11, null, "bea", "Bea Brandt", CanEdit: true, null, false, false, null, null, 0, plan, NotesFolder + @"\" + plan + ".md");
        var team = new NoteShare(62, true, 11, null, null, null, CanEdit: false, new DateOnly(2026, 12, 23), HasPassword: true, AllowDownload: true, "Team",
            "https://notes.example.com/s/7f3k-q9wd", 3, plan, NotesFolder + @"\" + plan + ".md");
        var carl = new NoteShare(63, false, null, 21, "carl", "Carl Weber", CanEdit: false, null, false, false, null, null, 0, work, NotesFolder + @"\" + work);
        var shared = window.ShowSharedForSnapshot();
        shared.ShowTab(Pages.SharedPage.WithMeTab);
        shared.ShowForSnapshot(withMe, open, [team, carl, bea]);
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-shared-{theme}.png", report);
        shared.ShowTab(Pages.SharedPage.ByMeTab);
        Settle(window);
        Save(window, folder, $"main-shared-mine-{theme}.png", report);
        shared.ShowTab(Pages.SharedPage.WithMeTab);

        var dialog = ShareDialog.ForSnapshot(new ShareTarget(11, null, plan), [team, bea]);
        _ = dialog.ShowDialog(window);
        Settle(dialog);
        Save(dialog, folder, $"dialog-share-{theme}.png", report);
        dialog.Close();
        Settle(window);
    }

    /// <summary>
    /// A prompt built from snippets in a library on a server (5c.4): the links under the text and a note of another type in the list, the preview with the
    /// linked notes in it, the dialogs "Notiz verlinken" and "Werte einsetzen". The ids and the note of another type are a fixed state of the transport, no
    /// server; the notes and the state go again afterwards.
    /// </summary>
    private static void RenderLinks(MainWindow window, string folder, string theme, SnapshotReport report)
    {
        var notesFolder = SettingsService.NotesFolder;
        // the snippets and the prompt (titles = file names, the links name them) in the language of the pictures
        var role = T("Rolle Reviewer", "Reviewer role");
        var style = T("Stil knapp", "Terse style");
        var review = T("Code-Review", "Code review");
        var prompt = T(
            "# Code-Review\n\n[Rolle Reviewer](note:101) – antworte im [Stil knapp](note:102).\n\nPrüfe diesen Code in {{sprache|C#}} auf Fehler, Lesbarkeit und Tests:\n\n{{code}}",
            "# Code review\n\n[Reviewer role](note:101) – reply in [Terse style](note:102).\n\nCheck this code in {{language|C#}} for bugs, readability and tests:\n\n{{code}}");
        var created = new[]
        {
            NoteLibrary.CreateNote(notesFolder, role, T(
                "Du bist ein strenger, freundlicher Reviewer. Jeder Hinweis hat einen Grund und einen Vorschlag.",
                "You are a strict, friendly reviewer. Every remark has a reason and a suggestion.")),
            NoteLibrary.CreateNote(notesFolder, style, T("- kurze Sätze\n- keine Floskeln\n- Beispiele statt Theorie", "- short sentences\n- no filler\n- examples instead of theory")),
            NoteLibrary.CreateNote(notesFolder, review, prompt),
        };
        var now = AppClock.Now.LocalDateTime;
        for (var i = 0; i < created.Length; i++)
        {
            File.SetLastWriteTime(created[i], now.AddMinutes(-3 - i));
        }

        var revision = ((Moment.UtcTicks - TimeSpan.TicksPerMinute) / 10).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var state = new MatNoteState
        {
            Account = SyncService.AccountKeyOf(SettingsService.Get().Cloud),
            Paths = { [101] = role + ".md", [102] = style + ".md", [103] = review + ".md" },
            Others = { [104] = new MatNoteState.OtherEntry(T("Angebot Müller", "Proposal Müller"), "docx", null, revision) },
            OthersKnown = true,
        };
        state.Save(LibraryService.TransportStateFile);
        var notes = window.Notes.ViewModel;
        try
        {
            window.ShowNotes();
            window.RefreshLibrary();
            notes.RefreshLibrary();
            notes.OpenFiles([created[2]]);
            Settle(window, waitLonger: true);
            Save(window, folder, $"main-links-{theme}.png", report);

            notes.ShowLinkedNotes = true;
            notes.ActiveDocument!.TogglePreviewCommand.Execute(null);
            Settle(window, waitLonger: true);
            Save(window, folder, $"main-links-preview-{theme}.png", report);
            notes.ActiveDocument!.TogglePreviewCommand.Execute(null);
            notes.ShowLinkedNotes = false;

            var pick = NoteLinkDialog.Create(string.Empty, created[2]);
            _ = pick.ShowDialog(window);
            Settle(pick);
            Save(pick, folder, $"dialog-note-link-{theme}.png", report);
            pick.Close();
            Settle(window);

            var parameters = ParametersDialog.Create(NoteParameters.Find(prompt));
            _ = parameters.ShowDialog(window);
            Settle(parameters);
            Save(parameters, folder, $"dialog-parameters-{theme}.png", report);
            parameters.Close();
            Settle(window);
        }
        finally
        {
            notes.CloseDocumentCommand.Execute(notes.Documents.FirstOrDefault(d => NoteLibrary.IsSamePath(d.FilePath, created[2])));
            foreach (var path in created)
            {
                File.Delete(path);
            }

            File.Delete(LibraryService.TransportStateFile);
            notes.ActiveDocument = notes.Documents.FirstOrDefault();
            notes.RefreshLibrary();
        }
    }

    private static void ForgetCloud()
    {
        SyncService.ShowStatusForSnapshot(null);
        SettingsService.UpdateCloud(_ => new CloudSettings());
        SettingsService.UpdateLibraries(current => current with { Libraries = [], ActiveLibraryId = null });
    }

    /// <summary>Pins clock, version and computer name and keeps the policies out.</summary>
    private static IDisposable Isolate()
    {
        AppClock.Pin(Moment);
        AppInfo.Pin(Version, Channel, buildNumber: 0, MachineName);
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        Pages.SettingsPage.DisplayPathForSnapshot = path => NoteLibrary.IsSamePath(path, SettingsService.NotesFolder) ? NotesFolder : path;
        return new Restore(() =>
        {
            ForgetCloud();
            Pages.SettingsPage.DisplayPathForSnapshot = null;
            AccessPolicy.UsePolicyReaderForTests(null);
            AppInfo.Pin(null);
            AppClock.Pin(null);
        });
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}

/// <summary>What a snapshot wrote (file names) and what it left out, with the reason.</summary>
internal sealed class SnapshotReport
{
    public List<string> Written { get; } = [];

    public List<(string File, string Reason)> Skipped { get; } = [];
}

/// <summary>The pages of the setup that "ThixNote --snapshot" draws (setup-welcome ... setup-uninstall).</summary>
internal enum SetupSnapshotPage
{
    Welcome,
    Options,
    Progress,
    Finish,
    Update,
    Uninstall,
}
