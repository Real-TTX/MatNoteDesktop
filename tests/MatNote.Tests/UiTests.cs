using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MatDesktop;
using MatNote.Core.Business;
using MatNote.Core.Infrastructure;
using MatNote.Core.Models;
using MatNote.Dialogs;
using MatNote.ViewModels;

[assembly: AvaloniaTestApplication(typeof(MatNote.Tests.UiTestApp))]

namespace MatNote.Tests;

/// <summary>The real app (App.axaml, MatDesktop's theme, the pages) rendered headless with Skia: real pixels, no screen needed.</summary>
public static class UiTestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>
/// The main window driven by the keyboard like a user would, the narrow window (Notepad), and the snapshots of every window
/// in light and dark (MATNOTE_SCREENSHOTS=&lt;folder&gt; keeps them; docs/images has the ones of the README).
/// </summary>
public sealed class UiTests
{
    private static readonly string? ShotFolder = Environment.GetEnvironmentVariable("MATNOTE_SCREENSHOTS");

    [AvaloniaFact]
    public void The_title_is_the_tab_and_never_part_of_the_text()
    {
        using var data = new TestData(withSampleNotes: true);
        var window = Open(data, SampleNotes.Plan);
        var notes = window.Notes.ViewModel;

        Assert.Equal("Projektplan Q1", notes.ActiveDocument!.TabTitle);
        Assert.Equal("Projektplan Q1 – MatNote", window.Title);
        Assert.StartsWith("Ziel:", window.Notes.EditorBox.Text);
        Assert.DoesNotContain("Projektplan", window.Notes.EditorBox.Text);
    }

    [AvaloniaFact]
    public void A_new_note_is_named_after_its_first_line_until_it_is_renamed()
    {
        using var data = new TestData();
        var window = Open(data);
        var notes = window.Notes.ViewModel;

        window.KeyPressQwerty(PhysicalKey.N, CommandModifier);
        Settle(window);
        var document = notes.ActiveDocument!;
        Assert.StartsWith(NoteLibrary.DefaultTitle, document.Title);
        Assert.True(window.Notes.EditorBox.IsFocused, "a new note starts in the text");

        window.KeyTextInput("Einkauf für Samstag\nBrot");
        Settle(window);
        document.Save();
        Assert.Equal("Einkauf für Samstag", document.Title);
        Assert.True(File.Exists(Path.Combine(data.NotesFolder, "Einkauf für Samstag.md")));

        // Renamed by hand, the first line no longer names it.
        document.Rename("Wochenende");
        document.Text = "Ganz anders\n";
        document.Save();
        Assert.Equal("Wochenende", document.Title);
    }

    [AvaloniaFact]
    public void Shortcuts_format_save_switch_tabs_and_zoom()
    {
        using var data = new TestData(withSampleNotes: true);
        var window = Open(data, SampleNotes.Plan, SampleNotes.Shopping);
        var notes = window.Notes.ViewModel;
        var editor = window.Notes.EditorBox;

        // Ctrl+B bolds the selection (the window takes it before the text box does).
        editor.Focus();
        editor.SelectionStart = 0;
        editor.SelectionEnd = 4;
        window.KeyPressQwerty(PhysicalKey.B, CommandModifier);
        Settle(window);
        Assert.StartsWith("**Ziel**:", editor.Text);

        window.KeyPressQwerty(PhysicalKey.S, CommandModifier);
        Settle(window);
        Assert.False(notes.ActiveDocument!.IsDirty);
        Assert.StartsWith("**Ziel**:", File.ReadAllText(data.Notes[SampleNotes.Plan]));

        // Ctrl+Tab: the next tab; a plain text note has no Markdown formatting.
        window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.Control);
        Settle(window);
        Assert.Equal("Einkaufsliste", notes.ActiveDocument!.TabTitle);
        Assert.False(notes.ActiveDocument.CanFormat);

        window.KeyPressQwerty(PhysicalKey.Equal, CommandModifier);
        Settle(window);
        Assert.Equal(110, notes.Zoom);
        window.KeyPressQwerty(PhysicalKey.Digit0, CommandModifier);
        Settle(window);
        Assert.Equal(100, notes.Zoom);
    }

    [AvaloniaFact]
    public void Searching_filters_the_list_and_escape_goes_back_to_the_text()
    {
        using var data = new TestData(withSampleNotes: true);
        var window = Open(data, SampleNotes.Plan);
        var notes = window.Notes.ViewModel;
        Assert.Equal(data.Notes.Count, notes.LibraryItems.Count);

        window.KeyPressQwerty(PhysicalKey.F, CommandModifier);
        Settle(window);
        Assert.True(window.Notes.SearchBox.IsFocused);
        window.KeyTextInput("linsen");
        Settle(window);
        Assert.Equal("Rezept Linsensuppe", Assert.Single(notes.LibraryItems).Title);

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Settle(window);
        Assert.Equal(string.Empty, notes.SearchText);
        Assert.Equal(data.Notes.Count, notes.LibraryItems.Count);
        Assert.True(window.Notes.EditorBox.IsFocused);
    }

    [AvaloniaFact]
    public void A_protected_note_asks_for_its_password_in_the_place_of_the_text()
    {
        using var data = new TestData(withSampleNotes: true);
        var window = Open(data, SampleNotes.Secret);
        var document = window.Notes.ViewModel.ActiveDocument!;
        Assert.True(document.IsLocked);
        Assert.False(window.Notes.EditorBox.IsEffectivelyVisible);
        Assert.True(window.Notes.UnlockBox.IsFocused);

        document.UnlockPassword = "falsch";
        document.UnlockCommand.Execute(null);
        WaitUntil(window, () => !document.IsBusy);
        Assert.True(document.IsLocked);
        Assert.True(document.HasUnlockError);

        document.UnlockPassword = SampleNotes.Password;
        document.UnlockCommand.Execute(null);
        WaitUntil(window, () => !document.IsLocked);
        Assert.Contains("WLAN Gäste", window.Notes.EditorBox.Text);
    }

    [AvaloniaFact]
    public void The_tabs_are_in_the_title_bar_and_the_search_above_the_list()
    {
        using var data = new TestData(withSampleNotes: true);
        var window = Open(data, SampleNotes.Plan, SampleNotes.Shopping);
        Assert.True(window.TitleCenter.IsVisualAncestorOf(window.Notes.Tabs));
        Assert.True(window.Notes.Tabs.IsEffectivelyVisible);
        Assert.True(window.Notes.SearchBox.IsEffectivelyVisible);

        // Hidden list: Ctrl+F shows it for the search.
        window.Notes.ViewModel.ToggleListCommand.Execute(null);
        Settle(window);
        Assert.False(window.Notes.SearchBox.IsEffectivelyVisible);
        window.KeyPressQwerty(PhysicalKey.F, CommandModifier);
        Settle(window);
        Assert.True(window.Notes.SearchBox.IsFocused);

        // From the settings a click on the chosen tab leads back to the text.
        window.ShowSettings();
        Settle(window);
        window.Notes.Tabs.TabList.RaiseEvent(new TappedEventArgs(InputElement.TappedEvent, null!));
        Settle(window);
        Assert.Same(window.Notes, window.PageHost.Content);
    }

    [AvaloniaFact]
    public void A_narrow_window_is_a_small_editor_like_Notepad()
    {
        using var data = new TestData(withSampleNotes: true);
        var window = Open(data, SampleNotes.Plan, SampleNotes.Shopping);
        Assert.False(window.IsCompact);

        window.Width = 640;
        Settle(window);
        Assert.True(window.IsCompact);
        Assert.True(window.Notes.ViewModel.IsNarrow);
        Assert.False(window.Sidebar.IsVisible);
        Assert.True(window.TitleCenter.IsVisualAncestorOf(window.Notes.Tabs));
        Assert.False(window.Notes.ViewModel.IsListOpen);
        Assert.True(window.Notes.FormatBar.IsVisible);
        Assert.True(window.Notes.StatusBar.IsVisible);

        // Ctrl+F opens the list over the editor with its search; Esc closes it again.
        window.KeyPressQwerty(PhysicalKey.F, CommandModifier);
        Settle(window);
        Assert.True(window.Notes.ViewModel.IsListOpen);
        Assert.True(window.Notes.SearchBox.IsFocused);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Settle(window);
        Assert.False(window.Notes.ViewModel.IsListOpen);

        window.Width = 1180;
        Settle(window);
        Assert.False(window.IsCompact);
        Assert.True(window.Sidebar.IsVisible);
        Assert.True(window.Notes.ViewModel.IsListOpen);
    }

    [AvaloniaFact]
    public void The_compact_view_is_Notepad_at_any_width_and_is_remembered()
    {
        using var data = new TestData(withSampleNotes: true);
        var window = Open(data, SampleNotes.Plan, SampleNotes.Shopping);
        Assert.False(window.IsCompact);

        window.KeyPressQwerty(PhysicalKey.K, CommandModifier | RawInputModifiers.Shift);
        Settle(window);
        Assert.True(window.IsCompact);
        Assert.False(window.Notes.ViewModel.IsNarrow);
        Assert.False(window.Sidebar.IsVisible);
        Assert.False(window.Notes.ViewModel.IsListOpen);
        Assert.True(window.Notes.EditorBox.IsFocused);
        Assert.True(SettingsService.Get().IsCompactMode);

        // The next start opens compact again.
        window.IsExiting = true;
        window.Close();
        var next = new MainWindow { Width = 1180, Height = 760 };
        next.Show();
        Settle(next);
        Assert.True(next.IsCompact);

        next.KeyPressQwerty(PhysicalKey.K, CommandModifier | RawInputModifiers.Shift);
        Settle(next);
        Assert.False(next.IsCompact);
        Assert.True(next.Sidebar.IsVisible);
        Assert.True(next.Notes.ViewModel.IsListOpen);
        Assert.False(SettingsService.Get().IsCompactMode);
        next.IsExiting = true;
        next.Close();
    }

    [AvaloniaFact]
    public void The_menu_shows_the_folders_and_filters_the_list()
    {
        using var data = new TestData(withSampleNotes: true);
        var window = Open(data, SampleNotes.Plan);
        var notes = window.Notes.ViewModel;
        Assert.Contains("Arbeit", notes.Folders);
        var arbeit = window.Sidebar.Items.Single(item => item.Label == "Arbeit");
        arbeit.Command?.Execute(null);
        arbeit.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Settle(window);
        Assert.Equal(NotesViewKind.Folder, notes.View.Kind);
        Assert.Equal(3, notes.LibraryItems.Count);
        Assert.Equal("Arbeit", notes.ListTitle);
    }

    [AvaloniaFact]
    public void The_connections_tab_syncs_with_MatCloud_in_the_browser_with_the_keyboard()
    {
        using var data = new TestData();
        var cloud = new FakeCloud();
        var opened = new List<string>();
        SyncService.HandlerForTests = () => cloud;
        Ui.OpenExternalForTests = opened.Add;
        try
        {
            var window = Open(data);
            window.ShowSettings(Pages.SettingsPage.ConnectionsTab);
            Settle(window);
            var page = (Pages.SettingsPage)window.PageHost.Content!;
            Assert.True(page.CloudSignIn.IsVisible);
            Assert.True(page.ConnectChoice.IsVisible);
            Assert.False(page.ConnectForm.IsVisible);

            // "Mit MatCloud synchronisieren": its sign-in, the address first.
            Click(page.ConnectCloudButton);
            Settle(window);
            Assert.True(page.ConnectForm.IsVisible);
            Assert.True(page.ServerUrlBox.IsFocused);
            Assert.Equal("Adresse der MatCloud", page.ServerUrlField.Label);
            Assert.Equal("https://matcloud.info", page.ServerUrlBox.Text); // nobody has to know the address
            Assert.True(page.ShowPasswordSignInButton.IsVisible);
            Assert.Equal(AppInfo.MachineName, page.DeviceNameBox.Text);

            // Another address, typed over it, Enter: the code shows big, the browser opens the cloud's page for it.
            window.KeyTextInput("cloud.example.test");
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            WaitUntil(window, () => page.CloudCode.IsVisible);
            Assert.Equal(cloud.LastCode, page.LinkCodeText.Text);
            Assert.Equal($"https://cloud.example.test/Connect?code={cloud.LastCode}", Assert.Single(opened));
            Assert.True(page.CancelSignInButton.IsFocused);

            // Confirmed in the browser: connected, the state shows.
            cloud.Approve(cloud.LastCode!);
            WaitUntil(window, () => page.CloudConnected.IsVisible);
            Assert.True(SettingsService.Get().Cloud.IsConnected);
            Assert.Equal($"{FakeCloud.DisplayName} ({FakeCloud.UserName})", page.CloudAccountText.Text);
            Assert.False(page.CloudCode.IsVisible);

            window.IsExiting = true;
            window.Close();
        }
        finally
        {
            Ui.OpenExternalForTests = null;
        }
    }

    [AvaloniaFact]
    public void The_snapshot_draws_every_window_in_light_and_dark()
    {
        using var data = new TestData();
        var folder = ShotFolder ?? Path.Combine(data.Folder, "shots");
        var report = Snapshot.Render(folder);
        Assert.Equal(Snapshot.FileNames.Count, report.Written.Count + report.Skipped.Count);
        foreach (var file in report.Written)
        {
            Assert.True(new FileInfo(Path.Combine(folder, file)).Length > 1000, $"{file} is empty");
        }
    }

    [AvaloniaFact]
    public void The_version_reads_the_same_everywhere()
    {
        using var data = new TestData();
        AppInfo.Pin("1.1.42-20261116", "release", 42);
        try
        {
            var window = Open(data);
            Assert.Equal("Version 1.1.42-20261116 · release", ((Avalonia.Controls.TextBlock)window.VersionButton.Content!).Text);
            window.ShowAbout();
            Settle(window);
            var about = (Pages.AboutPage)window.PageHost.Content!;
            Assert.Equal("Version 1.1.42-20261116 · release", about.VersionText.Text);
        }
        finally
        {
            AppInfo.Pin(null);
        }
    }

    [AvaloniaFact]
    public void A_note_on_the_command_line_opens_and_a_second_start_hands_its_note_to_the_running_MatNote()
    {
        using var data = new TestData(withSampleNotes: true);
        var plan = data.Notes[SampleNotes.Plan];
        var shopping = data.Notes[SampleNotes.Shopping];

        // MatNote.exe <note> (a double click, "Öffnen mit"): the setup arguments and what is no file are left out.
        Assert.Equal([plan], App.NoteFilesIn([plan, "--restart", Path.Combine(data.Folder, "fehlt.md")]));
        var window = Open(data);
        var notes = window.Notes.ViewModel;
        notes.OpenFiles(App.NoteFilesIn([plan]));
        Settle(window);
        Assert.Equal(plan, notes.ActiveDocument?.FilePath);

        // A second start with a note hands it to the running MatNote (MatSingleInstance), which opens it as a tab.
        var handedOver = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var first = App.CreateSingleInstance(files => handedOver.TrySetResult(files));
        Assert.True(first.TryClaim([]));
        using var second = App.CreateSingleInstance(_ => { });
        Assert.False(second.TryClaim([shopping]), "the second start must not run on its own");
        Assert.True(handedOver.Task.Wait(TimeSpan.FromSeconds(10)), "the running MatNote got nothing");
        Assert.Equal([shopping], handedOver.Task.Result);

        notes.OpenFiles(handedOver.Task.Result);
        Settle(window);
        Assert.Equal(shopping, notes.ActiveDocument?.FilePath);
        Assert.Equal(2, notes.Documents.Count);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public void Anwendung_ins_Tray_minimieren_turned_on_hides_MatNote_into_the_tray_and_turned_off_again_closing_ends_it()
    {
        using var data = new TestData(withSampleNotes: true);
        var icon = new Avalonia.Controls.TrayIcon();
        Avalonia.Controls.TrayIcon.SetIcons(Application.Current!, [icon]);
        var window = Open(data, SampleNotes.Plan);
        var closed = 0;
        window.Closed += (_, _) => closed++;
        try
        {
            // off by default (an ordinary program): no icon, closing ends MatNote
            Assert.False(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.False(icon.IsVisible);
            window.ShowSettings();
            Settle(window);
            var page = (Pages.SettingsPage)window.PageHost.Content!;
            Assert.False(page.TraySwitch.IsChecked);
            Assert.Equal(TrayBehavior.Title, page.TrayRow.Title);
            Assert.Contains("Schließen beendet MatNote", page.TrayRow.Description);

            // turned on in Einstellungen › Allgemein: the icon is there, the X only hides
            page.TraySwitch.IsChecked = true;
            Settle(window);
            Assert.True(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.True(icon.IsVisible);
            window.Close();
            Settle(window);
            Assert.False(window.IsVisible);
            Assert.Equal(0, closed);

            // off again: no icon, the X closes the window and with it MatNote (App ends it when the window closed)
            window.Show();
            Settle(window);
            page.TraySwitch.IsChecked = false;
            Settle(window);
            Assert.False(SettingsService.Get().MinimizeToTray);
            TrayBehavior.ApplyTrayIcon();
            Assert.False(icon.IsVisible);
            window.Close();
            Settle(window);
            Assert.Equal(1, closed);
        }
        finally
        {
            Avalonia.Controls.TrayIcon.SetIcons(Application.Current!, []);
            icon.Dispose();
            if (closed == 0)
            {
                window.IsExiting = true;
                window.Close();
            }
        }
    }

    [AvaloniaFact]
    public void The_tray_menu_opens_MatNote_its_settings_and_ends_it()
    {
        var (opened, settings, quit) = (0, 0, 0);
        var tray = new Tray.TrayIcon(Application.Current!, () => opened++, () => settings++, () => quit++);
        try
        {
            var entries = tray.Menu.Build();
            Assert.Equal("MatNote öffnen", Assert.Single(entries, entry => entry.IsDefault).Text);
            Assert.Equal(["MatNote öffnen", "Einstellungen …", "Beenden"], entries.Where(entry => entry.Run is not null).Select(entry => entry.Text));
            foreach (var entry in entries.Where(entry => entry.Run is not null))
            {
                entry.Run!();
            }

            Assert.Equal((1, 1, 1), (opened, settings, quit));

            // macOS: a template image of its own (the menu bar colours it), drawn from the sprite
            using var mark = Tray.TrayIcon.Mark(template: true);
            Assert.Equal(new PixelSize(MatTrayIcons.Size, MatTrayIcons.Size), mark.PixelSize);
        }
        finally
        {
            tray.Dispose();
            Avalonia.Controls.TrayIcon.SetIcons(Application.Current!, []);
        }
    }

    [Fact]
    public void The_setup_asks_what_installer_json_offers()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // the setup assistant exists on Windows only
        }

        var options = Setup.MatNoteSetup.Options().ToList();
        Assert.Equal(["type:.md", "type:.txt", "type:.txts", "autostart", "tray", "shortcut", "updates"], options.Select(option => option.Key));
        Assert.Equal([true, false, true, false, false, false, true], options.Select(option => option.IsOn));
        var tray = Assert.Single(options, option => option.Key == "tray");
        Assert.Equal((TrayBehavior.Title, TrayBehavior.Description), (tray.Title, tray.Description));
        var choices = Setup.MatNoteSetup.Choices(options.ToDictionary(option => option.Key, option => option.IsOn));
        Assert.Equal([".md", ".txts"], choices.FileTypes);
        Assert.Equal((false, false, true, false), (choices.DesktopShortcut, choices.Autostart, choices.AutomaticUpdates, choices.MinimizeToTray));
        Assert.True(Setup.MatNoteSetup.Choices(new Dictionary<string, bool> { ["tray"] = true }).MinimizeToTray);
    }

    [Fact]
    public void No_window_writes_a_colour_of_its_own()
    {
        // DESK-02: every colour comes from MatDesktop's theme; the one value MatNote gives is its accent (App.Accent).
        var source = Path.Combine(Repository.Root, "src", "MatNote");
        var files = Directory.EnumerateFiles(source, "*.*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".axaml", StringComparison.Ordinal))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}MatDesktop{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        var literal = new System.Text.RegularExpressions.Regex(@"#[0-9A-Fa-f]{6}\b|#[0-9A-Fa-f]{8}\b|Color\.(Parse|FromRgb|FromArgb)|Colors\.\w+|Brushes\.\w+");
        var findings = files
            .SelectMany(file => File.ReadAllLines(file).Select((line, index) => (file, line, index)))
            .Where(item => literal.IsMatch(item.line) && !item.line.Contains("public const string Accent", StringComparison.Ordinal))
            .Select(item => $"{Path.GetRelativePath(source, item.file)}:{item.index + 1}: {item.line.Trim()}")
            .ToList();
        Assert.Empty(findings);
    }

    [Fact]
    public void The_copy_of_MatDesktop_is_unchanged()
    {
        // MatDesktop is copied from MatDesign (node tools/matdesktop-copy.js src/MatNote there) and never edited here.
        var folder = Path.Combine(Repository.Root, "src", "MatNote", "MatDesktop");
        var lines = File.ReadAllLines(Path.Combine(folder, "matdesktop.version"));
        Assert.StartsWith("MatDesktop ", lines[0]);
        foreach (var line in lines.Skip(1).Where(line => line.Length > 0))
        {
            var (hash, file) = (line[..64], line[66..]);
            var text = File.ReadAllText(Path.Combine(folder, file)).Replace("\r\n", "\n", StringComparison.Ordinal);
            var actual = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
            Assert.True(hash == actual, $"MatDesktop/{file} was changed: copy it again from MatDesign instead of editing it");
        }
    }

    [AvaloniaFact]
    public void The_window_starts_where_it_was_and_centred_in_its_default_size_when_that_is_off_the_screens()
    {
        using var data = new TestData();
        var probe = new MainWindow();
        var screen = probe.ScreenAreas().Single(area => area.IsPrimary);
        probe.Close();

        // on the screen: where it was, and a move, a resize and maximising are remembered
        SettingsService.Remember(settings => settings with { WindowX = screen.X + 30, WindowY = screen.Y + 20, WindowWidth = 900, WindowHeight = 600 });
        var window = new MainWindow();
        window.Show();
        Settle(window);
        Assert.Equal(new PixelPoint(screen.X + 30, screen.Y + 20), window.Position);
        Assert.Equal((900d, 600d), (window.Width, window.Height));

        window.Position = new PixelPoint(screen.X + 50, screen.Y + 40);
        window.Width = 1000;
        Settle(window);
        window.CapturePlacement();
        window.WindowState = WindowState.Maximized;
        Settle(window);
        window.CapturePlacement();
        var saved = SettingsService.Get();
        Assert.Equal((screen.X + 50, screen.Y + 40, 1000d, 600d, "Maximized"), (saved.WindowX, saved.WindowY, saved.WindowWidth, saved.WindowHeight, saved.WindowMode));
        window.Close();

        // on a screen that is gone: maximised again, its normal bounds the default size centred on the primary screen
        SettingsService.Remember(settings => settings with { WindowX = screen.Right + 4000, WindowY = screen.Y, WindowWidth = 2400, WindowHeight = 1500 });
        var again = new MainWindow();
        var defaults = new AppSettings();
        var height = Math.Min(defaults.WindowHeight, screen.Height / screen.Scaling);
        Assert.Equal(WindowState.Maximized, again.WindowState);
        Assert.Equal((defaults.WindowWidth, height), (again.Width, again.Height));
        Assert.True(MatWindowPlacement.IsVisible(again.Position.X, again.Position.Y, again.Width, again.Height, [screen]));

        // normal and off the screens: centred in the default size
        SettingsService.Remember(settings => settings with { WindowMode = "Normal" });
        var normal = new MainWindow();
        Assert.Equal(WindowState.Normal, normal.WindowState);
        Assert.Equal((defaults.WindowWidth, height), (normal.Width, normal.Height));
        Assert.Equal(screen.X + ((screen.Width - (int)Math.Round(defaults.WindowWidth * screen.Scaling)) / 2), normal.Position.X);
        again.Close();
        normal.Close();
    }

    [AvaloniaFact]
    public void The_connections_tab_connects_the_open_library_to_a_server_in_the_browser()
    {
        using var data = new TestData();
        var server = new FakeMatNote();
        var opened = new List<string>();
        SyncService.HandlerForTests = () => server;
        SyncService.ServerPollIntervalForTests = TimeSpan.FromMilliseconds(20);
        Ui.OpenExternalForTests = opened.Add;
        try
        {
            var window = Open(data);
            window.ShowSettings(Pages.SettingsPage.ConnectionsTab);
            Settle(window);
            var page = (Pages.SettingsPage)window.PageHost.Content!;
            Assert.Equal("Bibliothek auf diesem Computer", LibraryWords.Where(LibraryService.Active));

            // "Server verbinden": the address of the server, no password way (MatNote signs devices in in the browser only).
            Click(page.ConnectServerButton);
            Settle(window);
            Assert.True(page.ServerUrlBox.IsFocused);
            Assert.Equal("Adresse des Servers", page.ServerUrlField.Label);
            Assert.True(string.IsNullOrEmpty(page.ServerUrlBox.Text), "a server of one's own has no default");
            Assert.False(page.ShowPasswordSignInButton.IsVisible);
            window.KeyTextInput("notes.example.test");
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            WaitUntil(window, () => page.CloudCode.IsVisible);
            Assert.Equal(server.LastUserCode, page.LinkCodeText.Text);
            Assert.Equal($"https://notes.example.test/Account/Apps/Link?code={server.LastUserCode}", Assert.Single(opened));
            Assert.Contains("MatNote", page.LinkHintText.Text);

            // Allowed in the browser: the open library is on the server now.
            server.Approve(server.LastUserCode!);
            WaitUntil(window, () => page.CloudConnected.IsVisible);
            Assert.Equal(CloudKind.MatNote, SettingsService.Get().Cloud.Kind);
            Assert.Equal("Server", page.CloudServerLabel.Text);
            Assert.Equal(FakeMatNote.PersonName, page.CloudAccountText.Text);
            Assert.Equal("Bibliothek auf dem Server · notes.example.test", LibraryWords.Where(LibraryService.Active));

            // "Andere Verbindung" is gone with the connection; "Trennen" is what is left.
            Assert.False(page.CloudSignIn.IsVisible);
            Assert.True(page.DisconnectButton.IsVisible);
            window.IsExiting = true;
            window.Close();
        }
        finally
        {
            Ui.OpenExternalForTests = null;
            SyncService.ServerPollIntervalForTests = null;
        }
    }

    [AvaloniaFact]
    public void The_address_of_a_MatCloud_used_before_stays_and_is_not_offered_for_a_server()
    {
        using var data = new TestData();
        SettingsService.UpdateCloud(_ => new CloudSettings { ServerUrl = "https://cloud.example.com", UserName = "anna" }); // as after signing out
        var window = Open(data);
        window.ShowSettings(Pages.SettingsPage.ConnectionsTab);
        Settle(window);
        var page = (Pages.SettingsPage)window.PageHost.Content!;
        Assert.True(page.ConnectForm.IsVisible);
        Assert.Equal("https://cloud.example.com", page.ServerUrlBox.Text);

        Click(page.ConnectServerButton);
        Settle(window);
        Assert.True(string.IsNullOrEmpty(page.ServerUrlBox.Text));

        Click(page.ConnectCloudButton);
        Settle(window);
        Assert.Equal("https://cloud.example.com", page.ServerUrlBox.Text);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public void A_new_library_opens_with_its_own_notes_and_the_title_bar_switches_back()
    {
        using var data = new TestData(withSampleNotes: true);
        var window = Open(data, SampleNotes.Plan);
        var notes = window.Notes.ViewModel;
        var sampleCount = notes.LibraryItems.Count;
        Assert.False(window.LibraryButton.IsVisible, "one library: no switch in the title bar");

        window.ShowSettings(Pages.SettingsPage.ConnectionsTab);
        Settle(window);
        var page = (Pages.SettingsPage)window.PageHost.Content!;
        Assert.Single(page.LibraryList.Children);

        // "Neue Bibliothek …": the name, the folder follows it; Enter makes it and opens it.
        Click(page.NewLibraryButton);
        Settle(window);
        Assert.True(page.NewLibraryForm.IsVisible);
        Assert.True(page.LibraryNameBox.IsFocused);
        window.KeyTextInput("Arbeit");
        Settle(window);
        Assert.Equal(Path.Combine(Path.GetDirectoryName(data.NotesFolder)!, "MatNote Arbeit"), page.LibraryFolderBox.Text);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Settle(window);

        var arbeit = LibraryService.Active;
        Assert.Equal("Arbeit", arbeit.Name);
        Assert.True(Directory.Exists(arbeit.NotesFolder));
        Assert.False(page.NewLibraryForm.IsVisible);
        Assert.Empty(notes.Documents); // the tab of a note of the library left closed
        Assert.Empty(notes.LibraryItems);
        Assert.Equal(2, page.LibraryList.Children.Count);
        Assert.True(page.ConnectChoice.IsVisible, "a library on this computer offers the two ways");
        Assert.True(window.LibraryButton.IsVisible);
        Assert.Equal("Arbeit", window.LibraryTitle);

        // A second one on a server: its sign-in follows right away.
        Click(page.NewLibraryButton);
        Settle(window);
        page.LibraryNameBox.Text = "Team";
        page.LibraryKindChoice.SelectedIndex = 1;
        Click(page.AddLibraryButton);
        Settle(window);
        Assert.Equal("Team", LibraryService.Active.Name);
        Assert.True(page.ConnectForm.IsVisible);
        Assert.True(page.ServerUrlBox.IsFocused);
        Assert.Equal("Adresse des Servers", page.ServerUrlField.Label);
        Assert.Equal(3, page.LibraryList.Children.Count);

        // The same name for the folder is refused at the field; no library is made.
        Click(page.NewLibraryButton);
        Settle(window);
        page.LibraryNameBox.Text = "Noch eine";
        page.LibraryFolderBox.Text = arbeit.NotesFolder;
        Click(page.AddLibraryButton);
        Settle(window);
        Assert.True(page.NewLibraryForm.IsVisible);
        Assert.Equal(3, LibraryService.All().Count);

        // Back through the title bar: the notes of before.
        window.OpenLibrary(LibraryService.MainId);
        Settle(window);
        Assert.Equal(LibraryService.MainId, LibraryService.Active.Id);
        Assert.Equal(sampleCount, notes.LibraryItems.Count);
        Assert.Equal(LibraryService.DefaultName(new CloudSettings()), window.LibraryTitle);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public void The_shared_page_reads_and_writes_notes_of_others_and_lists_the_shares_of_the_person()
    {
        using var data = new TestData();
        var server = new FakeMatNote();
        using var connection = ConnectToServer(server);
        var apfel = server.ShareWithAnna("Bea Brandt", "Apfelkuchen", "# Apfelkuchen", "edit");
        server.ShareWithAnna("Carl", "Budget", "<p>x</p>", type: "richtext");
        var plan = NoteLibrary.CreateNote(data.NotesFolder, "Plan", "# Plan");
        Task.Run(() => SyncService.SyncOnceAsync()).GetAwaiter().GetResult();
        var target = ShareService.TargetOf(plan, isFolder: false);
        Task.Run(() => ShareService.ShareWithPersonAsync(target, "bea", canEdit: true)).GetAwaiter().GetResult();

        var window = Open(data);
        Assert.True(window.SharedNavItem.IsVisible);
        window.KeyPressQwerty(PhysicalKey.Digit3, CommandModifier);
        var page = Assert.IsType<Pages.SharedPage>(window.PageHost.Content);
        WaitUntil(window, () => page.WithMeList.Items.Count == 2 && page.ByMeList.Children.Count == 1);
        Assert.Empty(Directory.GetFiles(data.NotesFolder, "Apfelkuchen*", SearchOption.AllDirectories));

        // a note of Bea that Anna may edit: read from the server, written back with Ctrl+S
        page.WithMeList.SelectedItem = page.WithMeList.Items.OfType<ListBoxItem>().Single(item => item.Tag is SharedNote { Title: "Apfelkuchen" });
        WaitUntil(window, () => page.Editor.Text == "# Apfelkuchen");
        Assert.False(page.Editor.IsReadOnly);
        page.Editor.Focus();
        page.Editor.CaretIndex = page.Editor.Text!.Length;
        window.KeyTextInput(" mit Zimt");
        window.KeyPressQwerty(PhysicalKey.S, CommandModifier);
        WaitUntil(window, () => server.AllNotes[apfel.Id].Content == "# Apfelkuchen mit Zimt");
        Assert.Equal("Gespeichert.", page.NoteMessage.Text);

        // rich text opens in the browser
        var budget = page.WithMeList.Items.OfType<ListBoxItem>().Single(item => item.Tag is SharedNote { Title: "Budget" });
        page.WithMeList.SelectedItem = budget;
        Settle(window);
        Assert.False(page.Editor.IsVisible);

        // changed by Bea meanwhile: Anna's next save is refused, her text stays, and so does the note (no other one opens over it)
        page.WithMeList.SelectedItem = page.WithMeList.Items.OfType<ListBoxItem>().Single(item => item.Tag is SharedNote { Title: "Apfelkuchen" });
        WaitUntil(window, () => page.Editor.IsVisible && page.Editor.Text == "# Apfelkuchen mit Zimt");
        server.Edit(apfel.Id, note => note.Content = "Beas Fassung");
        page.Editor.Focus();
        page.Editor.CaretIndex = page.Editor.Text!.Length;
        window.KeyTextInput("!");
        window.KeyPressQwerty(PhysicalKey.S, CommandModifier);
        WaitUntil(window, () => page.NoteMessage.Text?.Contains("inzwischen", StringComparison.Ordinal) == true);
        Assert.Equal("Beas Fassung", server.AllNotes[apfel.Id].Content);
        Assert.Equal("# Apfelkuchen mit Zimt!", page.Editor.Text);
        page.WithMeList.SelectedItem = budget;
        WaitUntil(window, () => page.WithMeList.SelectedItem != budget);
        Assert.True(page.Editor.IsVisible);
        Assert.Equal("# Apfelkuchen mit Zimt!", page.Editor.Text);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public void The_share_dialog_names_a_person_exactly_and_makes_a_link()
    {
        using var data = new TestData();
        var server = new FakeMatNote();
        using var connection = ConnectToServer(server);
        var plan = NoteLibrary.CreateNote(data.NotesFolder, "Plan", "# Plan");
        Task.Run(() => SyncService.SyncOnceAsync()).GetAwaiter().GetResult();
        var window = new MainWindow { Width = 1180, Height = 760 };
        window.Show();
        window.Notes.ViewModel.OpenFiles([plan]);
        Settle(window);
        Assert.True(window.Notes.ShareButton.IsVisible);

        var dialog = Dialogs.ShareDialog.Create(ShareService.TargetOf(plan, isFolder: false));
        _ = dialog.ShowDialog(window);
        WaitUntil(window, () => dialog.UserNameBox.IsFocused);

        // a name that is not exactly someone's: refused at the field, nobody listed
        dialog.KeyTextInput("be");
        dialog.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        WaitUntil(window, () => FieldError(dialog, ShareService.UserNameField) is not null);
        Assert.Empty(dialog.PeopleList.Children);

        dialog.UserNameBox.Text = "bea";
        dialog.PermissionChoice.SelectedIndex = 1;
        Click(dialog.SharePersonButton);
        WaitUntil(window, () => dialog.PeopleList.Children.Count == 1);
        Assert.Null(FieldError(dialog, ShareService.UserNameField));
        Assert.Equal(("bea", "edit"), (server.Shares.Single().UserName, server.Shares.Single().Permission));

        // a link: a short password is refused at its field, then one with a password
        dialog.PasswordBox.Text = "abc";
        Click(dialog.CreateLinkButton);
        WaitUntil(window, () => FieldError(dialog, ShareService.PasswordField) is not null);
        dialog.PasswordBox.Text = "geheim";
        dialog.LabelBox.Text = "Team";
        Click(dialog.CreateLinkButton);
        WaitUntil(window, () => dialog.LinkList.Children.Count == 1);
        var link = server.Shares.Single(s => s.Kind == "link");
        Assert.Equal(("geheim", "Team"), (link.Password, link.Label));
        Assert.Equal("Link erstellt und kopiert.", dialog.Message.Text);

        dialog.Close();
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public void Links_to_notes_are_made_with_double_brackets_and_open_their_note_here_or_in_the_browser()
    {
        using var data = new TestData();
        var server = new FakeMatNote();
        using var connection = ConnectToServer(server);
        var stil = NoteLibrary.CreateNote(data.NotesFolder, "Stil", "Kurz und klar.");
        var review = NoteLibrary.CreateNote(data.NotesFolder, "Code-Review", "Siehe ");
        var bericht = server.AddNote("Bericht", "richtext", "<p>reich</p>");
        Task.Run(() => SyncService.SyncOnceAsync()).GetAwaiter().GetResult();
        var stilId = server.Find("Stil").Id;
        var opened = new List<string>();
        Ui.OpenExternalForTests = opened.Add;
        var window = new MainWindow { Width = 1180, Height = 760 };
        try
        {
            window.Show();
            var notes = window.Notes;
            notes.ViewModel.OpenFiles([review]);
            Settle(window);
            Assert.True(notes.NoteLinkButton.IsVisible);
            Assert.True(notes.LinkedNotesItem.IsVisible);
            Assert.False(notes.LinksBar.IsVisible);

            // the note of another type stands in the list and opens in the browser
            var row = Assert.Single(notes.ViewModel.LibraryItems, item => item.IsOther);
            Assert.Equal(("Bericht", "Rich Text · öffnet im Browser"), (row.Title, row.PreviewText));
            notes.ViewModel.SelectedLibraryItem = row;
            Assert.Equal([$"https://notes.example.test/Notes/View?id={bericht.Id}"], opened);
            Assert.Equal(review, notes.ViewModel.ActiveDocument!.FilePath);

            // [[ in the text: "Notiz verlinken", the search, Enter – the [[ gives way to the link
            notes.EditorBox.Focus();
            notes.EditorBox.CaretIndex = notes.EditorBox.Text!.Length;
            window.KeyTextInput("[");
            window.KeyTextInput("[");
            NoteLinkDialog? dialog = null;
            WaitUntil(window, () => (dialog = window.OwnedWindows.OfType<NoteLinkDialog>().FirstOrDefault()) is { SearchBox.IsFocused: true });
            Assert.Equal(["Bericht", "Stil"], dialog!.Shown.Select(c => c.Title));
            dialog.KeyTextInput("sti");
            WaitUntil(window, () => dialog.Shown.Count == 1);
            dialog.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            WaitUntil(window, () => !dialog.IsVisible);
            Assert.Equal($"Siehe [Stil](note:{stilId}) ", notes.EditorBox.Text);

            // the links under the text open their note as a tab
            WaitUntil(window, () => notes.LinksBar.IsVisible);
            var chip = Assert.Single(notes.LinkButtons);
            Click(chip);
            Settle(window);
            Assert.Equal(Path.GetFullPath(stil), notes.ViewModel.ActiveDocument!.FilePath);

            // Ctrl/Cmd+click on a link in the text follows it; a click alone only puts the caret there
            notes.ViewModel.OpenFiles([review]);
            notes.ViewModel.ActiveDocument!.Text = $"[Stil](note:{stilId}) steht vorn.";
            Settle(window);
            var onLink = notes.EditorBox.TranslatePoint(new Point(notes.EditorBox.Padding.Left + 20, notes.EditorBox.Padding.Top + 8), window)!.Value;
            window.MouseDown(onLink, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(onLink, MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            Assert.Equal(review, notes.ViewModel.ActiveDocument!.FilePath);
            window.MouseDown(onLink, MouseButton.Left, CommandModifier);
            window.MouseUp(onLink, MouseButton.Left, CommandModifier);
            Settle(window);
            Assert.Equal(Path.GetFullPath(stil), notes.ViewModel.ActiveDocument!.FilePath);

            // in the preview: a click on a link to a note opens it, one to a note of another type MatNote's page
            notes.ViewModel.OpenFiles([review]);
            notes.ViewModel.ActiveDocument!.Text = $"Siehe [Stil](note:{stilId}) und [Bericht](note:{bericht.Id}).";
            notes.ViewModel.ActiveDocument.Save();
            notes.ViewModel.ActiveDocument.TogglePreviewCommand.Execute(null);
            Settle(window);
            notes.Preview.Engine.HyperlinkCommand!.Execute($"note:{bericht.Id}");
            Assert.Equal($"https://notes.example.test/Notes/View?id={bericht.Id}", opened[^1]);
            notes.Preview.Engine.HyperlinkCommand.Execute($"note:{stilId}");
            Settle(window);
            Assert.Equal(Path.GetFullPath(stil), notes.ViewModel.ActiveDocument!.FilePath);

            // "Verlinkte Notizen einblenden": the preview has the linked note in its text
            notes.ViewModel.OpenFiles([review]);
            notes.ViewModel.ToggleLinkedNotesCommand.Execute(null);
            Assert.True(SettingsService.Get().ShowLinkedNotes);
            Assert.Contains("# Stil\n\nKurz und klar.", notes.ViewModel.ActiveDocument!.PreviewText, StringComparison.Ordinal);

            // and so has a copy, every link its title alone
            string? copied = null;
            notes.ViewModel.CopyText = text =>
            {
                copied = text;
                return Task.CompletedTask;
            };
            window.KeyPressQwerty(PhysicalKey.C, CommandModifier | RawInputModifiers.Shift);
            WaitUntil(window, () => copied is not null);
            Assert.StartsWith("Siehe Stil und Bericht.", copied, StringComparison.Ordinal);
            Assert.Contains("# Stil\n\nKurz und klar.", copied, StringComparison.Ordinal);
        }
        finally
        {
            Ui.OpenExternalForTests = null;
            window.IsExiting = true;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Copying_a_note_with_parameters_asks_for_their_values_first()
    {
        using var data = new TestData();
        var note = NoteLibrary.CreateNote(data.NotesFolder, "Übersetzen", "Übersetze {{text}} nach {{sprache|Englisch}}.");
        var window = new MainWindow { Width = 1180, Height = 760 };
        window.Show();
        var notes = window.Notes;
        notes.ViewModel.OpenFiles([note]);
        Settle(window);
        Assert.False(notes.NoteLinkButton.IsVisible);
        var copied = new List<string>();
        notes.ViewModel.CopyText = text =>
        {
            copied.Add(text);
            return Task.CompletedTask;
        };

        notes.ViewModel.CopyActiveDocumentCommand.Execute(null);
        ParametersDialog? dialog = null;
        WaitUntil(window, () => (dialog = window.OwnedWindows.OfType<ParametersDialog>().FirstOrDefault()) is not null);
        Assert.Equal(["", "Englisch"], dialog!.Boxes.Select(b => b.Text));
        dialog.Boxes[0].Text = "Hallo Welt";
        dialog.Take();
        WaitUntil(window, () => copied.Count == 1);
        Assert.Equal("Übersetze Hallo Welt nach Englisch.", copied[0]);
        Assert.Equal("Mit deinen Werten in die Zwischenablage kopiert", notes.ViewModel.ActiveDocument!.StatusText);

        // the values typed last are offered again; cancelled, nothing is copied
        notes.ViewModel.CopyActiveDocumentCommand.Execute(null);
        WaitUntil(window, () => (dialog = window.OwnedWindows.OfType<ParametersDialog>().FirstOrDefault(d => d.IsVisible)) is not null);
        Assert.Equal(["Hallo Welt", "Englisch"], dialog!.Boxes.Select(b => b.Text));
        dialog.Close();
        Settle(window);
        Assert.Single(copied);

        // a note without parameters is copied at once
        notes.ViewModel.ActiveDocument!.Text = "Einfach so";
        notes.ViewModel.CopyActiveDocumentCommand.Execute(null);
        WaitUntil(window, () => copied.Count == 2);
        Assert.Equal("Einfach so", copied[1]);

        window.IsExiting = true;
        window.Close();
    }

    /// <summary>The open library connected to the server in memory (signed in, allowed at once); disposing forgets the server.</summary>
    private static IDisposable ConnectToServer(FakeMatNote server)
    {
        SyncService.HandlerForTests = () => server;
        SyncService.ServerPollIntervalForTests = TimeSpan.FromMilliseconds(20);
        ShareService.ResetForTests();
        Task.Run(async () =>
        {
            var signIn = await SyncService.StartServerSignInAsync("https://notes.example.test", "ANNA-PC");
            server.Approve(signIn.Start.UserCode);
            await SyncService.FinishServerSignInAsync(signIn);
        }).GetAwaiter().GetResult();
        return new Forget(() => SyncService.ServerPollIntervalForTests = null);
    }

    private static string? FieldError(Avalonia.Controls.Control root, string field)
        => root.GetVisualDescendants().OfType<MatFormField>().FirstOrDefault(f => Controls.FormErrors.GetField(f) == field)?.Error;

    private sealed class Forget(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    private static void Click(Avalonia.Controls.Button button) => button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));

    private static RawInputModifiers CommandModifier => OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    /// <summary>The main window with these sample notes open as tabs (the first one chosen).</summary>
    private static MainWindow Open(TestData data, params string[] tabs)
    {
        var paths = tabs.Select(key => data.Notes[key]).ToList();
        SettingsService.Remember(settings => settings with { OpenFiles = paths, ActiveFile = paths.FirstOrDefault(), WindowWidth = 1180, WindowHeight = 760 });
        var window = new MainWindow { Width = 1180, Height = 760 };
        window.Show();
        Settle(window);
        return window;
    }

    private static void Settle(MainWindow window)
    {
        for (var round = 0; round < 6; round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }

        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static void WaitUntil(MainWindow window, Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(15);
        while (!condition() && DateTime.UtcNow < until)
        {
            Settle(window);
            Thread.Sleep(20);
        }

        Settle(window);
    }
}
