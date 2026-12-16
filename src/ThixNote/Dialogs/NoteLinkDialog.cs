using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixNote.Controls;
using ThixNote.Core.Business;

namespace ThixNote.Dialogs;

/// <summary>
/// "Notiz verlinken" (the button above the editor, or <c>[[</c> typed in the text): a search over the notes of the library on the MatNote server, the choice
/// goes into the text as <c>[Title](note:ID)</c>, as MatNote's editor writes it. Enter takes the marked note, the arrows move, Esc cancels.
/// A note of another type is listed too (it opens in the browser).
/// </summary>
public sealed class NoteLinkDialog : MatWindow
{
    private readonly string? _exceptPath;
    private readonly TextBox _search = new() { Watermark = T("Titel suchen", "Search titles") };
    private readonly ListBox _list = new() { MaxHeight = 320, MinHeight = 120 };
    private readonly TextBlock _none = new() { Text = T("Keine Notiz gefunden.", "No note found."), Margin = new Thickness(4, 10) };
    private NoteLinkCandidate? _result;

    private NoteLinkDialog(string? query, string? exceptPath)
    {
        _exceptPath = exceptPath;
        Title = T("Notiz verlinken", "Link to a note");
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.Use(BackgroundProperty, "Mat.Surface");
        _search.Theme = Ui.Theme("MatSearchBox");
        _list.Theme = Ui.Theme("MatList");
        _none.Theme = Ui.Theme("MatText.Muted");
        AutomationProperties.SetName(_search, T("Notiz suchen", "Search for a note"));
        AutomationProperties.SetName(_list, T("Notizen", "Notes"));

        var heading = new TextBlock { Text = Title, FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
        var intro = new TextBlock
        {
            Text = T("Der Link führt zur Notiz – in ThixNote und im Browser. Eine Notiz, die noch nicht abgeglichen ist, lässt sich noch nicht verlinken.", "The link leads to the note – in ThixNote and in the browser. A note that isn’t synced yet can’t be linked yet."),
            Theme = Ui.Theme("MatText.Muted"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
        };

        var take = new Button { Content = new IconLabel { Icon = "check", Text = T("Verlinken", "Link") }, IsDefault = true, Theme = Ui.Theme("MatButton.Primary") };
        take.Click += (_, _) => Take();
        var cancel = new Button { Content = new IconLabel { Icon = "x", Text = T("Abbrechen", "Cancel") }, IsCancel = true };
        cancel.Click += (_, _) => Close();
        _list.DoubleTapped += (_, _) => Take();

        Content = new StackPanel
        {
            Margin = new Thickness(24, 22),
            Children =
            {
                heading, intro, _search,
                new Panel { Margin = new Thickness(0, 8, 0, 18), Children = { _list, _none } },
                new ActionBar { Children = { take, cancel } },
            },
        };

        _search.Text = query ?? string.Empty;
        _search.TextChanged += (_, _) => Fill();
        _search.AddHandler(KeyDownEvent, OnSearchKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Opened += (_, _) =>
        {
            _search.Focus();
            _search.CaretIndex = _search.Text?.Length ?? 0;
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
            }
        };
        Fill();
    }

    /// <summary>The list shown (tests).</summary>
    internal IReadOnlyList<NoteLinkCandidate> Shown => _list.Items.OfType<ListBoxItem>().Select(item => (NoteLinkCandidate)item.Tag!).ToList();

    internal TextBox SearchBox => _search;

    /// <summary>The note chosen, or null (cancelled).</summary>
    public static async Task<NoteLinkCandidate?> PickAsync(Window owner, string? query, string? exceptPath)
    {
        var dialog = Create(query, exceptPath);
        await dialog.ShowDialog(owner);
        return dialog._result;
    }

    internal static NoteLinkDialog Create(string? query, string? exceptPath) => new(query, exceptPath);

    /// <summary>Takes the marked note (tests: Enter).</summary>
    internal void Take()
    {
        if (_list.SelectedItem is ListBoxItem { Tag: NoteLinkCandidate candidate })
        {
            _result = candidate;
            Close();
        }
    }

    internal NoteLinkCandidate? Result => _result;

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        var count = _list.ItemCount;
        if (count == 0)
        {
            return;
        }

        if (e.Key == Key.Down)
        {
            _list.SelectedIndex = Math.Min(count - 1, _list.SelectedIndex + 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            _list.SelectedIndex = Math.Max(0, _list.SelectedIndex - 1);
            e.Handled = true;
        }
    }

    private void Fill()
    {
        var candidates = NoteLinks.Candidates(_search.Text, _exceptPath, limit: 30);
        _list.Items.Clear();
        foreach (var candidate in candidates)
        {
            _list.Items.Add(Row(candidate));
        }

        _list.SelectedIndex = candidates.Count > 0 ? 0 : -1;
        _none.IsVisible = candidates.Count == 0;
    }

    private static ListBoxItem Row(NoteLinkCandidate candidate)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var icon = new MatIcon { Icon = candidate.OpensInBrowser ? "globe" : "file-text", Size = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        icon.Use(MatIcon.ForegroundProperty, "Mat.TextMuted");
        grid.Children.Add(icon);
        var texts = new StackPanel { Spacing = 1 };
        texts.Children.Add(new TextBlock { Text = candidate.Title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        var where = candidate.OpensInBrowser ? NoteLinks.TypeText(candidate.Type ?? string.Empty) + T(" · im Browser", " · in the browser") : candidate.Folder;
        if (where.Length > 0)
        {
            texts.Children.Add(new TextBlock { Text = where, Theme = Ui.Theme("MatText.Muted"), FontSize = MatTokens.Type.FsSm, TextTrimming = TextTrimming.CharacterEllipsis });
        }

        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);
        var item = new ListBoxItem { Content = grid, Tag = candidate, Padding = new Thickness(8, 6) };
        AutomationProperties.SetName(item, candidate.Title);
        return item;
    }
}
