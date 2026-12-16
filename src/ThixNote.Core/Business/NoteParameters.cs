using System.Text.RegularExpressions;

namespace ThixNote.Core.Business;

/// <summary>A place of a note that is filled in when it is copied: <c>{{name}}</c> or <c>{{name|default}}</c>.</summary>
public sealed record NoteParameter(string Name, string Default);

/// <summary>
/// Parameters of a note as MatNote has them (its Parameters and params.js, docs/MATNOTE-CLIENT.md 5c.4): <c>{{name}}</c> or <c>{{name|default}}</c> in the
/// text – a prompt with a place for the text it works on. "Kopieren" asks for the values (one field each; what was typed last time is offered again) and
/// writes them in place of the placeholders; one left empty keeps its default, or stays as it is. A text without placeholders is not touched.
/// The values are remembered on this computer (the last 40 names), never logged.
/// </summary>
public static partial class NoteParameters
{
    /// <summary>How many names are remembered, as MatNote's page does.</summary>
    public const int RememberedNames = 40;

    [GeneratedRegex(@"\{\{\s*([^{}|]{1,40}?)\s*(?:\|([^{}]*))?\}\}")]
    private static partial Regex Placeholder();

    /// <summary>The parameters of a text, in the order they appear, each name once (its first default).</summary>
    public static IReadOnlyList<NoteParameter> Find(string? text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains("{{", StringComparison.Ordinal))
        {
            return [];
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<NoteParameter>();
        foreach (Match m in Placeholder().Matches(text))
        {
            if (seen.Add(m.Groups[1].Value))
            {
                result.Add(new NoteParameter(m.Groups[1].Value, m.Groups[2].Success ? m.Groups[2].Value : string.Empty));
            }
        }

        return result;
    }

    /// <summary>The text with the values in place of the placeholders; a name without a value keeps its default, or stays as it is.</summary>
    public static string Fill(string text, IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (string.IsNullOrEmpty(text) || !text.Contains("{{", StringComparison.Ordinal))
        {
            return text;
        }

        return Placeholder().Replace(text, m => values.TryGetValue(m.Groups[1].Value, out var value) && value.Length > 0
            ? value
            : m.Groups[2].Success ? m.Groups[2].Value : m.Value);
    }

    /// <summary>What is offered in the field of a parameter: the value typed last time, else its default.</summary>
    public static string Suggestion(NoteParameter parameter)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        return SettingsService.Get().ParameterValues.TryGetValue(parameter.Name, out var last) ? last : parameter.Default;
    }

    /// <summary>Remembers the values typed (the newest last; beyond <see cref="RememberedNames"/> names the oldest go).</summary>
    public static void Remember(IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
        {
            return;
        }

        SettingsService.Remember(settings =>
        {
            var all = settings.ParameterValues.Where(p => !values.ContainsKey(p.Key)).ToList();
            all.AddRange(values);
            return settings with { ParameterValues = all.Skip(Math.Max(0, all.Count - RememberedNames)).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal) };
        });
    }
}
