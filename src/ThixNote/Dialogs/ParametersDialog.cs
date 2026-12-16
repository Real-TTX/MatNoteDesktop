using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using MatDesktop;
using ThixNote.Controls;
using ThixNote.Core.Business;

namespace ThixNote.Dialogs;

/// <summary>
/// "Werte einsetzen" before a note with parameters (<c>{{name}}</c>, <c>{{name|default}}</c>) is copied, as MatNote's page asks: one field per name, filled with
/// the value typed last time or the default – two lines, as MatNote's textarea, Enter is a new line. "Kopieren" (Ctrl/Cmd+Enter) takes them (and remembers
/// them), Esc cancels – nothing is copied then.
/// </summary>
public sealed class ParametersDialog : MatWindow
{
    private readonly List<(NoteParameter Parameter, TextBox Box)> _fields = [];
    private IReadOnlyDictionary<string, string>? _result;

    private ParametersDialog(IReadOnlyList<NoteParameter> parameters)
    {
        Title = T("Werte einsetzen", "Fill in values");
        Width = 460;
        MaxHeight = 720;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.Use(BackgroundProperty, "Mat.Surface");

        var heading = new TextBlock { Text = Title, FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
        var intro = new TextBlock
        {
            Text = T("Die Notiz hat Platzhalter. Was du hier einträgst, steht in der Kopie an ihrer Stelle; ein leeres Feld nimmt die Vorgabe oder lässt den Platzhalter stehen.", "The note has placeholders. What you enter here takes their place in the copy; an empty field takes the default or leaves the placeholder."),
            Theme = Ui.Theme("MatText.Muted"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
        };

        var fields = new StackPanel { Spacing = 2 };
        foreach (var parameter in parameters)
        {
            var box = new TextBox { Text = NoteParameters.Suggestion(parameter), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 52, MaxHeight = 160 };
            if (parameter.Default.Length > 0)
            {
                box.Watermark = parameter.Default;
            }

            AutomationProperties.SetName(box, parameter.Name);
            _fields.Add((parameter, box));
            fields.Children.Add(new MatFormField { Label = parameter.Name, Content = box });
        }

        var copy = new Button { Content = new IconLabel { Icon = "copy", Text = T("Kopieren", "Copy") }, Theme = Ui.Theme("MatButton.Primary") };
        ToolTip.SetTip(copy, F("Kopieren ({0}+Enter)", "Copy ({0}+Enter)", Ui.CommandKey));
        copy.Click += (_, _) => Take();
        var cancel = new Button { Content = new IconLabel { Icon = "x", Text = T("Abbrechen", "Cancel") }, IsCancel = true };
        cancel.Click += (_, _) => Close();

        var scroll = new ScrollViewer { Content = fields, MaxHeight = 480, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Content = new StackPanel
        {
            Margin = new Thickness(24, 22),
            Children = { heading, intro, scroll, new ActionBar { Margin = new Thickness(0, 14, 0, 0), Children = { copy, cancel } } },
        };
        Opened += (_, _) =>
        {
            if (_fields.Count > 0)
            {
                _fields[0].Box.Focus();
                _fields[0].Box.SelectAll();
            }
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
            else if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(command))
            {
                e.Handled = true;
                Take();
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    /// <summary>The fields (tests).</summary>
    internal IReadOnlyList<TextBox> Boxes => _fields.Select(f => f.Box).ToList();

    internal IReadOnlyDictionary<string, string>? Result => _result;

    /// <summary>The values typed, by name, or null (cancelled).</summary>
    public static async Task<IReadOnlyDictionary<string, string>?> AskAsync(Window owner, IReadOnlyList<NoteParameter> parameters)
    {
        var dialog = Create(parameters);
        await dialog.ShowDialog(owner);
        return dialog._result;
    }

    internal static ParametersDialog Create(IReadOnlyList<NoteParameter> parameters) => new(parameters);

    internal void Take()
    {
        var values = _fields.ToDictionary(f => f.Parameter.Name, f => f.Box.Text ?? string.Empty, StringComparer.Ordinal);
        NoteParameters.Remember(values.Where(v => v.Value.Length > 0).ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal));
        _result = values;
        Close();
    }
}
