using ThixNote.Core.Business;
using ThixNote.Core.Infrastructure;

namespace ThixNote.Tests;

/// <summary>
/// Links between notes and parameters as MatNote has them (docs/MATNOTE-CLIENT.md 5c.4), without a server: <c>[Title](note:ID)</c> found and put into the text
/// where MatNote's export puts them, <c>{{name|default}}</c> found, filled and remembered.
/// </summary>
public sealed class NoteLinksTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public void Links_are_found_where_they_are_and_written_as_MatNote_writes_them()
    {
        const string text = "Siehe [Stil](note:12) und [](note:7), nicht [x](note:abc) oder [Web](https://example.com).";
        var links = NoteLinks.Find(text);
        Assert.Equal([(12L, "Stil"), (7L, "")], links.Select(l => (l.Id, l.Title)));
        Assert.Equal("[Stil](note:12)", text.Substring(links[0].Start, links[0].Length));
        Assert.Equal(12, NoteLinks.At(text, links[0].Start + 3)!.Id);
        Assert.Null(NoteLinks.At(text, 2));
        Assert.Empty(NoteLinks.Find("kein Link"));

        Assert.Equal("[Rolle Coach](note:5)", NoteLinks.TokenOf(5, " Rolle [Coach] "));
    }

    [Fact]
    public void Linked_notes_come_after_their_paragraph_once_each_never_the_note_itself_and_three_levels_deep()
    {
        var notes = new Dictionary<long, LinkedText>
        {
            [1] = new("Prompt", "Nimm [Rolle](note:2).", false),
            [2] = new("Rolle", "Du bist streng. [Stil](note:3) [Prompt](note:1)", false),
            [3] = new("Stil", "Kurz. [Ton](note:4)", false),
            [4] = new("Ton", "Freundlich. [Tiefer](note:5)", false),
            [5] = new("Tiefer", "zu tief", false),
            [6] = new("Liste", "eins\nzwei", true),
        };
        LinkedText? Read(long id) => notes.GetValueOrDefault(id);

        var text = "# Aufgabe\n\nPrüfe den Code mit [Rolle](note:2)\nund [Rolle](note:2) noch einmal.\n\nDanach [Weg](note:99).\n\n```\n[Rolle](note:2)\n```";
        var expanded = NoteLinks.Expand(text, isPlainText: false, Read, selfId: 1);
        Assert.Equal(
            "# Aufgabe\n\nPrüfe den Code mit [Rolle](note:2)\nund [Rolle](note:2) noch einmal.\n" +
            "\n---\n\n# Rolle\n\nDu bist streng. [Stil](note:3) [Prompt](note:1)\n" +
            "\n---\n\n## Stil\n\nKurz. [Ton](note:4)\n" +
            "\n---\n\n### Ton\n\nFreundlich. [Tiefer](note:5)\n\n---" +
            "\n\n---" +
            "\n\n---\n" +
            "\nDanach [Weg](note:99).\n\n```\n[Rolle](note:2)\n```",
            expanded);

        // a plain text: the linked note right after the line
        var plain = NoteLinks.Expand("a [Liste](note:6)\nb", isPlainText: true, Read);
        Assert.Equal("a [Liste](note:6)\n\n— Liste —\neins\nzwei\n— —\nb", plain);

        // nothing to do
        Assert.Equal("ohne", NoteLinks.Expand("ohne", false, Read));
    }

    [Fact]
    public void Parameters_are_found_once_each_and_filled_in_with_their_defaults()
    {
        const string text = "Übersetze {{text}} nach {{ sprache | Englisch }}. Ton: {{ton|}}; {{text}} {{zu lang zu lang zu lang zu lang zu lang zu lang}}";
        var parameters = NoteParameters.Find(text);
        Assert.Equal([("text", ""), ("sprache", " Englisch "), ("ton", "")], parameters.Select(p => (p.Name, p.Default)));

        var filled = NoteParameters.Fill(text, new Dictionary<string, string> { ["text"] = "Hallo", ["ton"] = "" });
        Assert.Equal("Übersetze Hallo nach  Englisch . Ton: ; Hallo {{zu lang zu lang zu lang zu lang zu lang zu lang}}", filled);
        Assert.Empty(NoteParameters.Find("ohne {Platzhalter}"));
    }

    [Fact]
    public void The_values_typed_last_are_offered_again_and_only_the_last_forty_names_are_kept()
    {
        var sprache = new NoteParameter("sprache", "Englisch");
        Assert.Equal("Englisch", NoteParameters.Suggestion(sprache));
        NoteParameters.Remember(new Dictionary<string, string> { ["sprache"] = "Französisch" });
        Assert.Equal("Französisch", NoteParameters.Suggestion(sprache));

        for (var i = 0; i < 45; i++)
        {
            NoteParameters.Remember(new Dictionary<string, string> { [$"name{i}"] = i.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        }

        SettingsStore.Reset();
        var kept = SettingsService.Get().ParameterValues;
        Assert.Equal(NoteParameters.RememberedNames, kept.Count);
        Assert.False(kept.ContainsKey("sprache"));
        Assert.Equal("44", kept["name44"]);
    }
}
