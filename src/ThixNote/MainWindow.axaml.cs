using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MatDesktop;
using ThixNote.Controls;
using ThixNote.Core.Business;
using ThixNote.Core.Infrastructure;
using ThixNote.Core.Models;
using ThixNote.Dialogs;
using ThixNote.Pages;
using ThixNote.ViewModels;

namespace ThixNote;

/// <summary>
/// The main window. Everything works with the keyboard (Ctrl on Windows, Cmd on macOS):
///   N / T new note, O open, S save, W close the tab, Tab / Shift+Tab (or PageDown / PageUp) the next / previous tab,
///   F / K search, E preview, D favourite, L lock, B / I bold / italic, F2 rename, + / - / 0 zoom,
///   1 / 2 / 3 Alle Notizen / Favoriten / Geteilt, "," settings, Shift+L the note list, Shift+B fold the menu, Shift+K the compact view,
///   Esc ends the search.
/// The chrome is MatDesktop's: MatTitleBar (DESK-03) with the tabs, as in Notepad, and MatNav (DESK-04). In the compact view
/// and narrower than 900 px the window is a small editor like Notepad: no menu, the note list over the editor.
/// </summary>
public partial class MainWindow : MatWindow
{
    /// <summary>Below this width of the window ThixNote is always a small editor like Notepad.</summary>
    public const double CompactWidth = MatNav.NarrowWindow;

    private static FilePickerFileType NoteFileType => new(T("Notizen", "Notes")) { Patterns = ["*.md", "*.txt", "*.txts"] };

    private readonly Lazy<SettingsPage> _settings;
    private readonly Lazy<AboutPage> _about = new(() => new AboutPage());
    private readonly Lazy<SharedPage> _shared;
    private readonly MatNavItem _navShared;
    private readonly MatNavItem _navAll;
    private readonly MatNavItem _navFavorites;
    private readonly MatNavItem _navSettings;
    private readonly List<MatNavItem> _navFolders = [];
    private readonly IconLabel _newFolderLabel = new() { Icon = "plus", Text = T("Neuer Ordner …", "New folder …") };
    private readonly IconLabel _notesFolderLabel = new() { Icon = "folder-open", Text = T("Notizordner öffnen", "Open notes folder") };
    private readonly TextBlock _cloudText = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170 };
    private readonly MatIcon _cloudIcon = new() { Icon = "cloud", Size = 16 };
    private readonly Avalonia.Controls.Shapes.Ellipse _cloudDot = new() { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -1) };
    private Button _cloudButton = null!;
    private Button _openFolderButton = null!;

    /// <summary>The open library in the title bar, before the tabs – only with more than one library; a click lists the others.</summary>
    private readonly Button _libraryButton;
    private readonly MatIcon _libraryIcon = new() { Size = 14, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _libraryText = new() { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold, MaxWidth = 180, TextTrimming = TextTrimming.CharacterEllipsis };
    private bool _isCompact;
    private bool _isLaidOut;

    public MainWindow()
    {
        InitializeComponent();
        UseOwnTitleBar();
        var settings = SettingsService.Get();
        // where it was; outside the screens connected now centred in its default size, maximised again on its screen (MatDesktop)
        var defaults = new AppSettings();
        RestorePlacement(
            new MatWindowPlacement(settings.WindowX, settings.WindowY, settings.WindowWidth, settings.WindowHeight, MatWindowPlacement.ParseMode(settings.WindowMode)),
            new Size(defaults.WindowWidth, defaults.WindowHeight));

        Notes = new NotesPage();
        _settings = new(() => new SettingsPage(Notes.ViewModel));
        _shared = new(() => new SharedPage { EditShares = target => ShareDialog.ShowAsync(this, target) });
        TitleBar.Logo = Ui.Logo;
        TitleBar.WordMark = Ui.WordMark();

        // The menu: the views, the folders, Settings below the line, the version at the foot (= About), folded or open as last time.
        _navAll = new MatNavItem("file-text", T("Alle Notizen", "All notes"), Ui.Shortcut("1")) { IsCurrent = true };
        _navFavorites = new MatNavItem("star", T("Favoriten", "Favorites"), Ui.Shortcut("2"));
        _navSettings = new MatNavItem("settings", T("Einstellungen", "Settings"), Ui.Shortcut(","));
        _navShared = new MatNavItem("users", T("Geteilt", "Shared"), Ui.Shortcut("3")) { IsVisible = false };
        AutomationProperties.SetName(_navShared, T("Geteilt", "Shared"));
        Sidebar.Items.AddRange([_navAll, _navFavorites, _navShared]);
        Sidebar.Settings = _navSettings;
        Sidebar.Version = AppInfo.Version;
        Sidebar.Channel = AppInfo.Channel;
        Sidebar.TitleBar = TitleBar;
        Sidebar.IsFolded = settings.IsSidebarCollapsed;
        Sidebar.FoldShortcut = Ui.Shortcut("B", shift: true);
        Sidebar.Foot = BuildMenuFoot();
        Sidebar.ItemInvoked += (_, item) => OnNavInvoked(item);
        Sidebar.AboutRequested += (_, _) => ShowAbout();
        Sidebar.UpdateRequested += (_, _) => ShowSettings(SettingsPage.UpdatesTab);
        Sidebar.FoldChanged += (_, folded) =>
        {
            SettingsService.Remember(current => current with { IsSidebarCollapsed = folded });
            RefreshMenuFoot();
        };
        RefreshMenuFoot();
        RebuildFolders();

        var notes = Notes.ViewModel;
        notes.PromptPassword = (title, askTwice) => PasswordDialog.AskAsync(this, title, askTwice);
        notes.PromptText = (title, label, initial) => TextInputDialog.AskAsync(this, title, label, initial);
        notes.ShowMessage = message => ConfirmDialog.ShowMessageAsync(this, "ThixNote", message);
        notes.Confirm = (title, message, confirm, destructive) => ConfirmDialog.AskAsync(this, title, message, confirm, destructive);
        notes.AskParameters = parameters => ParametersDialog.AskAsync(this, parameters);
        notes.CopyText = async text =>
        {
            if (Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(text);
            }
        };
        Notes.PickNoteLink = (query, exceptPath) => NoteLinkDialog.PickAsync(this, query, exceptPath);
        notes.PickExportPath = PickExportPathAsync;
        notes.PickFilesToOpen = PickFilesToOpenAsync;
        notes.FoldersChanged += RebuildFolders;
        notes.PropertyChanged += OnNotesPropertyChanged;
        Notes.SettingsRequested += (_, _) => ShowSettings();
        Notes.ShareRequested += (_, request) => _ = ShareAsync(request.Path, request.IsFolder);
        Notes.AboutRequested += (_, _) => ShowAbout();
        Notes.Tabs.TabList.SelectionChanged += (_, _) =>
        {
            if (PageHost.Content != Notes && notes.ActiveDocument is not null && Notes.Tabs.TabList.IsKeyboardFocusWithin)
            {
                ShowNotes();
            }
        };
        // A click on a tab – the chosen one too – leads back from the settings to the text (the compact view has no menu).
        Notes.Tabs.TabList.AddHandler(TappedEvent, (_, _) =>
        {
            if (PageHost.Content != Notes)
            {
                ShowNotes();
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        PageHost.Content = Notes;

        // The tabs in the title bar, as in Notepad; before them the open library when there is more than one.
        _libraryButton = new Button
        {
            Theme = Ui.Theme("MatButton.Ghost"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { _libraryIcon, _libraryText, new MatIcon { Icon = "chevron-down", Size = 12, VerticalAlignment = VerticalAlignment.Center } },
            },
        };
        _libraryButton.Click += (_, _) => ShowLibraryMenu();
        var titleCenter = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        titleCenter.Children.Add(_libraryButton);
        Grid.SetColumn(Notes.Tabs, 1);
        titleCenter.Children.Add(Notes.Tabs);
        TitleCenter.Content = titleCenter;
        RefreshLibrary();

        PlacementChanged += (_, placement) => SettingsService.Remember(current => current with
        {
            WindowX = placement.X,
            WindowY = placement.Y,
            WindowWidth = placement.Width,
            WindowHeight = placement.Height,
            WindowMode = placement.Mode.ToString(),
        });
        SizeChanged += (_, e) => ApplyLayout(e.NewSize.Width);

        UpdateCoordinator.Changed += (_, _) => Ui.Post(RefreshUpdate);
        RefreshUpdate();
        RefreshTitle();

        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);

        // Back in front: the notes may have been changed by another program meanwhile – read the list, and let the sync look.
        Activated += (_, _) =>
        {
            notes.RefreshLibrary();
            if (SyncService.IsConnected)
            {
                SyncService.Kick();
            }
        };
        Closing += (_, _) => notes.SaveSession();

        // The sync with MatCloud: its state at the foot of the menu, the notes it changed in the list and the tabs.
        SyncService.StatusChanged += OnSyncStatusChanged;
        SyncService.NotesChanged += OnNotesSynced;
        LibraryService.Changed += OnLibrariesChanged;
        Closed += (_, _) =>
        {
            SyncService.StatusChanged -= OnSyncStatusChanged;
            SyncService.NotesChanged -= OnNotesSynced;
            LibraryService.Changed -= OnLibrariesChanged;
        };
    }

    /// <summary>"Geteilt" in the menu (tests).</summary>
    internal MatNavItem SharedNavItem => _navShared;

    /// <summary>The open library in the title bar (tests).</summary>
    internal Button LibraryButton => _libraryButton;

    internal string LibraryTitle => _libraryText.Text ?? string.Empty;

    /// <summary>Set by App when ThixNote ends (update, setup): the window then closes without asking anything.</summary>
    public bool IsExiting { get; set; }

    /// <summary>
    /// The X, Alt+F4 and Cmd+W: with "Anwendung ins Tray minimieren" on the window only hides into the tray (the session is saved all the
    /// same); off – the default – it closes and ThixNote ends (App.ExitApplication), as "Beenden" in the tray does. The end of the session
    /// and the end of ThixNote close it for real.
    /// </summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!IsExiting && TrayBehavior.MinimizeToTray && e.CloseReason is not (WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown))
        {
            e.Cancel = true;
            HideToTray();
        }

        base.OnClosing(e);
    }

    /// <summary>Into the tray (macOS: out of the Dock as well); App.ShowMainWindow brings the window back.</summary>
    public void HideToTray()
    {
        Hide();
        TrayBehavior.ApplyDock(windowShown: false);
    }

    public NotesPage Notes { get; }

    /// <summary>The window is a small editor like Notepad: the compact view, or narrower than 900 px.</summary>
    public bool IsCompact => _isCompact;

    public bool IsSidebarCollapsed => Sidebar.IsFolded;

    public void ToggleSidebar() => Sidebar.IsFolded = !Sidebar.IsFolded;

    /// <summary>The version at the foot of the menu (<c>Version 1.1.0 · release</c>, SETUP-07): it opens About.</summary>
    public Button VersionButton => Sidebar.VersionButton;

    public void ShowNotes()
    {
        Sidebar.Select(Notes.ViewModel.View.Kind switch
        {
            NotesViewKind.Favorites => _navFavorites,
            NotesViewKind.Folder => _navFolders.FirstOrDefault(item => NoteLibrary.IsSamePath(item.Tag as string, Notes.ViewModel.View.FolderPath)),
            _ => _navAll,
        });
        PageHost.Content = Notes;
        Notes.FocusEditor();
    }

    /// <summary>The settings, optionally on one tab (SettingsPage.UpdatesTab).</summary>
    public void ShowSettings(string? tab = null)
    {
        Sidebar.Select(_navSettings);
        PageHost.Content = _settings.Value;
        _settings.Value.ShowTab(tab);
    }

    /// <summary>"Geteilt": what others share with the person and what the person shares (a library on a MatNote server only).</summary>
    public void ShowShared(string? tab = null)
    {
        if (!ShareService.IsAvailable)
        {
            ShowNotes();
            return;
        }

        Sidebar.Select(_navShared);
        var page = _shared.Value;
        PageHost.Content = page;
        page.ShowTab(tab);
        _ = page.RefreshAsync();
    }

    /// <summary>The snapshots: the page Geteilt without asking a server (the snapshot fills it).</summary>
    internal SharedPage ShowSharedForSnapshot()
    {
        Sidebar.Select(_navShared);
        PageHost.Content = _shared.Value;
        return _shared.Value;
    }

    /// <summary>"Freigeben" of a note or folder of the open library: the dialog, when the server has it already (else why not, in words).</summary>
    public async Task ShareAsync(string path, bool isFolder)
    {
        ShareTarget target;
        try
        {
            target = ShareService.TargetOf(path, isFolder);
        }
        catch (BusinessException exception)
        {
            await ConfirmDialog.ShowMessageAsync(this, T("Freigeben", "Share"), exception.Message);
            return;
        }

        await ShareDialog.ShowAsync(this, target);
        if (PageHost.Content is SharedPage shared)
        {
            await shared.RefreshAsync();
        }
    }

    public void ShowAbout()
    {
        Sidebar.Select(null);
        PageHost.Content = _about.Value;
    }

    /// <summary>Opens the search above the list (in the compact view the list opens over the editor for it).</summary>
    public void FocusSearch()
    {
        if (PageHost.Content != Notes)
        {
            ShowNotes();
        }

        Notes.ViewModel.IsListOpen = true;
        Dispatcher.UIThread.Post(() =>
        {
            Notes.SearchBox.Focus();
            Notes.SearchBox.SelectAll();
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// Wide: menu, list and editor, the tabs in the title bar after the word mark. Compact (the compact view, or narrower than
    /// 900 px): Notepad – the logo and the tabs in the title bar, no menu, the list over the editor.
    /// </summary>
    private void ApplyLayout(double width)
    {
        var compact = Notes.ViewModel.IsCompactMode || width < CompactWidth;
        Notes.ApplyCompact(compact, width);
        if (compact == _isCompact && _isLaidOut)
        {
            return;
        }

        _isLaidOut = true;
        _isCompact = compact;
        Sidebar.IsVisible = !compact;
        Sidebar.TitleBar = compact ? null : TitleBar;
        TitleBar.IsNameVisible = !compact;
        TitleBar.BrandWidth = compact ? 56 : MatNav.WidthFor(Sidebar.IsFolded, width);
        if (!compact)
        {
            Sidebar.ApplyWindowWidth(width);
        }
    }

    private void OnNavInvoked(MatNavItem item)
    {
        if (item == _navSettings)
        {
            ShowSettings();
            return;
        }

        if (item == _navShared)
        {
            ShowShared();
            return;
        }

        var notes = Notes.ViewModel;
        notes.SearchText = string.Empty;
        notes.View = item == _navFavorites ? NotesView.Favorites
            : item.Tag is string folder ? new NotesView(NotesViewKind.Folder, folder)
            : NotesView.All;
        if (!notes.IsListOpen)
        {
            notes.IsListOpen = true;
        }

        ShowNotes();
    }

    /// <summary>The folders of the library as items of the menu, after Alle Notizen and Favoriten.</summary>
    private void RebuildFolders()
    {
        var notes = Notes.ViewModel;
        foreach (var item in _navFolders)
        {
            Sidebar.Items.Remove(item);
        }

        _navFolders.Clear();
        foreach (var folder in notes.Folders)
        {
            var path = Path.Combine(notes.NotesFolder, folder);
            var item = new MatNavItem("folder", folder) { Tag = path };
            AutomationProperties.SetName(item, F("Ordner {0}", "Folder {0}", folder));
            _navFolders.Add(item);
        }

        Sidebar.Items.AddRange(_navFolders);
        if (PageHost.Content == Notes || PageHost.Content is null)
        {
            ShowNotesSelectionOnly();
        }
    }

    private void ShowNotesSelectionOnly() => Sidebar.Select(Notes.ViewModel.View.Kind switch
    {
        NotesViewKind.Favorites => _navFavorites,
        NotesViewKind.Folder => _navFolders.FirstOrDefault(item => NoteLibrary.IsSamePath(item.Tag as string, Notes.ViewModel.View.FolderPath)),
        _ => _navAll,
    });

    /// <summary>
    /// At the foot of the menu: a new folder, the notes folder in Explorer / Finder and the state of the cloud (it leads to
    /// Einstellungen › Verbindungen); icons only on the rail.
    /// </summary>
    private StackPanel BuildMenuFoot()
    {
        var notes = Notes.ViewModel;
        var newFolder = new Button { Content = _newFolderLabel, Theme = Ui.Theme("MatButton.Ghost"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Command = notes.CreateFolderCommand };
        var openFolder = _openFolderButton = new Button { Content = _notesFolderLabel, Theme = Ui.Theme("MatButton.Ghost"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Command = notes.OpenNotesFolderCommand };
        ToolTip.SetTip(newFolder, T("Neuer Ordner", "New folder"));
        ToolTip.SetTip(openFolder, F("Notizordner öffnen ({0})", "Open notes folder ({0})", notes.NotesFolder));
        AutomationProperties.SetName(newFolder, T("Neuer Ordner", "New folder"));
        AutomationProperties.SetName(openFolder, T("Notizordner öffnen", "Open notes folder"));

        _cloudButton = new Button
        {
            Theme = Ui.Theme("MatButton.Ghost"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { new Panel { Children = { _cloudIcon, _cloudDot } }, _cloudText },
            },
        };
        _cloudButton.Click += (_, _) => ShowSettings(SettingsPage.ConnectionsTab);
        return new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 0, 8), Children = { newFolder, openFolder, _cloudButton } };
    }

    private void RefreshMenuFoot()
    {
        _newFolderLabel.IsTextVisible = _notesFolderLabel.IsTextVisible = _cloudText.IsVisible = !Sidebar.IsFolded;
        RefreshCloudState();
    }

    /// <summary>The cloud in words with a dot in the colour of its state (the word too: never the colour alone).</summary>
    private void RefreshCloudState()
    {
        var cloud = SettingsService.Get().Cloud;
        var status = SyncService.Status;
        var server = cloud.Kind == CloudKind.MatNote;
        _cloudButton.IsVisible = !AccessPolicy.IsCloudDisabled;
        (_cloudText.Text, var dot) = status.State switch
        {
            CloudState.Online => (F("Synchronisiert · {0}", "Synced · {0}", server ? LibraryWords.Host(cloud.ServerUrl) : cloud.UserName), "Mat.Success"),
            CloudState.Syncing => (T("Synchronisiere …", "Syncing …"), "Mat.Accent"),
            CloudState.Connecting => (T("Verbinde …", "Connecting …"), "Mat.Accent"),
            CloudState.Offline => (server ? T("Server nicht erreichbar", "Server not reachable") : T("MatCloud nicht erreichbar", "MatCloud not reachable"), "Mat.Warning"),
            CloudState.SignedOut => (T("Abgemeldet – neu verbinden", "Signed out – connect again"), "Mat.Danger"),
            _ => cloud.IsConnected ? (server ? T("Server verbunden", "Server connected") : T("MatCloud verbunden", "MatCloud connected"), "Mat.Success") : (T("Verbinden", "Connect"), (string?)null),
        };
        _cloudIcon.Icon = cloud.IsConnected && server ? "server" : "cloud";
        _cloudDot.IsVisible = dot is not null;
        if (dot is not null)
        {
            _cloudDot.Use(Avalonia.Controls.Shapes.Shape.FillProperty, dot);
        }

        var tip = status.LastSync is { } last ? F("{0} (zuletzt {1})", "{0} (last synced {1})", status.Message, Ui.FormatDateTime(last)) : status.Message;
        ToolTip.SetTip(_cloudButton, Sidebar.IsFolded ? $"{_cloudText.Text}\n{tip}" : tip);
        AutomationProperties.SetName(_cloudButton, _cloudText.Text);
    }

    private void OnSyncStatusChanged(object? sender, SyncStatus status) => Ui.Post(() =>
    {
        RefreshCloudState();
        RefreshLibrary(); // a sign-in or a sign-out changes where the open library is
    });

    private void OnLibrariesChanged(object? sender, EventArgs e) => Ui.Post(() =>
    {
        RefreshLibrary();
        RefreshCloudState();
    });

    /// <summary>The open library in the title bar (only when there are others to switch to) and the notes folder at the foot of the menu.</summary>
    internal void RefreshLibrary()
    {
        var libraries = LibraryService.All();
        var active = LibraryService.Active;
        _libraryButton.IsVisible = libraries.Count > 1;
        _libraryIcon.Icon = LibraryWords.Icon(active);
        _libraryText.Text = active.Name;
        ToolTip.SetTip(_libraryButton, F("{0} · {1}\nBibliothek wechseln", "{0} · {1}\nSwitch library", active.Name, LibraryWords.Where(active)));
        AutomationProperties.SetName(_libraryButton, F("Bibliothek {0} – wechseln", "Library {0} – switch", active.Name));
        if (_openFolderButton is not null)
        {
            ToolTip.SetTip(_openFolderButton, F("Notizordner öffnen ({0})", "Open notes folder ({0})", Notes.ViewModel.NotesFolder));
        }

        // sharing: a library on a MatNote server, connected
        var canShare = ShareService.IsAvailable;
        _navShared.IsVisible = canShare;
        Notes.ViewModel.CanShare = canShare;

        // links to notes ([Title](note:ID)) and the notes of other types: a library on a MatNote server
        Notes.ViewModel.CanLink = NoteLinks.IsAvailable;
        Notes.ViewModel.RefreshOtherNotes();
        if (!canShare && PageHost.Content is SharedPage)
        {
            ShowNotes();
        }
    }

    /// <summary>The libraries to switch to (the open one ticked), then "Verbindungen …" (Einstellungen › Verbindungen: a new library, Umbenennen, Trennen).</summary>
    private void ShowLibraryMenu()
    {
        var menu = new MenuFlyout();
        var activeId = LibraryService.Active.Id;
        foreach (var library in LibraryService.All())
        {
            var id = library.Id;
            var item = new MenuItem
            {
                Header = library.Name,
                Icon = new MatIcon { Icon = id == activeId ? "check" : LibraryWords.Icon(library), Size = 16 },
            };
            ToolTip.SetTip(item, LibraryWords.Where(library));
            item.Click += (_, _) => OpenLibrary(id);
            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());
        var manage = new MenuItem { Header = T("Verbindungen …", "Connections …"), Icon = new MatIcon { Icon = "settings", Size = 16 } };
        manage.Click += (_, _) => ShowSettings(SettingsPage.ConnectionsTab);
        menu.Items.Add(manage);
        menu.ShowAt(_libraryButton);
    }

    /// <summary>Opens another library: the tabs of the one left close, the list shows the other one.</summary>
    public void OpenLibrary(string id)
    {
        try
        {
            Notes.ViewModel.OpenLibrary(id);
        }
        catch (BusinessException exception)
        {
            _ = ConfirmDialog.ShowMessageAsync(this, "ThixNote", exception.Message);
            return;
        }

        RefreshLibrary();
        RefreshCloudState();
        if (PageHost.Content == Notes)
        {
            ShowNotes();
        }
    }

    private void OnNotesSynced(object? sender, IReadOnlyList<NoteChange> changes) => Ui.Post(() => Notes.ViewModel.ApplySyncChanges(changes));

    /// <summary>A waiting update shows as a link above the version (SETUP-06); it leads to Einstellungen › Updates.</summary>
    private void RefreshUpdate() => Sidebar.UpdateVersion = UpdateCoordinator.AvailableVersion;

    private void OnNotesPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(NotesViewModel.ActiveDocument))
        {
            RefreshTitle();
            if (Notes.ViewModel.ActiveDocument is { } document)
            {
                document.PropertyChanged -= OnActiveDocumentPropertyChanged;
                document.PropertyChanged += OnActiveDocumentPropertyChanged;
            }
        }
        else if (e.PropertyName is nameof(NotesViewModel.View))
        {
            ShowNotesSelectionOnly();
        }
        else if (e.PropertyName is nameof(NotesViewModel.IsCompactMode))
        {
            ApplyLayout(ClientSize.Width > 0 ? ClientSize.Width : Width);
            Notes.FocusEditor();
        }
    }

    private void OnActiveDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DocumentViewModel.TabTitle) && ReferenceEquals(sender, Notes.ViewModel.ActiveDocument))
        {
            RefreshTitle();
        }
    }

    /// <summary>The title of the window (task bar, Alt+Tab): the note and the app.</summary>
    private void RefreshTitle() => Title = Notes.ViewModel.ActiveDocument is { } document ? $"{document.TabTitle} – ThixNote" : "ThixNote";

    /// <summary>The shortcuts of the window, before any control sees the key (the editor would take Ctrl+B for itself).</summary>
    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        var notes = Notes.ViewModel;
        var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        var modifiers = e.KeyModifiers;

        if (e.Key == Key.Escape && modifiers == KeyModifiers.None)
        {
            if (Notes.SearchBox.IsFocused)
            {
                notes.SearchText = string.Empty;
                if (_isCompact)
                {
                    notes.IsListOpen = false;
                }

                Notes.FocusEditor();
                e.Handled = true;
            }
            else if (_isCompact && notes.IsListOpen)
            {
                notes.IsListOpen = false;
                Notes.FocusEditor();
                e.Handled = true;
            }

            return;
        }

        if (e.Key == Key.F2 && modifiers == KeyModifiers.None)
        {
            notes.RenameActiveDocumentCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // Ctrl+Tab is Ctrl on macOS too (like a browser).
        if (e.Key == Key.Tab && modifiers.HasFlag(KeyModifiers.Control))
        {
            (modifiers.HasFlag(KeyModifiers.Shift) ? notes.PreviousDocumentCommand : notes.NextDocumentCommand).Execute(null);
            e.Handled = true;
            return;
        }

        if (!modifiers.HasFlag(command) || modifiers.HasFlag(KeyModifiers.Alt))
        {
            return;
        }

        var shift = modifiers.HasFlag(KeyModifiers.Shift);
        if (PageHost.Content is SharedPage shared)
        {
            // a shared note is open, not a tab: Ctrl+S saves it, the shortcuts of the tabs and the format bar stay off
            e.Handled = (e.Key, shift) switch
            {
                (Key.S, false) => Act(() => _ = shared.SaveNowAsync()),
                (Key.D1, false) => Act(() => OnNavInvoked(_navAll)),
                (Key.D2, false) => Act(() => OnNavInvoked(_navFavorites)),
                (Key.OemComma, false) => Act(() => ShowSettings()),
                _ => false,
            };
            return;
        }

        e.Handled = (e.Key, shift) switch
        {
            (Key.N or Key.T, false) => Run(notes.NewNoteCommand),
            (Key.O, false) => Run(notes.OpenFileFromDiskCommand),
            (Key.S, false) => Run(notes.SaveActiveDocumentCommand),
            (Key.W, false) => Run(notes.CloseDocumentCommand),
            (Key.D, false) => Run(notes.ToggleFavoriteCommand),
            (Key.C, true) => Run(notes.CopyActiveDocumentCommand),
            (Key.E, false) => Act(() => notes.ActiveDocument?.TogglePreviewCommand.Execute(null)),
            (Key.L, false) => Act(() => notes.ActiveDocument?.LockCommand.Execute(null)),
            (Key.L, true) => Run(notes.ToggleListCommand),
            (Key.B, true) => Act(() => Sidebar.IsFolded = !Sidebar.IsFolded),
            (Key.K, true) => Run(notes.ToggleCompactModeCommand),
            (Key.B, false) => Act(() => Notes.WrapSelection("**", "**")),
            (Key.I, false) => Act(() => Notes.WrapSelection("*", "*")),
            (Key.F or Key.K, false) => Act(FocusSearch),
            (Key.PageDown, false) => Run(notes.NextDocumentCommand),
            (Key.PageUp, false) => Run(notes.PreviousDocumentCommand),
            (Key.OemPlus or Key.Add, _) => Run(notes.ZoomInCommand),
            (Key.OemMinus or Key.Subtract, false) => Run(notes.ZoomOutCommand),
            (Key.D0 or Key.NumPad0, false) => Run(notes.ZoomResetCommand),
            (Key.D1, false) => Act(() => OnNavInvoked(_navAll)),
            (Key.D2, false) => Act(() => OnNavInvoked(_navFavorites)),
            (Key.D3, false) when ShareService.IsAvailable => Act(() => ShowShared()),
            (Key.OemComma, false) => Act(() => ShowSettings()),
            _ => false,
        };
    }

    private static bool Run(System.Windows.Input.ICommand command)
    {
        command.Execute(null);
        return true;
    }

    private static bool Act(Action action)
    {
        action();
        return true;
    }

    private async Task<string?> PickExportPathAsync(string suggestedName, string extension)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = T("Notiz exportieren", "Export note"),
            SuggestedFileName = suggestedName,
            DefaultExtension = extension.TrimStart('.'),
        });
        return file?.TryGetLocalPath();
    }

    private async Task<IReadOnlyList<string>> PickFilesToOpenAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Notiz öffnen", "Open note"),
            AllowMultiple = true,
            FileTypeFilter = [NoteFileType, FilePickerFileTypes.All],
        });
        return files.Select(file => file.TryGetLocalPath()).OfType<string>().ToList();
    }
}
