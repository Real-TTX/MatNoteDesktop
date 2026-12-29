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
using MatNote.Controls;
using MatNote.Core.Business;
using MatNote.Core.Infrastructure;
using MatNote.Core.Models;
using MatNote.Dialogs;
using MatNote.ViewModels;

namespace MatNote.Pages;

/// <summary>
/// The settings. Every change goes through the business layer (SettingsService, SyncService, UpdateService), which checks
/// values and policies; an error is shown at its field or above the tabs.
/// </summary>
public partial class SettingsPage : UserControl
{
    public const string GeneralTab = "general";
    public const string ConnectionsTab = "connections";
    public const string UpdatesTab = "updates";
    public const string AdvancedTab = "advanced";

    private readonly NotesViewModel _notes;
    private bool _isLoading;

    /// <summary>The sign-in in the browser that waits for its code to be confirmed (Abbrechen cancels it).</summary>
    private CancellationTokenSource? _signIn;
    private string? _verificationUrl;

    /// <summary>The way the open library is to be connected (null: the two ways are offered); the library it was chosen for.</summary>
    private CloudKind? _connectKind;
    private string? _shownLibraryId;
    private string? _shownLibraries;

    /// <summary>The new library's folder follows its name until one is chosen or typed.</summary>
    private bool _folderChosen;
    private bool _suggestingFolder;

    public SettingsPage()
        : this(new NotesViewModel())
    {
    }

    public SettingsPage(NotesViewModel notes)
    {
        _notes = notes;
        InitializeComponent();
        AutostartSwitch.IsCheckedChanged += (_, _) => Apply(() =>
        {
            if (AutostartSwitch.IsChecked == true)
            {
                AutostartService.Enable(App.ExecutablePath);
            }
            else
            {
                AutostartService.Disable();
            }
        });
        TrayRow.Description = TrayBehavior.Description;
        PolicyHelpText.Text = T(
            "Administratoren können MatNote per Richtlinie einschränken (LockConfiguration, DisableCloud, DisableUpdates) – unter Windows in HKLM\\SOFTWARE\\Policies\\MatNote, unter macOS per Konfigurationsprofil info.schmoldt.matnote.desktop.",
            "Administrators can restrict MatNote by policy (LockConfiguration, DisableCloud, DisableUpdates) – on Windows in HKLM\\SOFTWARE\\Policies\\MatNote, on macOS with the configuration profile info.schmoldt.matnote.desktop.");
        TraySwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { MinimizeToTray = TraySwitch.IsChecked == true }));
        LanguageRow.LanguageChanged += (_, language) => Apply(() => SettingsService.Update(settings => settings with { Language = language }));
        LanguageRow.RestartRequested += (_, _) => App.Instance.Restart();
        ThemeChoice.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { Theme = (ThemeChoice)Math.Max(0, ThemeChoice.SelectedIndex) }));
        WordWrapSwitch.IsCheckedChanged += (_, _) => Apply(() => _notes.WordWrap = WordWrapSwitch.IsChecked == true);
        CompactModeSwitch.IsCheckedChanged += (_, _) => Apply(() => _notes.IsCompactMode = CompactModeSwitch.IsChecked == true);
        CompactModeRow.Description += $" ({Ui.Shortcut("K", shift: true)}).";
        CheckUpdatesSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { CheckForUpdates = CheckUpdatesSwitch.IsChecked == true }));
        AutoInstallSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { InstallUpdatesAutomatically = AutoInstallSwitch.IsChecked == true }));
        ToolTip.SetTip(ZoomOutButton, F("Verkleinern ({0})", "Zoom out ({0})", Ui.Shortcut("-")));
        ToolTip.SetTip(ZoomInButton, F("Vergrößern ({0})", "Zoom in ({0})", Ui.Shortcut("+")));
        _notes.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(NotesViewModel.Zoom) or nameof(NotesViewModel.WordWrap) or nameof(NotesViewModel.IsCompactMode))
            {
                Ui.Post(Load);
            }
        };
        UpdateCoordinator.Changed += (_, _) => Ui.Post(() => ShowUpdateResult(UpdateService.LastResult));

        // Enter in a field of the sign-in signs in (the browser way from address and device name, else with the password).
        ServerUrlBox.KeyDown += OnBrowserFieldKeyDown;
        DeviceNameBox.KeyDown += OnBrowserFieldKeyDown;
        UserNameBox.KeyDown += OnPasswordFieldKeyDown;
        PasswordBox.KeyDown += OnPasswordFieldKeyDown;
        LibraryNameBox.KeyDown += OnLibraryFieldKeyDown;
        LibraryFolderBox.KeyDown += OnLibraryFieldKeyDown;
        LibraryNameBox.TextChanged += (_, _) => SuggestLibraryFolder();
        LibraryFolderBox.TextChanged += (_, _) => _folderChosen |= !_suggestingFolder && LibraryFolderBox.IsFocused;
        AttachedToVisualTree += (_, _) =>
        {
            SyncService.StatusChanged += OnSyncStatusChanged;
            LibraryService.Changed += OnLibrariesChanged;
            Load();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            SyncService.StatusChanged -= OnSyncStatusChanged;
            LibraryService.Changed -= OnLibrariesChanged;
        };
        Load();
    }

    /// <summary>Opens a tab (null: leave it where it is).</summary>
    public void ShowTab(string? tab)
    {
        Tabs.SelectedItem = tab switch
        {
            ConnectionsTab => CloudTabItem,
            UpdatesTab => UpdatesTabItem,
            AdvancedTab => AdvancedTabItem,
            GeneralTab => GeneralTabItem,
            _ => Tabs.SelectedItem,
        };
    }

    private void Load()
    {
        _isLoading = true;
        try
        {
            var settings = SettingsService.Get();
            var locked = AccessPolicy.IsConfigurationLocked;
            PolicyNote.IsVisible = locked || AccessPolicy.IsCloudDisabled || AccessPolicy.AreUpdatesDisabled;
            AutostartSwitch.IsChecked = AutostartService.IsEnabled();
            AutostartSwitch.IsEnabled = AutostartService.IsSupported && !locked;
            TraySwitch.IsChecked = settings.MinimizeToTray;
            TraySwitch.IsEnabled = !locked;
            ThemeChoice.SelectedIndex = (int)settings.Theme;
            LanguageRow.Show(settings.Language);
            WordWrapSwitch.IsChecked = _notes.WordWrap;
            CompactModeSwitch.IsChecked = _notes.IsCompactMode;
            ZoomText.Text = _notes.ZoomText;
            NotesFolderRow.Description = DisplayPathForSnapshot?.Invoke(SettingsService.NotesFolder) ?? SettingsService.NotesFolder;
            ThemeChoice.IsEnabled = LanguageRow.IsEnabled = ChangeFolderButton.IsEnabled = !locked;

            InstalledVersionText.Text = MatVersion.Format(AppInfo.Version, AppInfo.Channel);
            ChannelText.Text = AppInfo.Channel switch
            {
                "release" => "Release (main)",
                "nightly" => "Nightly (dev)",
                _ => T("Lokaler Build – keine Updates", "Local build – no updates"),
            };
            CheckUpdatesSwitch.IsChecked = settings.CheckForUpdates;
            AutoInstallSwitch.IsChecked = settings.InstallUpdatesAutomatically;
            LastCheckText.Text = UpdateService.LastCheck is { } last ? Ui.FormatDateTime(last) : "–";
            CheckUpdateButton.IsEnabled = UpdateService.CanUpdate;
            CheckUpdatesSwitch.IsEnabled = AutoInstallSwitch.IsEnabled = UpdateService.CanUpdate && !locked;
            LauncherManagedCard.IsVisible = LauncherLink.IsManaged;
            if (!UpdateService.CanUpdate)
            {
                UpdateMessage.Show(AccessPolicy.AreUpdatesDisabled
                    ? T("Updates wurden von deiner Organisation abgeschaltet.", "Updates were turned off by your organization.")
                    : MatVersion.LocalNote(AppInfo.Channel) ?? T("Lokaler Build – keine Updates.", "Local build – no updates."), InfoSeverity.Info);
            }
            else
            {
                ShowUpdateResult(UpdateService.LastResult);
            }

            DataFolderRow.Description = AppPaths.DataDirectory;
            LogFolderRow.Description = AppPaths.LogDirectory;
            LoadCloud();
        }
        finally
        {
            _isLoading = false;
        }
    }

    /// <summary>Runs a change through the business layer; its error shows at its field (or above the tabs).</summary>
    private void Apply(Action change)
    {
        if (_isLoading)
        {
            return;
        }

        PageMessage.Hide();
        FormErrors.ShowError(this, null, "");
        try
        {
            change();
        }
        catch (BusinessException exception)
        {
            if (!FormErrors.ShowError(this, exception.Field, exception.Message))
            {
                PageMessage.Show(exception.Message, InfoSeverity.Error);
            }

            Load();
        }
    }

    private void ShowUpdateResult(UpdateCheckResult? result)
    {
        if (result is null || !UpdateService.CanUpdate)
        {
            return;
        }

        InstallUpdateButton.IsVisible = result is { IsUpdateAvailable: true, CanInstall: true }; // else the message names the way
        var waiting = UpdateService.Downloaded is { } downloaded && downloaded.Manifest.BuildNumber == result.Manifest?.BuildNumber;
        UpdateMessage.Show(
            waiting ? F("{0} Sie ist geladen und wird installiert, wenn du MatNote schließt.", "{0} It is downloaded and will be installed when you close MatNote.", result.Message) : result.Message,
            result.HasFailed ? InfoSeverity.Warning : result.IsUpdateAvailable ? InfoSeverity.Success : InfoSeverity.Info);
        LastCheckText.Text = UpdateService.LastCheck is { } last ? Ui.FormatDateTime(last) : "–";
    }

    private async void OnChangeFolderClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        var start = await storage.TryGetFolderFromPathAsync(SettingsService.NotesFolder);
        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = T("Notizordner wählen", "Choose the notes folder"), SuggestedStartLocation = start });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } folder)
        {
            return;
        }

        Apply(() =>
        {
            SettingsService.SetNotesFolder(folder);
            _notes.ReloadNotesFolder();
        });
        Load();
    }

    private void OnOpenNotesFolderClick(object? sender, RoutedEventArgs e) => _notes.OpenNotesFolderCommand.Execute(null);

    private void OnZoomInClick(object? sender, RoutedEventArgs e) => _notes.ZoomInCommand.Execute(null);

    private void OnZoomOutClick(object? sender, RoutedEventArgs e) => _notes.ZoomOutCommand.Execute(null);

    private void OnZoomResetClick(object? sender, RoutedEventArgs e) => _notes.ZoomResetCommand.Execute(null);

    private async void OnCheckUpdateClick(object? sender, RoutedEventArgs e)
    {
        CheckUpdateButton.IsEnabled = false;
        try
        {
            ShowUpdateResult(await UpdateCoordinator.CheckAsync());
        }
        catch (BusinessException exception)
        {
            UpdateMessage.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            CheckUpdateButton.IsEnabled = UpdateService.CanUpdate;
        }
    }

    private async void OnInstallUpdateClick(object? sender, RoutedEventArgs e)
    {
        if (UpdateService.LastResult?.Manifest is not { } manifest)
        {
            return;
        }

        InstallUpdateButton.IsEnabled = CheckUpdateButton.IsEnabled = false;
        UpdateProgress.IsVisible = true;
        try
        {
            await UpdateCoordinator.InstallNowAsync(manifest, new Progress<double>(value => UpdateProgress.Value = value));
        }
        catch (Exception exception) when (exception is BusinessException or HttpRequestException or IOException or System.ComponentModel.Win32Exception)
        {
            UpdateMessage.Show(F("Das Update ist fehlgeschlagen: {0}", "The update failed: {0}", exception.Message), InfoSeverity.Error);
            InstallUpdateButton.IsEnabled = CheckUpdateButton.IsEnabled = true;
            UpdateProgress.IsVisible = false;
        }
    }

    /// <summary>An app MatLauncher keeps up to date: its page in the launcher (MatLauncher docs/MANAGED-APPS.md).</summary>
    private void OnShowInLauncherClick(object? sender, RoutedEventArgs e) => LauncherLink.ShowInLauncher();

    private void OnReleasePageClick(object? sender, RoutedEventArgs e) => Ui.OpenExternal(UpdateService.ReleasePageUrl(AppInfo.IsLocalBuild ? "release" : AppInfo.Channel));

    // ---- Verbindungen ----

    /// <summary>The snapshots show the paths of a typical installation instead of this machine's (null: the real ones).</summary>
    internal static Func<string, string>? DisplayPathForSnapshot { get; set; }

    /// <summary>The snapshots show the code as it waits for the browser (no cloud, no browser).</summary>
    internal void ShowLinkCodeForSnapshot(string? code, string url = "", CloudKind kind = CloudKind.MatCloud)
    {
        if (code is null)
        {
            HideLinkCode();
        }
        else
        {
            ShowLinkCode(code, url, kind);
        }

        LoadCloud();
    }

    /// <summary>The snapshots show the sign-in of one way, as after a click on "Server verbinden" or "Mit MatCloud synchronisieren".</summary>
    internal void ChooseConnectionForSnapshot(CloudKind? kind)
    {
        _connectKind = kind;
        LoadCloud();
    }

    /// <summary>
    /// The tab Verbindungen: the libraries, then the open one in one of three states – not connected (the two ways, then the sign-in of the one
    /// chosen: in the browser, for MatCloud user name and password as the second way), the code that waits for the browser, or the connection with its state.
    /// </summary>
    private void LoadCloud()
    {
        var active = LibraryService.Active;
        var cloud = active.Cloud;
        if (active.Id != _shownLibraryId)
        {
            // Another library is open: its own way to connect (the one of its last connection, if any) and its own address.
            _shownLibraryId = active.Id;
            _connectKind = cloud.ServerUrl.Length > 0 ? cloud.Kind : null;
            ServerUrlBox.Text = UserNameBox.Text = PasswordBox.Text = string.Empty;
            PasswordSignIn.IsVisible = false;
        }

        LoadLibraries(active.Id);
        ActiveLibraryTitle.Text = F("Geöffnete Bibliothek: {0}", "Open library: {0}", active.Name);
        var status = SyncService.Status;
        var waiting = CloudCode.IsVisible;
        CloudSignIn.IsVisible = !cloud.IsConnected && !waiting;
        CloudConnected.IsVisible = cloud.IsConnected && !waiting;
        CloudSignIn.IsEnabled = !AccessPolicy.IsCloudDisabled;
        if (AccessPolicy.IsCloudDisabled)
        {
            CloudMessage.Show(T(
                "Von deiner Organisation festgelegt: das Abgleichen mit einem Server oder mit MatCloud ist ausgeschaltet (Richtlinie DisableCloud).",
                "Set by your organization: syncing with a server or with MatCloud is turned off (policy DisableCloud)."), InfoSeverity.Warning);
        }
        else if (status.State == CloudState.SignedOut)
        {
            CloudMessage.Show(status.Message, InfoSeverity.Warning);
        }

        if (!cloud.IsConnected)
        {
            var toServer = _connectKind == CloudKind.MatNote;
            ConnectChoice.IsVisible = _connectKind is null;
            ConnectForm.IsVisible = _connectKind is not null;
            ServerUrlField.Label = toServer ? T("Adresse des Servers", "Server address") : T("Adresse der MatCloud", "MatCloud address");
            ServerUrlField.Hint = toServer
                ? T("Die Adresse deines MatNote, z. B. https://notes.example.com", "The address of your MatNote, e.g. https://notes.example.com")
                : T("Nur ändern, wenn du eine eigene MatCloud betreibst.", "Change it only if you run a MatCloud of your own.");
            AutomationProperties.SetName(ServerUrlBox, ServerUrlField.Label);
            DeviceNameField.Hint = toServer
                ? T("So erscheint dieser Computer im MatNote bei den verbundenen Apps.", "This is how this computer appears in MatNote under the connected apps.")
                : T("So erscheint dieser Computer in MatCloud unter „Geräte“.", "This is how this computer appears in MatCloud under “Devices”.");
            ShowPasswordSignInButton.IsVisible = !toServer;
            PasswordSignIn.IsVisible &= !toServer;
            if (string.IsNullOrEmpty(ServerUrlBox.Text) && _connectKind is { } kind)
            {
                // the address used before; the first sign-in at MatCloud starts with matcloud.info (a server has no such default)
                ServerUrlBox.Text = kind == cloud.Kind && cloud.ServerUrl.Length > 0 ? cloud.ServerUrl
                    : kind == CloudKind.MatCloud ? SyncService.DefaultServerUrl
                    : string.Empty;
            }

            if (string.IsNullOrEmpty(UserNameBox.Text) && cloud.Kind == CloudKind.MatCloud)
            {
                UserNameBox.Text = cloud.UserName;
            }

            if (string.IsNullOrEmpty(DeviceNameBox.Text))
            {
                DeviceNameBox.Text = cloud.DeviceName.Length > 0 ? cloud.DeviceName : AppInfo.MachineName;
            }

            return;
        }

        var server = cloud.Kind == CloudKind.MatNote;
        CloudAccountText.Text = server
            ? cloud.DisplayName.Length > 0 ? cloud.DisplayName : "–"
            : cloud.DisplayName.Length > 0 && cloud.DisplayName != cloud.UserName ? $"{cloud.DisplayName} ({cloud.UserName})" : cloud.UserName;
        CloudServerLabel.Text = server ? "Server" : "MatCloud";
        CloudServerText.Text = cloud.ServerUrl;
        CloudDeviceText.Text = cloud.DeviceName;
        CloudStateText.Text = status.Message;
        CloudLastSyncText.Text = status.LastSync is { } last ? Ui.FormatDateTime(last) : "–";
    }

    /// <summary>One card per library: name (the open one marked), where its notes are kept, its folder; Öffnen, Umbenennen, Trennen.</summary>
    private void LoadLibraries(string activeId)
    {
        var locked = AccessPolicy.IsConfigurationLocked;
        var libraries = LibraryService.All();
        var shown = string.Join('|', libraries.Select(l => $"{l.Id}/{l.Name}/{LibraryService.FolderOf(l)}/{l.Cloud.IsConnected}/{l.Cloud.Kind}/{l.Cloud.ServerUrl}")) + $"|{activeId}|{locked}";
        if (shown == _shownLibraries)
        {
            return; // the sync's state changes often: the cards (and a focus on them) stay
        }

        _shownLibraries = shown;
        LibraryList.Children.Clear();
        foreach (var library in libraries)
        {
            LibraryList.Children.Add(LibraryCard(library, library.Id == activeId, locked));
        }

        NewLibraryButton.IsEnabled = !locked;
        if (locked)
        {
            NewLibraryForm.IsVisible = false;
        }
    }

    private Border LibraryCard(LibrarySettings library, bool isOpen, bool locked)
    {
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        title.Children.Add(new TextBlock { Text = library.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        if (isOpen)
        {
            title.Children.Add(new Border { Theme = Ui.Theme("MatBadge.Soft"), VerticalAlignment = VerticalAlignment.Center, Child = new TextBlock { Text = T("Geöffnet", "Open") } });
        }

        var folder = LibraryService.FolderOf(library);
        var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(title);
        texts.Children.Add(new TextBlock { Text = LibraryWords.Where(library), Theme = Ui.Theme("MatText.Muted"), TextTrimming = TextTrimming.CharacterEllipsis });
        texts.Children.Add(new TextBlock { Text = DisplayPathForSnapshot?.Invoke(folder) ?? folder, Theme = Ui.Theme("MatText.Faint"), TextTrimming = TextTrimming.CharacterEllipsis });

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        if (!isOpen)
        {
            var open = new Button { Content = new IconLabel { Icon = "folder-open", Text = T("Öffnen", "Open") } };
            AutomationProperties.SetName(open, F("Bibliothek {0} öffnen", "Open library {0}", library.Name));
            open.Click += (_, _) => OpenLibrary(library.Id);
            actions.Children.Add(open);
        }

        if (!locked)
        {
            actions.Children.Add(CardButton("edit", T("Umbenennen", "Rename"), F("Bibliothek {0} umbenennen", "Rename library {0}", library.Name), () => _ = RenameLibraryAsync(library)));
            if (!isOpen)
            {
                actions.Children.Add(CardButton("logout", T("Trennen", "Disconnect"), F("Bibliothek {0} trennen", "Disconnect library {0}", library.Name), () => _ = RemoveLibraryAsync(library)));
            }
        }

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        grid.Children.Add(new MatIcon { Icon = LibraryWords.Icon(library), Size = 20, Margin = new Thickness(0, 2, 14, 0), VerticalAlignment = VerticalAlignment.Top });
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);
        Grid.SetColumn(actions, 2);
        grid.Children.Add(actions);
        var card = new Border { Theme = Ui.Theme("MatCard"), Child = grid };
        AutomationProperties.SetName(card, isOpen ? F("{0}, geöffnet", "{0}, open", library.Name) : library.Name);
        return card;
    }

    /// <summary>An icon button of a card: its word as the tooltip, the library in the name a screen reader says.</summary>
    private static Button CardButton(string icon, string text, string name, Action click)
    {
        var button = new Button { Theme = Ui.Theme("MatButton.Icon"), Content = new MatIcon { Icon = icon, Size = 16 } };
        ToolTip.SetTip(button, text);
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    private void OpenLibrary(string id)
    {
        CloudMessage.Hide();
        Apply(() => _notes.OpenLibrary(id));
        LoadCloud();
    }

    private async Task RenameLibraryAsync(LibrarySettings library)
    {
        if (Ui.WindowOf(this) is not { } window || await TextInputDialog.AskAsync(window, T("Bibliothek umbenennen", "Rename library"), "Name", library.Name) is not { } name)
        {
            return;
        }

        Apply(() => LibraryService.Rename(library.Id, name));
        LoadCloud();
    }

    /// <summary>"Trennen": the library leaves this computer's list; its folder, its notes and those on the server stay.</summary>
    private async Task RemoveLibraryAsync(LibrarySettings library)
    {
        var elsewhere = library.Cloud.IsConnected ? T(", die auf dem Server ebenso", ", and so do those on the server") : string.Empty;
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Bibliothek trennen?", "Disconnect library?"),
                F("„{0}“ verschwindet aus MatNote auf diesem Computer. Der Notizordner und seine Notizen bleiben, wie sie sind{1}.", "“{0}” disappears from MatNote on this computer. The notes folder and its notes stay as they are{1}.", library.Name, elsewhere),
                T("Trennen", "Disconnect"), isDestructive: true))
        {
            return;
        }

        Apply(() => LibraryService.Remove(library.Id));
        LoadCloud();
    }

    private void OnNewLibraryClick(object? sender, RoutedEventArgs e)
    {
        FormErrors.ShowError(this, null, "");
        _folderChosen = false;
        LibraryNameBox.Text = string.Empty;
        SuggestLibraryFolder();
        LibraryKindChoice.SelectedIndex = 0;
        NewLibraryForm.IsVisible = true;
        FocusWhenShown(LibraryNameBox);
    }

    private void OnCancelNewLibraryClick(object? sender, RoutedEventArgs e)
    {
        FormErrors.ShowError(this, null, "");
        NewLibraryForm.IsVisible = false;
    }

    /// <summary>Until a folder is chosen (or typed), the new library's folder follows its name.</summary>
    private void SuggestLibraryFolder()
    {
        if (_folderChosen)
        {
            return;
        }

        _suggestingFolder = true;
        LibraryFolderBox.Text = LibraryService.SuggestFolder(LibraryNameBox.Text ?? string.Empty);
        _suggestingFolder = false;
    }

    private async void OnPickLibraryFolderClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = T("Notizordner der Bibliothek wählen", "Choose the notes folder of the library") });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } folder)
        {
            LibraryFolderBox.Text = folder;
            _folderChosen = true;
        }
    }

    /// <summary>"Anlegen und öffnen": the library is made and opened; on a server or in MatCloud its sign-in follows right below.</summary>
    private void OnAddLibraryClick(object? sender, RoutedEventArgs e) => AddLibrary();

    private void AddLibrary()
    {
        CloudMessage.Hide();
        FormErrors.ShowError(this, null, "");
        var kind = LibraryKindChoice.SelectedIndex switch
        {
            1 => CloudKind.MatNote,
            2 => CloudKind.MatCloud,
            _ => (CloudKind?)null,
        };
        LibrarySettings library;
        try
        {
            library = LibraryService.Add(LibraryNameBox.Text ?? string.Empty, LibraryFolderBox.Text ?? string.Empty);
            _notes.OpenLibrary(library.Id);
        }
        catch (BusinessException exception)
        {
            var field = exception.Field == nameof(LibrarySettings.NotesFolder) ? "LibraryFolder" : exception.Field;
            if (!FormErrors.ShowError(this, field, exception.Message))
            {
                CloudMessage.Show(exception.Message, InfoSeverity.Error);
            }

            return;
        }

        NewLibraryForm.IsVisible = false;
        _shownLibraryId = library.Id;
        _connectKind = kind;
        ServerUrlBox.Text = UserNameBox.Text = PasswordBox.Text = string.Empty;
        CloudMessage.Show(kind is null
            ? F("Die Bibliothek „{0}“ ist angelegt und geöffnet.", "The library “{0}” is created and open.", library.Name)
            : F("Die Bibliothek „{0}“ ist angelegt und geöffnet. Melde sie jetzt an, damit ihre Notizen abgeglichen werden.", "The library “{0}” is created and open. Sign it in now so its notes sync.", library.Name), InfoSeverity.Success);
        LoadCloud();
        if (kind is not null)
        {
            FocusWhenShown(ServerUrlBox);
        }
    }

    private void OnConnectServerClick(object? sender, RoutedEventArgs e) => ChooseConnection(CloudKind.MatNote);

    private void OnConnectCloudClick(object? sender, RoutedEventArgs e) => ChooseConnection(CloudKind.MatCloud);

    private void OnOtherConnectionClick(object? sender, RoutedEventArgs e)
    {
        FormErrors.ShowError(this, null, "");
        _connectKind = null;
        ServerUrlBox.Text = string.Empty;
        LoadCloud();
        FocusWhenShown(ConnectServerButton);
    }

    private void ChooseConnection(CloudKind kind)
    {
        CloudMessage.Hide();
        FormErrors.ShowError(this, null, "");
        _connectKind = kind;
        ServerUrlBox.Text = string.Empty;
        LoadCloud();
        FocusWhenShown(ServerUrlBox);
    }

    /// <summary>A field that was hidden until now takes the focus once it is laid out; what it holds is selected, so typing replaces it.</summary>
    private static void FocusWhenShown(Control control) => Dispatcher.UIThread.Post(() =>
    {
        control.Focus();
        (control as TextBox)?.SelectAll();
    }, DispatcherPriority.Loaded);

    private void OnSyncStatusChanged(object? sender, SyncStatus status) => Ui.Post(LoadCloud);

    private void OnLibrariesChanged(object? sender, EventArgs e) => Ui.Post(LoadCloud);

    private void ShowLinkCode(string code, string url, CloudKind kind)
    {
        _verificationUrl = url;
        LinkCodeText.Text = code;
        LinkUrlText.Text = url;
        LinkHintText.Text = kind == CloudKind.MatNote
            ? T("Der Browser zeigt die Seite deines MatNote. Melde dich dort an, vergleiche den Code und erlaube den Zugriff – MatNote verbindet sich dann von selbst.",
                "The browser shows the page of your MatNote. Sign in there, compare the code and allow access – MatNote then connects by itself.")
            : T("Der Browser zeigt die Anmeldeseite deiner MatCloud. Melde dich dort an, vergleiche den Code und bestätige ihn – MatNote verbindet sich dann von selbst.",
                "The browser shows the sign-in page of your MatCloud. Sign in there, compare the code and confirm it – MatNote then connects by itself.");
        CloudCode.IsVisible = true;
        CloudSignIn.IsVisible = CloudConnected.IsVisible = false;
    }

    private void HideLinkCode()
    {
        _verificationUrl = null;
        CloudCode.IsVisible = false;
    }

    private void OnBrowserFieldKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            _ = SignInInBrowserAsync();
        }
    }

    private void OnPasswordFieldKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            _ = SignInWithPasswordAsync();
        }
    }

    private void OnLibraryFieldKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            AddLibrary();
        }
    }

    private async void OnBrowserSignInClick(object? sender, RoutedEventArgs e) => await SignInInBrowserAsync();

    private async void OnPasswordSignInClick(object? sender, RoutedEventArgs e) => await SignInWithPasswordAsync();

    /// <summary>
    /// "Im Browser anmelden": the server (MatNote) or MatCloud gives a code, the browser opens its page, the person signs in there and confirms the
    /// code; meanwhile the code is shown big here and MatNote waits (Abbrechen ends the wait). The open library is the one that gets connected.
    /// </summary>
    private async Task SignInInBrowserAsync()
    {
        if (_signIn is not null || _connectKind is not { } kind)
        {
            return;
        }

        CloudMessage.Hide();
        FormErrors.ShowError(this, null, "");
        BrowserSignInButton.IsEnabled = PasswordSignInButton.IsEnabled = false;
        using var cancel = new CancellationTokenSource();
        _signIn = cancel;
        try
        {
            var url = ServerUrlBox.Text ?? string.Empty;
            var device = DeviceNameBox.Text ?? string.Empty;
            if (kind == CloudKind.MatNote)
            {
                var signIn = await SyncService.StartServerSignInAsync(url, device, cancel.Token);
                ShowLinkCode(signIn.Code, signIn.VerificationUrl, kind);
                Ui.OpenExternal(signIn.VerificationUrl);
                CancelSignInButton.Focus();
                await SyncService.FinishServerSignInAsync(signIn, cancel.Token);
                CloudMessage.Show(T("Verbunden. Die Notizen dieser Bibliothek werden jetzt mit dem Server abgeglichen.", "Connected. The notes of this library now sync with the server."), InfoSeverity.Success);
            }
            else
            {
                var signIn = await SyncService.StartBrowserSignInAsync(url, device, cancel.Token);
                ShowLinkCode(signIn.Code, signIn.VerificationUrl, kind);
                Ui.OpenExternal(signIn.VerificationUrl);
                CancelSignInButton.Focus();
                await SyncService.FinishBrowserSignInAsync(signIn, cancel.Token);
                CloudMessage.Show(T("Verbunden. Die Notizen dieser Bibliothek werden jetzt mit MatCloud abgeglichen.", "Connected. The notes of this library now sync with MatCloud."), InfoSeverity.Success);
            }
        }
        catch (OperationCanceledException)
        {
            CloudMessage.Show(T("Die Anmeldung wurde abgebrochen.", "The sign-in was canceled."), InfoSeverity.Info);
        }
        catch (BusinessException exception)
        {
            ShowCloudError(exception);
        }
        finally
        {
            _signIn = null;
            HideLinkCode();
            BrowserSignInButton.IsEnabled = PasswordSignInButton.IsEnabled = true;
            LoadCloud();
        }
    }

    /// <summary>The second way to MatCloud: user name and password of a local account of the cloud (the password is not kept).</summary>
    private async Task SignInWithPasswordAsync()
    {
        if (_signIn is not null || _connectKind != CloudKind.MatCloud)
        {
            return;
        }

        CloudMessage.Hide();
        FormErrors.ShowError(this, null, "");
        BrowserSignInButton.IsEnabled = PasswordSignInButton.IsEnabled = false;
        try
        {
            await SyncService.ConnectAsync(ServerUrlBox.Text ?? string.Empty, UserNameBox.Text ?? string.Empty, PasswordBox.Text ?? string.Empty, DeviceNameBox.Text ?? string.Empty);
            PasswordBox.Text = string.Empty;
            CloudMessage.Show(T("Verbunden. Die Notizen dieser Bibliothek werden jetzt mit MatCloud abgeglichen.", "Connected. The notes of this library now sync with MatCloud."), InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            ShowCloudError(exception);
        }
        finally
        {
            BrowserSignInButton.IsEnabled = PasswordSignInButton.IsEnabled = true;
            LoadCloud();
        }
    }

    private void ShowCloudError(BusinessException exception)
    {
        if (exception.Field is "UserName" or "Password")
        {
            PasswordSignIn.IsVisible = true;
        }

        if (!FormErrors.ShowError(this, exception.Field, exception.Message))
        {
            CloudMessage.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private void OnShowPasswordSignInClick(object? sender, RoutedEventArgs e)
    {
        PasswordSignIn.IsVisible = !PasswordSignIn.IsVisible;
        if (PasswordSignIn.IsVisible)
        {
            (string.IsNullOrEmpty(UserNameBox.Text) ? UserNameBox : PasswordBox).Focus();
        }
    }

    private void OnOpenLinkAgainClick(object? sender, RoutedEventArgs e)
    {
        if (_verificationUrl is { } url)
        {
            Ui.OpenExternal(url);
        }
    }

    private void OnCancelSignInClick(object? sender, RoutedEventArgs e) => _signIn?.Cancel();

    private void OnSyncNowClick(object? sender, RoutedEventArgs e)
    {
        SyncService.Kick();
        CloudStateText.Text = T("Synchronisiere …", "Syncing …");
    }

    /// <summary>The notes in the browser: MatNote itself, or the pages of MatNote in MatCloud.</summary>
    private void OnOpenCloudClick(object? sender, RoutedEventArgs e)
    {
        var cloud = SettingsService.Get().Cloud;
        Ui.OpenExternal(cloud.Kind == CloudKind.MatNote ? cloud.ServerUrl : cloud.ServerUrl.TrimEnd('/') + "/Note");
    }

    /// <summary>"Trennen" of the open library: it stops syncing and stays on this computer with its notes; the server forgets this device.</summary>
    private async void OnDisconnectClick(object? sender, RoutedEventArgs e)
    {
        var cloud = SettingsService.Get().Cloud;
        var message = cloud.Kind == CloudKind.MatNote
            ? F("Diese Bibliothek gleicht nicht mehr mit {0} ab, und der Server vergisst dieses Gerät. Die Notizen auf diesem Computer und auf dem Server bleiben, wie sie sind.",
                "This library no longer syncs with {0}, and the server forgets this device. The notes on this computer and on the server stay as they are.", LibraryWords.Host(cloud.ServerUrl))
            : T("Dieser Computer wird aus deinem MatCloud-Konto entfernt und gleicht nicht mehr ab. Die Notizen auf diesem Computer bleiben, wie sie sind.",
                "This computer is removed from your MatCloud account and no longer syncs. The notes on this computer stay as they are.");
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Verbindung trennen?", "Disconnect?"), message, T("Trennen", "Disconnect"), isDestructive: true))
        {
            return;
        }

        await SyncService.DisconnectAsync();
        _connectKind = null;
        CloudMessage.Show(T("Getrennt. Die Notizen auf diesem Computer bleiben, wie sie sind.", "Disconnected. The notes on this computer stay as they are."), InfoSeverity.Info);
        LoadCloud();
    }

    private void OnOpenDataFolderClick(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.DataDirectory);
        Ui.OpenExternal(AppPaths.DataDirectory);
    }

    private void OnOpenLogFolderClick(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.LogDirectory);
        Ui.OpenExternal(AppPaths.LogDirectory);
    }
}
