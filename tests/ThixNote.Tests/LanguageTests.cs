using System.Text.RegularExpressions;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MatDesktop;
using ThixNote.Core.Business;
using ThixNote.Core.Infrastructure;
using ThixNote.Pages;

namespace ThixNote.Tests;

/// <summary>The tests that switch the language of the process run alone: every other test reads the German texts.</summary>
[CollectionDefinition(nameof(LanguageCollection), DisableParallelization = true)]
public sealed class LanguageCollection;

/// <summary>
/// ThixNote in English (MatDesign docs/LANGUAGES.md, section 6): every window the snapshot draws – the setup, the notes, the preview, a locked note, the compact
/// view, every tab of the settings with three libraries, Geteilt, the links, About, every dialog and the toast – shows no German text: no ä, ö, ü or ß and none of
/// the German words of <see cref="GermanWord"/>. The texts read are what a person reads or hears: the text of a text block, the content and header of a control,
/// a watermark, a tooltip, the name for a screen reader, the title, description, label and hint of MatDesktop's rows and fields. The person's things are data:
/// the settings (library names, folders), the names of the files in the notes folder, and the fixed people and servers of the snapshot (<see cref="Allowed"/>).
/// </summary>
[Collection(nameof(LanguageCollection))]
public sealed partial class LanguageTests : IDisposable
{
    /// <summary>
    /// Texts that are German on purpose: the name of a language in itself, and parts of the snapshot that are the data of other people (the notes Bea and Carl share
    /// with Anna, the folders of Anna's computer).
    /// </summary>
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal) { "Deutsch" };

    private readonly TestData _data;

    public LanguageTests()
    {
        App.ApplyLanguage("en");
        _data = new TestData();
    }

    public void Dispose()
    {
        Snapshot.InspectForTests = null;
        App.ApplyLanguage("de");
        _data.Dispose();
    }

    [GeneratedRegex(@"[äöüÄÖÜß]|\b(?:und|oder|nicht|kein|keine|keinen|mit|ohne|für|bei|auf|von|vom|zum|zur|der|die|das|den|dem|des|ist|sind|wird|werden|alle|Alle|Notiz|Notizen|Notizordner|Bibliothek|Verbindungen|Verbinden|Trennen|Anmelden|Abmelden|Einstellungen|Speichern|Zurück|Abbrechen|Kennwort|Passwort|Geteilt|Freigeben|Freigabe|Ordner|Datei|Dateien|Neu|Strg|Umschalt|Uhr|Suchen|Vorschau|Kopieren|Schließen|Öffnen|Erweitert|Allgemein|Erscheinungsbild|Sprache|Lesen|Bearbeiten|Beenden|Favoriten|Verlinkt)\b")]
    private static partial Regex GermanWord();

    [AvaloniaFact]
    public void Every_window_of_the_snapshot_speaks_english()
    {
        // something kept once per process may have been made in German by an earlier test: English again right before looking
        App.ApplyLanguage("en");
        Assert.False(MatLanguage.IsGerman);
        var found = new SortedSet<string>(StringComparer.Ordinal);
        var windows = 0;
        Snapshot.InspectForTests = (topLevel, name) =>
        {
            windows++;
            var data = DataNow();
            foreach (var text in TextsOf(topLevel))
            {
                var rest = data.Aggregate(text, (left, item) => left.Replace(item, "", StringComparison.Ordinal));
                if (!Allowed.Contains(text) && GermanWord().IsMatch(rest))
                {
                    found.Add($"{Path.GetFileNameWithoutExtension(name)}: {text}");
                }
            }
        };

        var report = Snapshot.Render(Path.Combine(_data.Folder, "shots-en"));
        Assert.Equal(Snapshot.FileNames.Count, report.Written.Count + report.Skipped.Count);
        Assert.True(windows >= Snapshot.FileNames.Count / 2, $"only {windows} windows were looked at");
        Assert.True(found.Count == 0, "German texts in the English program:\n" + string.Join("\n", found));
    }

    [AvaloniaFact]
    public void The_setting_row_offers_the_system_deutsch_and_english_in_english()
    {
        App.ApplyLanguage("en");
        var page = new SettingsPage();
        var row = page.FindControl<MatLanguageRow>("LanguageRow")!;
        Assert.Equal(["Deutsch", "English"], row.Choice.Items.OfType<MatLanguageChoice>().Skip(1).Select(choice => choice.Label));
        Assert.StartsWith("Like the system", row.Choice.Items.OfType<MatLanguageChoice>().First().Label, StringComparison.Ordinal);
    }

    /// <summary>The person's things as they are now (the snapshot changes them from picture to picture): the settings' texts and the names in the notes folder, longest first.</summary>
    private static List<string> DataNow()
    {
        var data = new HashSet<string>(StringComparer.Ordinal);
        Collect(SettingsService.Get(), data, 0, new HashSet<object>(ReferenceEqualityComparer.Instance));
        foreach (var library in LibraryService.All())
        {
            data.Add(library.Name);
            data.Add(library.NotesFolder);
        }

        var folder = SettingsService.NotesFolder;
        if (Directory.Exists(folder))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories))
            {
                data.Add(Path.GetFileNameWithoutExtension(entry));
                data.Add(Path.GetFileName(entry));
            }
        }

        // names of people in the snapshot's notes (the proposal for Müller): data, in any language
        data.UnionWith(["Müller"]);
        data.RemoveWhere(text => text.Length < 4);
        return [.. data.OrderByDescending(text => text.Length)];
    }

    private static void Collect(object? item, HashSet<string> texts, int depth, HashSet<object> seen)
    {
        if (item is null || depth > 6)
        {
            return;
        }

        if (item is string text)
        {
            texts.Add(text);
            return;
        }

        if (item.GetType().IsValueType || !seen.Add(item))
        {
            return;
        }

        if (item is System.Collections.IEnumerable list)
        {
            foreach (var each in list)
            {
                Collect(each, texts, depth + 1, seen);
            }

            return;
        }

        foreach (var property in item.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length == 0 && !property.PropertyType.IsValueType)
            {
                Collect(property.GetValue(item), texts, depth + 1, seen);
            }
        }
    }

    /// <summary>What a person reads or hears in a window, as it is drawn now.</summary>
    private static IEnumerable<string> TextsOf(TopLevel window)
    {
        var controls = window.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible)
            .Concat(window.GetLogicalDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible))
            .Append(window)
            .Distinct();
        foreach (var control in controls)
        {
            foreach (var text in TextsOf(control))
            {
                if (!string.IsNullOrWhiteSpace(text))
                {
                    yield return text.Trim();
                }
            }
        }
    }

    private static IEnumerable<string?> TextsOf(Control control)
    {
        yield return AutomationProperties.GetName(control);
        yield return ToolTip.GetTip(control) as string;
        switch (control)
        {
            case Window window:
                yield return window.Title;
                break;
            case TextBlock block:
                yield return block.Text;
                break;
            case TextBox box:
                yield return box.Watermark;
                break;
            case MatSettingRow row:
                yield return row.Title;
                yield return row.Description;
                break;
            case MatFormField field:
                yield return field.Label;
                yield return field.Hint;
                break;
            case Avalonia.Controls.Primitives.HeaderedContentControl headered:
                yield return headered.Header as string;
                yield return headered.Content as string;
                break;
            case ContentControl content:
                yield return content.Content as string;
                break;
        }
    }
}
