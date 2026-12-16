using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using MatDesktop;
using ThixNote.Controls;
using ThixNote.Core.Business;
using ThixNote.ViewModels;

namespace ThixNote.Pages;

/// <summary>
/// The notes page: the list (with the search) and the editor (Notepad's layout: the formatting bar, the text, the status bar;
/// the tabs are in the title bar of MainWindow). The formatting buttons put Markdown around the selection or in front of the
/// line; the editor reports the caret for the status bar. Compact (MainWindow.ApplyLayout) the list opens over the editor.
/// </summary>
public partial class NotesPage : UserControl
{
    public const double ListWidth = 340;

    private DocumentViewModel? _document;
    private string _shownLinks = string.Empty;
    private bool _isPickingLink;

    public NotesPage()
        : this(new NotesViewModel())
    {
    }

    public NotesPage(NotesViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel;
        DataContext = viewModel;
        Tabs = new TabStrip { DataContext = viewModel };
        Preview.MarkdownStyleName = "FluentTheme";
        ListPane.Width = ListWidth;
        Root.ColumnDefinitions[0].Width = GridLength.Auto;

        ToolTip.SetTip(NewNoteButton, F("Neue Notiz ({0})", "New note ({0})", Ui.Shortcut("N")));
        ToolTip.SetTip(ListToggle, F("Notizliste ein- und ausblenden ({0})", "Show or hide the note list ({0})", Ui.Shortcut("L", shift: true)));
        ToolTip.SetTip(BoldButton, F("Fett ({0})", "Bold ({0})", Ui.Shortcut("B")));
        ToolTip.SetTip(ItalicButton, F("Kursiv ({0})", "Italic ({0})", Ui.Shortcut("I")));
        ToolTip.SetTip(PreviewButton, F("Vorschau / Bearbeiten ({0})", "Preview / Edit ({0})", Ui.Shortcut("E")));
        ToolTip.SetTip(FavoriteButton, F("Favorit ({0})", "Favorite ({0})", Ui.Shortcut("D")));
        ToolTip.SetTip(NoteLinkButton, T("Notiz verlinken ([[ im Text)", "Link to a note ([[ in the text)"));
        ToolTip.SetTip(CopyButton, F("Kopieren ({0})", "Copy ({0})", Ui.Shortcut("C", shift: true)));
        RenameItem.InputGesture = new KeyGesture(Key.F2);
        SaveItem.InputGesture = Gesture(Key.S);
        OpenItem.InputGesture = Gesture(Key.O);
        LockNowItem.InputGesture = Gesture(Key.L);
        ZoomInItem.InputGesture = Gesture(Key.OemPlus);
        ZoomOutItem.InputGesture = Gesture(Key.OemMinus);
        ZoomResetItem.InputGesture = Gesture(Key.D0);
        CloseTabItem.InputGesture = Gesture(Key.W);
        SettingsItem.InputGesture = Gesture(Key.OemComma);
        CompactModeItem.InputGesture = new KeyGesture(Key.K, (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control) | KeyModifiers.Shift);

        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.EditorFocusRequested += FocusEditor;
        Editor.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.CaretIndexProperty)
            {
                _document?.SetCaret(Editor.CaretIndex);
            }
        };
        Editor.AddHandler(TextInputEvent, OnEditorTextInput, RoutingStrategies.Bubble, handledEventsToo: true);
        Editor.AddHandler(PointerReleasedEvent, OnEditorPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        Preview.Engine.HyperlinkCommand = new RelayCommand<object?>(OnPreviewLink);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        ApplyWordWrap();
        FormatBar.SizeChanged += (_, e) => FitFormatBar(e.NewSize.Width);
        Attach(viewModel.ActiveDocument);
        RefreshFavorite();
        AttachedToVisualTree += (_, _) => FocusEditor(); // at start: the text of the restored tab (or its password)
    }

    /// <summary>"Einstellungen …" and "Über ThixNote" of the more menu (in the compact view the menu at the left is not there).</summary>
    public event EventHandler? SettingsRequested;

    public event EventHandler? AboutRequested;

    /// <summary>"Freigeben": the path of the note or folder, and whether it is a folder (MainWindow opens the dialog).</summary>
    public event EventHandler<(string Path, bool IsFolder)>? ShareRequested;

    public NotesViewModel ViewModel { get; }

    /// <summary>The tabs; MainWindow shows them in its title bar, as Notepad does.</summary>
    public TabStrip Tabs { get; }

    /// <summary>The text area (tests, focus).</summary>
    public TextBox EditorBox => Editor;

    public ListBox Notes => NoteList;

    /// <summary>The search field above the list (Ctrl/Cmd+F).</summary>
    public TextBox SearchBox => ListSearch;

    /// <summary>"Notiz verlinken": the note chosen for the search typed (and the note that gets the link), or null (MainWindow shows NoteLinkDialog).</summary>
    public Func<string?, string?, Task<NoteLinkCandidate?>>? PickNoteLink { get; set; }

    /// <summary>The links under the text (tests).</summary>
    internal IReadOnlyList<Button> LinkButtons => LinksPanel.Children.OfType<Button>().ToList();

    /// <summary>
    /// "Notiz verlinken" (the button, or <c>[[</c> typed): the chosen note goes in at the caret as <c>[Title](note:ID)</c>; with <paramref name="replaceBefore"/> the
    /// characters before the caret (the <c>[[</c>) give way to it. Cancelled, the text stays as it is.
    /// </summary>
    public async Task LinkNoteAsync(int replaceBefore = 0)
    {
        var document = ViewModel.ActiveDocument;
        if (document is not { ShowTextEditor: true } || !ViewModel.CanLink || PickNoteLink is null || _isPickingLink)
        {
            return;
        }

        var caret = Math.Clamp(Editor.CaretIndex, 0, Editor.Text?.Length ?? 0);
        _isPickingLink = true;
        NoteLinkCandidate? choice;
        try
        {
            choice = await PickNoteLink(null, document.FilePath);
        }
        finally
        {
            _isPickingLink = false;
        }

        var text = Editor.Text ?? string.Empty;
        if (choice is null || !ReferenceEquals(document, ViewModel.ActiveDocument) || caret > text.Length)
        {
            Editor.Focus();
            return;
        }

        var start = Math.Max(0, caret - replaceBefore);
        var token = NoteLinks.TokenOf(choice.Id, choice.Title) + " ";
        Editor.Text = text[..start] + token + text[caret..];
        Editor.CaretIndex = start + token.Length;
        Editor.Focus();
    }

    /// <summary>
    /// Wide: the list beside the editor. Compact (the compact view or a narrow window, Notepad): the list over the editor.
    /// <paramref name="windowWidth"/> below 900 px also shortens the status bar.
    /// </summary>
    public void ApplyCompact(bool compact, double windowWidth)
    {
        ViewModel.IsCompact = compact;
        ViewModel.IsNarrow = windowWidth < MatNav.NarrowWindow;
        Grid.SetColumn(ListPane, compact ? 1 : 0);
        ListPane.HorizontalAlignment = compact ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        ListPane.Width = compact ? Math.Min(ListWidth, Math.Max(240, windowWidth - 48)) : ListWidth;
    }

    public void FocusEditor() => Dispatcher.UIThread.Post(() =>
    {
        if (ViewModel.ActiveDocument is { IsLocked: true })
        {
            UnlockBox.Focus();
        }
        else if (Editor.IsEffectivelyVisible)
        {
            Editor.Focus();
        }
    }, DispatcherPriority.Background);

    /// <summary>Strg+B / Strg+I and the bar: Markdown around the selection (only for a Markdown note in the editor).</summary>
    public void WrapSelection(string before, string after)
    {
        if (!CanFormat())
        {
            return;
        }

        var text = Editor.Text ?? string.Empty;
        var start = Math.Min(Editor.SelectionStart, Editor.SelectionEnd);
        var end = Math.Max(Editor.SelectionStart, Editor.SelectionEnd);
        Editor.Text = text[..start] + before + text[start..end] + after + text[end..];
        Editor.SelectionStart = start + before.Length;
        Editor.SelectionEnd = end + before.Length;
        Editor.Focus();
    }

    /// <summary>A prefix for the line of the caret ("# ", "- ", "> "); a heading replaces the heading the line had.</summary>
    public void PrefixLine(string prefix)
    {
        if (!CanFormat())
        {
            return;
        }

        var text = Editor.Text ?? string.Empty;
        var caret = Math.Min(Editor.CaretIndex, text.Length);
        var lineStart = caret == 0 ? 0 : text.LastIndexOf('\n', caret - 1) + 1;
        var existing = 0;
        if (prefix.StartsWith('#'))
        {
            while (lineStart + existing < text.Length && text[lineStart + existing] == '#')
            {
                existing++;
            }

            if (existing > 0 && lineStart + existing < text.Length && text[lineStart + existing] == ' ')
            {
                existing++;
            }
        }

        Editor.Text = text[..lineStart] + prefix + text[(lineStart + existing)..];
        Editor.CaretIndex = Math.Max(lineStart, caret - existing) + prefix.Length;
        Editor.Focus();
    }

    private static KeyGesture Gesture(Key key) => new(key, OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);

    private bool CanFormat() => ViewModel.ActiveDocument is { CanFormat: true } && Editor.IsEffectivelyVisible;

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(NotesViewModel.ActiveDocument):
                Attach(ViewModel.ActiveDocument);
                RefreshFavorite();
                FocusEditor();
                break;
            case nameof(NotesViewModel.IsActiveFavorite):
                RefreshFavorite();
                break;
            case nameof(NotesViewModel.WordWrap):
                ApplyWordWrap();
                break;
            case nameof(NotesViewModel.CanLink):
                RefreshLinks();
                FitFormatBar(FormatBar.Bounds.Width);
                break;
        }
    }

    private void Attach(DocumentViewModel? document)
    {
        if (_document is not null)
        {
            _document.PropertyChanged -= OnDocumentPropertyChanged;
        }

        _document = document;
        if (document is not null)
        {
            document.PropertyChanged += OnDocumentPropertyChanged;
            Dispatcher.UIThread.Post(() => document.SetCaret(Editor.CaretIndex), DispatcherPriority.Background);
        }

        RefreshLinks();
    }

    private void OnDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Locked: the password field; unlocked: the text.
        if (e.PropertyName == nameof(DocumentViewModel.IsLocked))
        {
            FocusEditor();
        }

        if (e.PropertyName is nameof(DocumentViewModel.Text) or nameof(DocumentViewModel.IsLocked))
        {
            RefreshLinks();
        }
    }

    /// <summary>The notes the open one links to, under the text (a library on a MatNote server): drawn anew only when the links changed.</summary>
    private void RefreshLinks()
    {
        var document = ViewModel.ActiveDocument;
        var links = ViewModel.CanLink && document is { IsLocked: false }
            ? NoteLinks.Find(document.Text).GroupBy(link => link.Id).Select(group => group.First()).ToList()
            : [];
        var signature = string.Join('\n', links.Select(link => $"{link.Id}\t{link.Title}"));
        LinksBar.IsVisible = links.Count > 0;
        if (signature == _shownLinks)
        {
            return;
        }

        _shownLinks = signature;
        LinksPanel.Children.Clear();
        if (links.Count == 0)
        {
            return;
        }

        var caption = new TextBlock { Text = T("Verlinkt:", "Linked:"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0), Theme = Ui.Theme("MatText.Muted") };
        LinksPanel.Children.Add(caption);
        foreach (var link in links)
        {
            var title = link.Title.Length > 0 ? link.Title : F("Notiz {0}", "Note {0}", link.Id);
            var button = new Button
            {
                Theme = Ui.Theme("MatButton.Ghost"),
                Content = new IconLabel { Icon = "file-text", Text = title },
                Padding = new Thickness(8, 3),
                Margin = new Thickness(0, 0, 4, 0),
                Tag = link.Id,
            };
            ToolTip.SetTip(button, F("„{0}“ öffnen", "Open “{0}”", title));
            Avalonia.Automation.AutomationProperties.SetName(button, F("Verlinkte Notiz {0} öffnen", "Open linked note {0}", title));
            var id = link.Id;
            button.Click += (_, _) => ViewModel.OpenLink(id);
            LinksPanel.Children.Add(button);
        }
    }

    /// <summary><c>[[</c> typed in a library on a MatNote server: "Notiz verlinken", the <c>[[</c> gives way to the link (MatNote's editor does the same).</summary>
    private void OnEditorTextInput(object? sender, TextInputEventArgs e)
    {
        if (e.Text != "[" || !ViewModel.CanLink)
        {
            return;
        }

        var text = Editor.Text ?? string.Empty;
        var caret = Math.Min(Editor.CaretIndex, text.Length);
        if (caret >= 2 && text[caret - 1] == '[' && text[caret - 2] == '[' && (caret < 3 || text[caret - 3] != '['))
        {
            Dispatcher.UIThread.Post(() => _ = LinkNoteAsync(replaceBefore: 2));
        }
    }

    /// <summary>Ctrl/Cmd+click on a link to a note in the text follows it.</summary>
    private void OnEditorPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (e.InitialPressMouseButton != MouseButton.Left || !e.KeyModifiers.HasFlag(command) || NoteLinks.At(Editor.Text, Editor.CaretIndex) is not { } link)
        {
            return;
        }

        e.Handled = true;
        ViewModel.OpenLink(link.Id);
    }

    /// <summary>A link clicked in the preview: a note (<c>note:42</c>) opens here or in the browser, a web address in the browser.</summary>
    private void OnPreviewLink(object? parameter)
    {
        var url = parameter?.ToString()?.Trim() ?? string.Empty;
        if (url.StartsWith("note:", StringComparison.OrdinalIgnoreCase)
            && long.TryParse(url.AsSpan(5), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id))
        {
            ViewModel.OpenLink(id);
        }
        else if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                 || url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            Ui.OpenExternal(url);
        }
    }

    private void RefreshFavorite()
    {
        var favorite = ViewModel.IsActiveFavorite;
        FavoriteIcon.IsFilled = favorite;
        FavoriteIcon.Use(MatIcon.ForegroundProperty, favorite ? "Mat.AccentText" : "Mat.TextMuted");
    }

    /// <summary>
    /// A narrow editor (the list and the menu beside it, a small window) keeps its bar on one line: first the preview button
    /// loses its word, then link and code, "Notiz verlinken" (<c>[[</c> still works), the lists and strike-through go – B, I and the headings always stay.
    /// </summary>
    private void FitFormatBar(double width)
    {
        var linkRoom = ViewModel.CanLink ? 34 : 0;
        PreviewLabel.IsTextVisible = EditLabel.IsTextVisible = width >= 700 + linkRoom;
        InsertGroup.IsVisible = InsertDivider.IsVisible = width >= 580 + linkRoom;
        NoteLinkButton.IsVisible = ViewModel.CanLink && width >= 540;
        ListsGroup.IsVisible = ListsDivider.IsVisible = width >= 480 + linkRoom;
        StrikeButton.IsVisible = width >= 430;
    }

    private void ApplyWordWrap() => Editor.TextWrapping = ViewModel.WordWrap ? TextWrapping.Wrap : TextWrapping.NoWrap;

    private static void OnDragOver(object? sender, DragEventArgs e)
        => e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;

    private void OnDrop(object? sender, DragEventArgs e)
    {
        var paths = e.DataTransfer.TryGetFiles()?.Select(item => item.TryGetLocalPath()).OfType<string>().ToList() ?? [];
        ViewModel.OpenFiles(paths);
    }

    private void OnSettingsClick(object? sender, RoutedEventArgs e) => SettingsRequested?.Invoke(this, EventArgs.Empty);
    private void OnAboutClick(object? sender, RoutedEventArgs e) => AboutRequested?.Invoke(this, EventArgs.Empty);

    private void OnShareNoteClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.ActiveDocument is { } document)
        {
            document.Save();
            ShareRequested?.Invoke(this, (document.FilePath, false));
        }
    }

    private void OnShareFolderClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.View is { Kind: ViewModels.NotesViewKind.Folder, FolderPath: { } folder })
        {
            ShareRequested?.Invoke(this, (folder, true));
        }
    }
    private void OnHeading1Click(object? sender, RoutedEventArgs e) => PrefixLine("# ");
    private void OnHeading2Click(object? sender, RoutedEventArgs e) => PrefixLine("## ");
    private void OnHeading3Click(object? sender, RoutedEventArgs e) => PrefixLine("### ");
    private void OnQuoteClick(object? sender, RoutedEventArgs e) => PrefixLine("> ");
    private void OnCodeBlockClick(object? sender, RoutedEventArgs e) => WrapSelection("```\n", "\n```");
    private void OnRuleClick(object? sender, RoutedEventArgs e) => WrapSelection("\n---\n", string.Empty);
    private void OnBoldClick(object? sender, RoutedEventArgs e) => WrapSelection("**", "**");
    private void OnItalicClick(object? sender, RoutedEventArgs e) => WrapSelection("*", "*");
    private void OnStrikeClick(object? sender, RoutedEventArgs e) => WrapSelection("~~", "~~");
    private void OnListClick(object? sender, RoutedEventArgs e) => PrefixLine("- ");
    private void OnNumberedClick(object? sender, RoutedEventArgs e) => PrefixLine("1. ");
    private void OnTaskClick(object? sender, RoutedEventArgs e) => PrefixLine("- [ ] ");
    private void OnLinkClick(object? sender, RoutedEventArgs e) => WrapSelection("[", "](https://)");
    private void OnNoteLinkClick(object? sender, RoutedEventArgs e) => _ = LinkNoteAsync();
    private void OnCodeClick(object? sender, RoutedEventArgs e) => WrapSelection("`", "`");
}
