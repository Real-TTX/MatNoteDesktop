using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixNote.Controls;
using ThixNote.Core.Business;
using ThixNote.Core.Models;

namespace ThixNote.Dialogs;

/// <summary>
/// "Freigeben" of one of the person's own notes or folders on a MatNote server (as the browser's tab Sharing): the people it is shared with (Lesen / Bearbeiten,
/// Beenden) and a new one by the exact sign-in name – MatNote never lists people –, the links (address to copy, password yes/no, last day, downloads, Beenden)
/// and a new link. Every rule is the server's (<see cref="ShareService"/>); its refusals show at their field.
/// </summary>
public sealed class ShareDialog : MatWindow
{
    private readonly ShareTarget _target;
    private readonly InfoBar _message = new() { Margin = new Thickness(0, 0, 0, 12) };
    private readonly StackPanel _people = new() { Spacing = 6 };
    private readonly StackPanel _links = new() { Spacing = 6 };
    private readonly TextBlock _noPeople = new() { Text = T("Noch mit niemandem geteilt.", "Not shared with anyone yet.") };
    private readonly TextBlock _noLinks = new() { Text = T("Noch kein Link.", "No link yet.") };
    private readonly TextBox _userName = new() { Watermark = T("Anmeldename", "Sign-in name") };
    private readonly ComboBox _permission = new() { ItemsSource = new[] { T("Lesen", "Read"), T("Bearbeiten", "Edit") }, SelectedIndex = 0, MinWidth = 140 };
    private readonly Button _sharePerson = new() { Content = new IconLabel { Icon = "user", Text = T("Freigeben", "Share") } };
    private readonly TextBox _label = new() { Watermark = T("z. B. Team", "e.g. Team") };
    private readonly TextBox _password = new() { PasswordChar = '●' };
    private readonly CalendarDatePicker _until = new() { Watermark = T("kein Ende", "no end"), HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly CheckBox _allowDownload = new() { Content = T("Herunterladen erlauben", "Allow download"), IsChecked = true };
    private readonly Button _createLink = new() { Content = new IconLabel { Icon = "link", Text = T("Link erstellen", "Create link") } };
    private bool _isBusy;

    private ShareDialog(ShareTarget target)
    {
        _target = target;
        Title = target.IsFolder ? F("Ordner „{0}“ freigeben", "Share folder “{0}”", target.Name) : F("„{0}“ freigeben", "Share “{0}”", target.Name);
        Width = 640;
        MaxHeight = 820;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.Use(BackgroundProperty, "Mat.Surface");
        _message.Hide();
        _noPeople.Theme = _noLinks.Theme = Ui.Theme("MatText.Muted");
        _sharePerson.Theme = Ui.Theme("MatButton.Primary");
        AutomationProperties.SetName(_userName, T("Anmeldename der Person", "Sign-in name of the person"));
        AutomationProperties.SetName(_permission, T("Was die Person darf", "What the person may do"));
        AutomationProperties.SetName(_label, T("Bezeichnung des Links", "Label of the link"));
        AutomationProperties.SetName(_password, T("Passwort des Links", "Password of the link"));
        AutomationProperties.SetName(_until, T("Letzter Tag", "Last day"));

        var heading = new TextBlock { Text = Title, FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var server = LibraryWords.Host(SettingsService.Get().Cloud.ServerUrl);
        var intro = new TextBlock
        {
            Text = target.IsFolder
                ? F("Wer den Ordner sieht, sieht auch seine Unterordner und Notizen. Eine Person nennst du mit ihrem Anmeldenamen auf {0}, genau so geschrieben – MatNote zeigt nie eine Liste von Personen.", "Whoever sees the folder also sees its subfolders and notes. Name a person by their sign-in name on {0}, spelled exactly – MatNote never shows a list of people.", server)
                : F("Eine Person nennst du mit ihrem Anmeldenamen auf {0}, genau so geschrieben – MatNote zeigt nie eine Liste von Personen.", "Name a person by their sign-in name on {0}, spelled exactly – MatNote never shows a list of people.", server),
            Theme = Ui.Theme("MatText.Muted"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 14),
        };

        // ---- people ----
        var userField = Field(T("Anmeldename", "Sign-in name"), ShareService.UserNameField, _userName);
        var permissionField = Field(T("Darf", "Permission"), null, _permission);
        var addPerson = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(0, 8, 0, 0) };
        addPerson.Children.Add(userField);
        permissionField.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(permissionField, 1);
        addPerson.Children.Add(permissionField);
        _sharePerson.VerticalAlignment = VerticalAlignment.Bottom;
        _sharePerson.Margin = new Thickness(8, 0, 0, 22);
        Grid.SetColumn(_sharePerson, 2);
        addPerson.Children.Add(_sharePerson);

        // ---- links ----
        var labelField = Field(T("Bezeichnung (nur für dich)", "Label (only for you)"), null, _label);
        var passwordField = Field(T("Passwort (optional)", "Password (optional)"), ShareService.PasswordField, _password);
        passwordField.Hint = T("Mindestens 4 Zeichen.", "At least 4 characters.");
        var untilField = Field(T("Letzter Tag (optional)", "Last day (optional)"), ShareService.UntilField, _until);
        var linkFields = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), Margin = new Thickness(0, 8, 0, 0) };
        linkFields.Children.Add(labelField);
        passwordField.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(passwordField, 1);
        linkFields.Children.Add(passwordField);
        untilField.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(untilField, 2);
        linkFields.Children.Add(untilField);
        var linkActions = new ActionBar { Children = { _createLink, _allowDownload } };

        var done = new Button { Content = new IconLabel { Icon = "check", Text = T("Fertig", "Done") }, IsCancel = true };
        done.Click += (_, _) => Close();

        var body = new StackPanel
        {
            Children =
            {
                _message,
                Section(T("Personen", "People")), _noPeople, _people, addPerson,
                Section("Links"), new TextBlock { Text = T("Wer den Link hat, liest ohne Konto mit – mit Passwort nur, wer es kennt.", "Whoever has the link can read without an account – with a password, only those who know it."), Theme = Ui.Theme("MatText.Muted"), TextWrapping = TextWrapping.Wrap },
                _noLinks, _links, linkFields, linkActions,
            },
        };
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"), Margin = new Thickness(24, 22) };
        layout.Children.Add(heading);
        Grid.SetRow(intro, 1);
        layout.Children.Add(intro);
        var scroll = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Grid.SetRow(scroll, 2);
        layout.Children.Add(scroll);
        var footer = new ActionBar { Margin = new Thickness(0, 16, 0, 0), Children = { done } };
        Grid.SetRow(footer, 3);
        layout.Children.Add(footer);
        Content = layout;

        _sharePerson.Click += async (_, _) => await SharePersonAsync();
        _createLink.Click += async (_, _) => await CreateLinkAsync();
        _userName.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
            {
                e.Handled = true;
                await SharePersonAsync();
            }
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
            }
        };
        Opened += async (_, _) =>
        {
            _userName.Focus();
            if (!IsSnapshot)
            {
                await LoadAsync();
            }
        };
    }

    internal TextBox UserNameBox => _userName;

    internal ComboBox PermissionChoice => _permission;

    internal TextBox PasswordBox => _password;

    internal TextBox LabelBox => _label;

    internal Button SharePersonButton => _sharePerson;

    internal Button CreateLinkButton => _createLink;

    internal StackPanel PeopleList => _people;

    internal StackPanel LinkList => _links;

    internal InfoBar Message => _message;

    private bool IsSnapshot { get; init; }

    /// <summary>Shows the dialog for one of the person's own notes or folders; it ends with "Fertig" (every change is on the server at once).</summary>
    public static async Task ShowAsync(Window owner, ShareTarget target)
    {
        var dialog = new ShareDialog(target);
        await dialog.ShowDialog(owner);
    }

    /// <summary>The snapshots and the UI tests: the dialog, not yet shown (tests show it, the snapshot fills it with fixed shares).</summary>
    internal static ShareDialog Create(ShareTarget target) => new(target);

    internal static ShareDialog ForSnapshot(ShareTarget target, IReadOnlyList<NoteShare> shares)
    {
        var dialog = new ShareDialog(target) { IsSnapshot = true };
        dialog.Fill(shares);
        return dialog;
    }

    internal async Task LoadAsync()
    {
        try
        {
            Fill(await ShareService.SharesOfAsync(_target));
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private void Fill(IReadOnlyList<NoteShare> shares)
    {
        _people.Children.Clear();
        _links.Children.Clear();
        foreach (var share in shares)
        {
            (share.IsLink ? _links : _people).Children.Add(share.IsLink ? LinkRow(share) : PersonRow(share));
        }

        _noPeople.IsVisible = _people.Children.Count == 0;
        _noLinks.IsVisible = _links.Children.Count == 0;
    }

    private Control PersonRow(NoteShare share)
    {
        var permission = new ComboBox { ItemsSource = new[] { T("Lesen", "Read"), T("Bearbeiten", "Edit") }, SelectedIndex = share.CanEdit ? 1 : 0, MinWidth = 140, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(permission, F("Was {0} darf", "What {0} may do", share.Who));
        permission.SelectionChanged += async (_, _) =>
        {
            if ((permission.SelectedIndex == 1) != share.CanEdit)
            {
                await RunAsync(async () =>
                {
                    await ShareService.ChangePermissionAsync(share, permission.SelectedIndex == 1);
                    Fill(await ShareService.SharesOfAsync(_target));
                });
            }
        };
        return Row("user", share.Who, share.Until is { } until ? F("bis {0}", "until {0}", Day(until)) : null, null, permission, StopButton(share));
    }

    private Control LinkRow(NoteShare share)
    {
        var details = new List<string> { share.HasPassword ? T("mit Passwort", "with password") : T("ohne Passwort", "without password"), share.AllowDownload ? T("Herunterladen erlaubt", "download allowed") : T("kein Herunterladen", "no download") };
        if (share.Until is { } until)
        {
            details.Add(F("bis {0}", "until {0}", Day(until)));
        }

        if (share.Views > 0)
        {
            details.Add(share.Views == 1 ? T("1 Aufruf", "1 view") : F("{0} Aufrufe", "{0} views", share.Views));
        }

        var copy = new Button { Theme = Ui.Theme("MatButton.Icon"), Content = new MatIcon { Icon = "copy", Size = 16 }, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(copy, T("Link kopieren", "Copy link"));
        AutomationProperties.SetName(copy, F("{0} kopieren", "Copy {0}", share.Who));
        copy.Click += (_, _) =>
        {
            if (share.Url is { } url)
            {
                Ui.CopyToClipboard(this, url);
                _message.Show(T("Link kopiert.", "Link copied."), InfoSeverity.Success);
            }
        };
        return Row("link", share.Who, string.Join(" · ", details), share.Url, copy, StopButton(share));
    }

    private static Control Row(string icon, string title, string? meta, string? url, params Control[] actions)
    {
        var texts = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        if (meta is not null)
        {
            texts.Children.Add(new TextBlock { Text = meta, Theme = Ui.Theme("MatText.Muted"), FontSize = MatTokens.Type.FsSm, TextTrimming = TextTrimming.CharacterEllipsis });
        }

        if (url is not null)
        {
            texts.Children.Add(new SelectableTextBlock { Text = url, FontSize = MatTokens.Type.FsSm, TextWrapping = TextWrapping.Wrap });
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        foreach (var action in actions)
        {
            buttons.Children.Add(action);
        }

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        grid.Children.Add(new MatIcon { Icon = icon, Size = 16, Margin = new Thickness(0, meta is null ? 0 : 2, 10, 0), VerticalAlignment = meta is null ? VerticalAlignment.Center : VerticalAlignment.Top });
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);
        Grid.SetColumn(buttons, 2);
        grid.Children.Add(buttons);
        var row = new Border { Child = grid, Padding = new Thickness(10, 8), CornerRadius = new CornerRadius(MatTokens.Size.Radius), BorderThickness = new Thickness(1) };
        row.Use(Border.BorderBrushProperty, "Mat.Border");
        AutomationProperties.SetName(row, title);
        return row;
    }

    private Button StopButton(NoteShare share)
    {
        var stop = new Button { Theme = Ui.Theme("MatButton.Icon"), Content = new MatIcon { Icon = "x", Size = 16 }, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(stop, T("Beenden", "Stop"));
        AutomationProperties.SetName(stop, F("Freigabe für {0} beenden", "Stop sharing with {0}", share.Who));
        stop.Click += async (_, _) =>
        {
            if (share.IsLink && !await ConfirmDialog.AskAsync(this, T("Link beenden?", "Stop the link?"), T("Der Link funktioniert danach nicht mehr – auch nicht für die, denen du ihn gegeben hast.", "The link stops working – also for those you gave it to."), T("Beenden", "Stop"), isDestructive: true))
            {
                return;
            }

            await RunAsync(async () =>
            {
                await ShareService.StopAsync(share);
                Fill(await ShareService.SharesOfAsync(_target));
            });
        };
        return stop;
    }

    private async Task SharePersonAsync()
    {
        await RunAsync(async () =>
        {
            var share = await ShareService.ShareWithPersonAsync(_target, _userName.Text ?? string.Empty, _permission.SelectedIndex == 1);
            _userName.Text = string.Empty;
            Fill(await ShareService.SharesOfAsync(_target));
            _message.Show(F("Mit {0} geteilt.", "Shared with {0}.", share.Who), InfoSeverity.Success);
            _userName.Focus();
        });
    }

    private async Task CreateLinkAsync()
    {
        await RunAsync(async () =>
        {
            var until = _until.SelectedDate is { } date ? DateOnly.FromDateTime(date) : (DateOnly?)null;
            var share = await ShareService.CreateLinkAsync(_target, new LinkOptions(_password.Text, until, _allowDownload.IsChecked == true, _label.Text));
            _label.Text = _password.Text = string.Empty;
            _until.SelectedDate = null;
            Fill(await ShareService.SharesOfAsync(_target));
            if (share.Url is { } url)
            {
                Ui.CopyToClipboard(this, url);
            }

            _message.Show(T("Link erstellt und kopiert.", "Link created and copied."), InfoSeverity.Success);
        });
    }

    /// <summary>One call to the server at a time; its refusal at its field (or above).</summary>
    private async Task RunAsync(Func<Task> call)
    {
        if (_isBusy)
        {
            return;
        }

        _isBusy = true;
        _message.Hide();
        FormErrors.ShowError(this, null, string.Empty);
        _sharePerson.IsEnabled = _createLink.IsEnabled = false;
        try
        {
            await call();
        }
        catch (BusinessException exception)
        {
            if (!FormErrors.ShowError(this, exception.Field, exception.Message))
            {
                _message.Show(exception.Message, InfoSeverity.Error);
            }
        }
        finally
        {
            _isBusy = false;
            _sharePerson.IsEnabled = _createLink.IsEnabled = true;
        }
    }

    private static MatFormField Field(string label, string? field, Control input)
    {
        var form = new MatFormField { Label = label, Content = input };
        if (field is not null)
        {
            FormErrors.SetField(form, field);
        }

        return form;
    }

    private static TextBlock Section(string text) => new() { Text = text, Theme = Ui.Theme("MatText.SectionTitle"), Margin = new Thickness(0, 14, 0, 6) };

    private static string Day(DateOnly day) => day.ToString("d", CultureInfo.CurrentCulture);
}
