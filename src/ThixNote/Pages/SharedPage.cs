using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;
using ThixNote.Controls;
using ThixNote.Core.Business;
using ThixNote.Core.Models;
using ThixNote.Dialogs;

namespace ThixNote.Pages;

/// <summary>
/// "Geteilt" of a library on a MatNote server (docs/MATNOTE-CLIENT.md 5c.3): "Mit mir geteilt" – the folders (as a tree) and notes others share with the person,
/// read and, when the share allows, written right here through the server; never files in the notes folder (decision D3), other types open in the browser –
/// and "Von mir geteilt" – every share of the person's own notes and folders, with "Bearbeiten" (the dialog Freigeben) and "Beenden". Every call goes through
/// <see cref="ShareService"/>.
/// </summary>
public sealed class SharedPage : UserControl
{
    public const string WithMeTab = "with-me";
    public const string ByMeTab = "by-me";

    private readonly TabControl _tabs = new() { Margin = new Thickness(0, 12, 0, 0) };
    private readonly TabItem _withMeTab = new() { Header = T("Mit mir geteilt", "Shared with me") };
    private readonly TabItem _byMeTab = new() { Header = T("Von mir geteilt", "Shared by me") };
    private readonly InfoBar _message = new() { Margin = new Thickness(0, 10, 0, 0) };

    private readonly ListBox _withMeList = new();
    private readonly TextBlock _withMeEmpty = new() { Text = T("Noch hat niemand etwas mit dir geteilt.", "Nobody has shared anything with you yet."), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 8) };
    private readonly TextBlock _noteTitle = new() { FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _noteMeta = new();
    private readonly InfoBar _noteMessage = new() { Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBox _editor = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Classes = { "editor" } };
    private readonly Button _save = new() { Content = new IconLabel { Icon = "check", Text = T("Speichern", "Save") } };
    private readonly Button _reload = new() { Content = new IconLabel { Icon = "refresh", Text = T("Neu laden", "Reload") } };
    private readonly Button _openInBrowser = new() { Content = new IconLabel { Icon = "external", Text = T("Im Browser öffnen", "Open in the browser") } };
    private readonly Grid _notePane = new() { RowDefinitions = new RowDefinitions("Auto,Auto,*"), IsVisible = false };
    private readonly TextBlock _noNote = new() { Text = T("Wähle links eine Notiz.", "Choose a note on the left."), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

    private readonly StackPanel _byMeList = new() { Spacing = 8, MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _byMeEmpty = new() { Text = T("Du hast noch nichts freigegeben. „Freigeben“ steht oben am Editor und bei einem Ordner über der Liste.", "You haven’t shared anything yet. “Share” is at the top of the editor and, for a folder, above the list."), TextWrapping = TextWrapping.Wrap, MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };

    private SharedNote? _selected;
    private SharedNoteText? _opened;
    private bool _isDirty;
    private bool _isFilling;
    private bool _isBusy;
    private bool _isSaving;

    /// <summary>The note as the server has it after a refused save (Neu laden shows it).</summary>
    private SharedNoteText? _pendingCurrent;

    /// <summary>Like a tab of the editor: 2 seconds after the last change the shared note is saved (and when the page is left).</summary>
    private readonly DispatcherTimer _autosave = new() { Interval = TimeSpan.FromSeconds(2) };

    public SharedPage()
    {
        _withMeList.Use(BackgroundProperty, "Mat.Surface");
        _withMeEmpty.Theme = Ui.Theme("MatText.Muted");
        _byMeEmpty.Theme = Ui.Theme("MatText.Muted");
        _noteMeta.Theme = Ui.Theme("MatText.Muted");
        _noNote.Theme = Ui.Theme("MatText.Muted");
        _save.Theme = Ui.Theme("MatButton.Primary");
        AutomationProperties.SetName(_withMeList, T("Mit mir geteilt", "Shared with me"));
        AutomationProperties.SetName(_editor, T("Text der geteilten Notiz", "Text of the shared note"));
        ToolTip.SetTip(_save, F("Speichern ({0})", "Save ({0})", Ui.Shortcut("S")));
        _message.Hide();
        _noteMessage.Hide();

        var heading = new StackPanel { Margin = new Thickness(28, 22, 28, 0) };
        heading.Children.Add(new TextBlock { Text = T("Geteilt", "Shared"), Theme = Ui.Theme("MatText.PageTitle") });
        heading.Children.Add(new TextBlock
        {
            Text = T("Notizen anderer bleiben auf dem Server und werden nie Dateien in deinem Notizordner. Du siehst von ihnen nur den Namen, nie eine Liste von Personen.", "Notes of others stay on the server and never become files in your notes folder. You see only their name, never a list of people."),
            Theme = Ui.Theme("MatText.Muted"),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 720,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 4, 0, 0),
        });
        heading.Children.Add(_message);

        // ---- Mit mir geteilt: the tree at the left, the note at the right ----
        var listColumn = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        listColumn.Children.Add(_withMeEmpty);
        var listScroll = new ScrollViewer { Content = _withMeList, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Grid.SetRow(listScroll, 1);
        listColumn.Children.Add(listScroll);
        var listBorder = new Border { Child = listColumn, BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(0, 0, 12, 0) };
        listBorder.Use(Border.BorderBrushProperty, "Mat.Border");

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 10, 0, 0), Children = { _save, _reload, _openInBrowser } };
        var header = new StackPanel { Spacing = 2, Children = { _noteTitle, _noteMeta, actions } };
        _notePane.Children.Add(header);
        Grid.SetRow(_noteMessage, 1);
        _notePane.Children.Add(_noteMessage);
        var editorBorder = new Border { Child = _editor, Margin = new Thickness(0, 12, 0, 0), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 8, 0, 0) };
        editorBorder.Use(Border.BorderBrushProperty, "Mat.Border");
        Grid.SetRow(editorBorder, 2);
        _notePane.Children.Add(editorBorder);
        var noteColumn = new Panel { Margin = new Thickness(20, 0, 0, 0), Children = { _noNote, _notePane } };

        var withMe = new Grid { ColumnDefinitions = new ColumnDefinitions("300,*"), Margin = new Thickness(28, 12, 28, 20) };
        withMe.Children.Add(listBorder);
        Grid.SetColumn(noteColumn, 1);
        withMe.Children.Add(noteColumn);
        _withMeTab.Content = withMe;

        // ---- Von mir geteilt ----
        var byMe = new StackPanel { Margin = new Thickness(28, 12, 28, 20), Spacing = 8, Children = { _byMeEmpty, _byMeList } };
        _byMeTab.Content = new ScrollViewer { Content = byMe, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

        _tabs.Items.Add(_withMeTab);
        _tabs.Items.Add(_byMeTab);
        _tabs.Margin = new Thickness(28, 12, 28, 0);
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        root.Children.Add(heading);
        Grid.SetRow(_tabs, 1);
        root.Children.Add(_tabs);
        var surface = new Border { Child = root };
        surface.Use(Border.BackgroundProperty, "Mat.Surface");
        Content = surface;

        _withMeList.SelectionChanged += async (_, _) => await OnSelectionChangedAsync();
        _editor.TextChanged += (_, _) =>
        {
            if (!_isFilling && _opened is { CanEdit: true })
            {
                _isDirty = true;
                _save.IsEnabled = true;
                _autosave.Stop();
                _autosave.Start();
            }
        };
        _autosave.Tick += async (_, _) =>
        {
            _autosave.Stop();
            await SaveAsync();
        };
        DetachedFromVisualTree += async (_, _) =>
        {
            _autosave.Stop();
            await SaveAsync();
        };
        _save.Click += async (_, _) => await SaveAsync();
        _reload.Click += async (_, _) => await ReloadAsync();
        _openInBrowser.Click += (_, _) =>
        {
            if (_selected is { } note)
            {
                Ui.OpenExternal(ShareService.BrowserUrlOf(note.Id));
            }
        };
    }

    /// <summary>Opens the dialog Freigeben for one of the person's own notes or folders (MainWindow); the list is read again afterwards.</summary>
    public Func<ShareTarget, Task>? EditShares { get; set; }

    /// <summary>The text of the shared note that is open (tests).</summary>
    internal TextBox Editor => _editor;

    internal Button SaveButton => _save;

    internal ListBox WithMeList => _withMeList;

    internal StackPanel ByMeList => _byMeList;

    internal InfoBar NoteMessage => _noteMessage;

    internal InfoBar Message => _message;

    /// <summary>Ctrl+S (MainWindow): the open shared note goes up now.</summary>
    public Task<bool> SaveNowAsync() => SaveAsync();

    /// <summary>A shared note with changes that are not on the server yet.</summary>
    public bool HasUnsavedChanges => _isDirty;

    public void ShowTab(string? tab) => _tabs.SelectedItem = tab == ByMeTab ? _byMeTab : tab == WithMeTab ? _withMeTab : _tabs.SelectedItem ?? _withMeTab;

    /// <summary>Reads both lists from the server; the open note stays open (and is read again when it has no unsaved changes).</summary>
    public async Task RefreshAsync()
    {
        _message.Hide();
        try
        {
            var withMe = await ShareService.SharedWithMeAsync();
            FillWithMe(withMe);
            var features = await ShareService.FeaturesAsync();
            FillByMe(await ShareService.SharedByMeAsync(), features.Contains("myShares"));
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    /// <summary>The snapshots: fixed lists, a note open, no server.</summary>
    internal void ShowForSnapshot(SharedWithMe withMe, SharedNoteText? open, IReadOnlyList<NoteShare> byMe)
    {
        FillWithMe(withMe);
        if (open is not null)
        {
            _isFilling = true;
            var item = _withMeList.Items.OfType<ListBoxItem>().FirstOrDefault(item => item.Tag is SharedNote note && note.Id == open.Id);
            _withMeList.SelectedItem = item;
            _isFilling = false;
            _selected = item?.Tag as SharedNote;
            if (_selected is { } note)
            {
                ShowNote(note, open);
            }
        }

        FillByMe(byMe, hasList: true);
    }

    // ---- Mit mir geteilt ----

    private void FillWithMe(SharedWithMe shared)
    {
        var selectedId = _selected?.Id;
        _isFilling = true;
        _withMeList.Items.Clear();
        foreach (var folder in shared.Folders.Where(f => f.ParentId is null).OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            AddFolder(shared, folder, 0);
        }

        foreach (var note in shared.Notes.Where(n => n.FolderId is null).OrderBy(n => n.Title, StringComparer.CurrentCultureIgnoreCase))
        {
            _withMeList.Items.Add(NoteRow(note, 0));
        }

        _withMeEmpty.IsVisible = _withMeList.Items.Count == 0;
        var again = _withMeList.Items.OfType<ListBoxItem>().FirstOrDefault(item => item.Tag is SharedNote note && note.Id == selectedId);
        _withMeList.SelectedItem = again;
        _isFilling = false;
        if (again?.Tag is SharedNote kept)
        {
            _selected = kept;
        }
        else if (selectedId is not null)
        {
            // no longer shared with the person
            _selected = null;
            _opened = null;
            _isDirty = false;
            _notePane.IsVisible = false;
            _noNote.IsVisible = true;
        }
    }

    private void AddFolder(SharedWithMe shared, SharedFolder folder, int depth)
    {
        _withMeList.Items.Add(Row("folder", folder.Name, $"{folder.Owner} · {Permission(folder.CanEdit)}", depth, folder));
        foreach (var child in shared.Folders.Where(f => f.ParentId == folder.Id).OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            AddFolder(shared, child, depth + 1);
        }

        foreach (var note in shared.Notes.Where(n => n.FolderId == folder.Id).OrderBy(n => n.Title, StringComparer.CurrentCultureIgnoreCase))
        {
            _withMeList.Items.Add(NoteRow(note, depth + 1));
        }
    }

    private static ListBoxItem NoteRow(SharedNote note, int depth)
        => Row(note.Type == "protected" ? "lock" : note.OpensHere ? "file-text" : "external", note.Title, $"{note.Owner} · {Permission(note.CanEdit)}", depth, note);

    private static ListBoxItem Row(string icon, string title, string meta, int depth, object tag)
    {
        var texts = new StackPanel { Spacing = 1 };
        texts.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        texts.Children.Add(new TextBlock { Text = meta, Theme = Ui.Theme("MatText.Faint"), FontSize = MatTokens.Type.FsSm, TextTrimming = TextTrimming.CharacterEllipsis });
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(depth * 18, 0, 0, 0) };
        grid.Children.Add(new MatIcon { Icon = icon, Size = 16, Margin = new Thickness(0, 2, 10, 0), VerticalAlignment = VerticalAlignment.Top });
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);
        var item = new ListBoxItem { Content = grid, Tag = tag, Padding = new Thickness(8, 6) };
        AutomationProperties.SetName(item, $"{title}, {meta}");
        return item;
    }

    private static string Permission(bool canEdit) => canEdit ? T("Bearbeiten", "Edit") : T("Lesen", "Read");

    private async Task OnSelectionChangedAsync()
    {
        if (_isFilling || _isBusy)
        {
            return;
        }

        var item = _withMeList.SelectedItem as ListBoxItem;
        if (item?.Tag is SharedNote note && note.Id == _selected?.Id)
        {
            return;
        }

        // what is not saved yet goes up first; when that is refused the note stays chosen
        if (_isDirty && !await SaveAsync())
        {
            _isFilling = true;
            _withMeList.SelectedItem = _withMeList.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is SharedNote n && n.Id == _selected?.Id);
            _isFilling = false;
            return;
        }

        if (item?.Tag is not SharedNote chosen)
        {
            _selected = null;
            _opened = null;
            _notePane.IsVisible = false;
            _noNote.IsVisible = true;
            _noNote.Text = item?.Tag is SharedFolder folder ? F("Ordner von {0} – wähle eine Notiz darin.", "Folder of {0} – choose a note in it.", folder.Owner) : T("Wähle links eine Notiz.", "Choose a note on the left.");
            return;
        }

        _selected = chosen;
        if (!chosen.OpensHere)
        {
            ShowNote(chosen, null);
            return;
        }

        await LoadAsync(chosen);
    }

    private async Task LoadAsync(SharedNote note)
    {
        _isBusy = true;
        try
        {
            ShowNote(note, await ShareService.OpenAsync(note));
        }
        catch (BusinessException exception)
        {
            ShowNote(note, null);
            _noteMessage.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            _isBusy = false;
        }
    }

    /// <summary>The note at the right: its text (read only unless the share allows editing), or – a type that is no text here – the way to the browser.</summary>
    private void ShowNote(SharedNote note, SharedNoteText? text)
    {
        _opened = text;
        _isDirty = false;
        _noNote.IsVisible = false;
        _notePane.IsVisible = true;
        _noteMessage.Hide();
        _noteTitle.Text = note.Title;
        _noteMeta.Text = F("Von {0} · {1}", "From {0} · {1}", note.Owner, note.CanEdit ? T("du darfst bearbeiten", "you can edit") : T("nur lesen", "read only"));
        _isFilling = true;
        _editor.Text = text?.Text ?? string.Empty;
        _isFilling = false;
        _editor.IsVisible = text is not null;
        _editor.IsReadOnly = text is not { CanEdit: true };
        _save.IsVisible = text is { CanEdit: true };
        _save.IsEnabled = false;
        _reload.IsVisible = text is not null;
        if (text is null && !note.OpensHere)
        {
            _noteMessage.Show(note.Type == "protected"
                ? T("Eine geschützte Notiz öffnest du im Browser mit dem Kennwort, das dir die Person gesagt hat.", "You open a protected note in the browser with the password the person told you.")
                : T("Diese Notiz ist kein Text (z. B. Rich Text, Word oder eine Datei) und öffnet sich im Browser.", "This note isn’t text (rich text, Word or a file, for example) and opens in the browser."), InfoSeverity.Info);
        }
    }

    /// <summary>Saves the open shared note; false when nothing was saved (refused, changed meanwhile, no server).</summary>
    private async Task<bool> SaveAsync()
    {
        if (_opened is not { CanEdit: true } opened || !_isDirty)
        {
            return true;
        }

        if (_isSaving)
        {
            return false;
        }

        _isSaving = true;

        _save.IsEnabled = false;
        _autosave.Stop();
        var text = _editor.Text ?? string.Empty;
        try
        {
            var saved = await ShareService.SaveAsync(opened, text);
            if (!ReferenceEquals(_opened, opened))
            {
                return true; // another note was opened meanwhile
            }

            _opened = saved;
            _isDirty = (_editor.Text ?? string.Empty) != text;
            _noteMessage.Show(T("Gespeichert.", "Saved."), InfoSeverity.Success);
            return true;
        }
        catch (SharedNoteChangedException changed)
        {
            _noteMessage.Show(T("Die Notiz wurde inzwischen auf dem Server geändert. Deine Fassung steht noch hier – kopiere sie, bevor du „Neu laden“ wählst.", "The note was changed on the server in the meantime. Your version is still here – copy it before you choose “Reload”."), InfoSeverity.Warning);
            _pendingCurrent = changed.Current;
            _save.IsEnabled = true;
            return false;
        }
        catch (BusinessException exception)
        {
            _noteMessage.Show(exception.Message, InfoSeverity.Error);
            _save.IsEnabled = true;
            return false;
        }
        finally
        {
            _isSaving = false;
        }
    }

    private async Task ReloadAsync()
    {
        if (_selected is not { } note)
        {
            return;
        }

        if (_isDirty && !await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Änderungen verwerfen?", "Discard changes?"), T("Deine Änderungen an dieser Notiz sind noch nicht gespeichert. Neu laden verwirft sie.", "Your changes to this note aren’t saved yet. Reloading discards them."), T("Verwerfen", "Discard"), isDestructive: true))
        {
            return;
        }

        _isDirty = false;
        if (_pendingCurrent is { } current && current.Id == note.Id)
        {
            _pendingCurrent = null;
            ShowNote(note, current);
            return;
        }

        await LoadAsync(note);
    }

    // ---- Von mir geteilt ----

    private void FillByMe(IReadOnlyList<NoteShare> shares, bool hasList)
    {
        _byMeList.Children.Clear();
        foreach (var share in shares)
        {
            _byMeList.Children.Add(ShareCard(share));
        }

        _byMeEmpty.Text = hasList
            ? T("Du hast noch nichts freigegeben. „Freigeben“ steht oben am Editor und bei einem Ordner über der Liste.", "You haven’t shared anything yet. “Share” is at the top of the editor and, for a folder, above the list.")
            : T("Dieser Server zeigt die Liste noch nicht (MatNote aktualisieren). Freigeben geht trotzdem: oben am Editor und bei einem Ordner über der Liste.", "This server doesn’t show the list yet (update MatNote). Sharing still works: at the top of the editor and, for a folder, above the list.");
        _byMeEmpty.IsVisible = shares.Count == 0;
    }

    private Border ShareCard(NoteShare share)
    {
        var title = share.Title ?? (share.LocalPath is { } path ? Path.GetFileNameWithoutExtension(path) : "–");
        var details = new List<string> { share.Who };
        if (!share.IsLink)
        {
            details.Add(Permission(share.CanEdit));
        }
        else
        {
            details.Add(share.HasPassword ? T("mit Passwort", "with password") : T("ohne Passwort", "without password"));
            details.Add(share.AllowDownload ? T("Herunterladen erlaubt", "download allowed") : T("kein Herunterladen", "no download"));
        }

        if (share.Until is { } until)
        {
            details.Add(F("bis {0:d}", "until {0:d}", until));
        }

        if (share.IsLink && share.Views > 0)
        {
            details.Add(share.Views == 1 ? T("1 Aufruf", "1 view") : F("{0} Aufrufe", "{0} views", share.Views));
        }

        var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        texts.Children.Add(new TextBlock { Text = string.Join(" · ", details), Theme = Ui.Theme("MatText.Muted"), TextTrimming = TextTrimming.CharacterEllipsis });
        if (share.Url is { } url)
        {
            texts.Children.Add(new SelectableTextBlock { Text = url, FontSize = MatTokens.Type.FsSm, TextWrapping = TextWrapping.Wrap });
        }

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        if (share.Url is { } link)
        {
            actions.Children.Add(IconButton("copy", T("Link kopieren", "Copy link"), F("Link für {0} kopieren", "Copy link for {0}", title), () => Ui.CopyToClipboard(this, link)));
        }

        var target = new ShareTarget(share.NoteId, share.FolderId, title);
        actions.Children.Add(IconButton("edit", T("Freigabe bearbeiten", "Edit share"), F("Freigaben von {0} bearbeiten", "Edit shares of {0}", title), async () =>
        {
            if (EditShares is not null)
            {
                await EditShares(target);
                await RefreshAsync();
            }
        }));
        actions.Children.Add(IconButton("x", T("Beenden", "Stop"), F("Freigabe von {0} für {1} beenden", "Stop sharing {0} with {1}", title, share.Who), () => _ = StopAsync(share, title)));

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        grid.Children.Add(new MatIcon { Icon = share.FolderId is not null ? "folder" : share.IsLink ? "link" : "file-text", Size = 20, Margin = new Thickness(0, 2, 14, 0), VerticalAlignment = VerticalAlignment.Top });
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);
        Grid.SetColumn(actions, 2);
        grid.Children.Add(actions);
        var card = new Border { Theme = Ui.Theme("MatCard"), Child = grid };
        AutomationProperties.SetName(card, $"{title}: {share.Who}");
        return card;
    }

    private static Button IconButton(string icon, string text, string name, Action click)
    {
        var button = new Button { Theme = Ui.Theme("MatButton.Icon"), Content = new MatIcon { Icon = icon, Size = 16 } };
        ToolTip.SetTip(button, text);
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    private async Task StopAsync(NoteShare share, string title)
    {
        var what = share.IsLink ? T("Der Link funktioniert danach nicht mehr.", "The link stops working.") : F("{0} sieht „{1}“ danach nicht mehr.", "{0} won’t see “{1}” anymore.", share.Who, title);
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Freigabe beenden?", "Stop sharing?"), what, T("Beenden", "Stop"), isDestructive: true))
        {
            return;
        }

        try
        {
            await ShareService.StopAsync(share);
            await RefreshAsync();
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }
}
