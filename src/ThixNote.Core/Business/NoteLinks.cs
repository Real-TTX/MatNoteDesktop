using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ThixNote.Core.Models;

namespace ThixNote.Core.Business;

/// <summary>A link to a note in a text: <c>[Title](note:42)</c> at <see cref="Start"/>, <see cref="Length"/> characters long.</summary>
public sealed record NoteLink(long Id, string Title, int Start, int Length);

/// <summary>Where a link leads: a note file of the open library (<see cref="LocalPath"/>), MatNote's page of the note (<see cref="BrowserUrl"/>), or nowhere.</summary>
public sealed record NoteLinkTarget(long Id, string? LocalPath, string? BrowserUrl)
{
    public bool IsMissing => LocalPath is null && BrowserUrl is null;
}

/// <summary>A note a link can lead to (the list of "Notiz verlinken"): a note file here, or a note of another type that opens in the browser.</summary>
public sealed record NoteLinkCandidate(long Id, string Title, string Folder, string? LocalPath, string? Type)
{
    public bool OpensInBrowser => LocalPath is null;
}

/// <summary>A note of another type in a library on a MatNote server (rich text, Word, Excel, PDF, a file): listed, opened in the browser (D2).</summary>
public sealed record OtherNote(long Id, string Title, string Type, string Folder, DateTime ModifiedUtc, string BrowserUrl)
{
    /// <summary>"Rich Text", "Word-Dokument" …: what the list says under the title.</summary>
    public string TypeText => NoteLinks.TypeText(Type);
}

/// <summary>The text of a linked note as <see cref="NoteLinks.Expand"/> takes it in.</summary>
public sealed record LinkedText(string Title, string Text, bool IsPlainText);

/// <summary>
/// Links between notes as MatNote writes them (docs/MATNOTE-CLIENT.md 5c.4, MatNote's MarkdownService): <c>[Title](note:42)</c>, the id MatNote's. In a library
/// on a MatNote server a link opens the note: its file here when this computer has it, else MatNote's page in the browser (a note of another type, one
/// somebody shares). <see cref="Expand"/> puts the linked notes into the text where MatNote's export puts them ("Verlinkte Notizen einblenden", the copy):
/// after the paragraph (the line of a plain text) as a titled section, each note once, never the note itself, at most three levels deep.
/// </summary>
public static partial class NoteLinks
{
    /// <summary>How many levels of links are followed (a linked note that links on), as MatNote's export.</summary>
    public const int MaxDepth = 3;

    [GeneratedRegex(@"\[([^\]\r\n]*)\]\(note:(\d{1,18})\)")]
    private static partial Regex Token();

    [GeneratedRegex(@"^\s*(```|~~~)")]
    private static partial Regex Fence();

    /// <summary>The open library is on a MatNote server, or in a MatCloud with MatNote's module: its links lead somewhere.</summary>
    public static bool IsAvailable
    {
        get
        {
            var cloud = SettingsService.Get().Cloud;
            return cloud.ServerUrl.Length > 0 && SyncService.SpeaksMatNote(cloud) && !AccessPolicy.IsCloudDisabled;
        }
    }

    /// <summary>The links of a text, in order.</summary>
    public static IReadOnlyList<NoteLink> Find(string? text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains("](note:", StringComparison.Ordinal))
        {
            return [];
        }

        return Token().Matches(text)
            .Select(m => new NoteLink(long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), m.Groups[1].Value.Trim(), m.Index, m.Length))
            .ToList();
    }

    /// <summary>The link at a place of a text (the caret after a click), or null.</summary>
    public static NoteLink? At(string? text, int index)
        => Find(text).FirstOrDefault(link => index >= link.Start && index <= link.Start + link.Length);

    /// <summary>The link to a note as it goes into a text; brackets of the title are left out (they would end the link).</summary>
    public static string TokenOf(long id, string title)
        => $"[{title.Replace("[", string.Empty, StringComparison.Ordinal).Replace("]", string.Empty, StringComparison.Ordinal).Trim()}](note:{id.ToString(CultureInfo.InvariantCulture)})";

    /// <summary>Where the link to note <paramref name="id"/> leads in the open library.</summary>
    public static NoteLinkTarget Resolve(long id)
    {
        if (!IsAvailable)
        {
            return new NoteLinkTarget(id, null, null);
        }

        var state = ShareService.State();
        if (state is not null && state.Paths.TryGetValue(id, out var relative))
        {
            var path = Path.Combine(SettingsService.NotesFolder, relative.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(path))
            {
                return new NoteLinkTarget(id, path, null);
            }
        }

        return new NoteLinkTarget(id, null, ShareService.BrowserUrlOf(id));
    }

    /// <summary>
    /// The link to a note file of the open library, or a <see cref="BusinessException"/>: a note the server does not have yet has no id to link to.
    /// </summary>
    public static string TokenFor(string path)
    {
        var state = IsAvailable ? ShareService.State() : null;
        var relative = RelativeOf(path);
        var id = relative is null || state is null ? 0 : state.Paths.FirstOrDefault(p => string.Equals(p.Value, relative, StringComparison.OrdinalIgnoreCase)).Key;
        return id > 0
            ? TokenOf(id, Path.GetFileNameWithoutExtension(path))
            : throw new BusinessException(T("Diese Notiz ist noch nicht auf dem Server. Sobald sie abgeglichen ist, lässt sie sich verlinken.", "This note is not on the server yet. As soon as it is synced, you can link to it."));
    }

    /// <summary>
    /// The notes a link can lead to whose title has <paramref name="query"/> (all of them for an empty one), at most <paramref name="limit"/>: the note files
    /// of the open library the server has, and its notes of other types; never <paramref name="exceptPath"/> (the note that gets the link).
    /// </summary>
    public static IReadOnlyList<NoteLinkCandidate> Candidates(string? query, string? exceptPath = null, int limit = 8)
    {
        var state = IsAvailable ? ShareService.State() : null;
        if (state is null)
        {
            return [];
        }

        var notesFolder = SettingsService.NotesFolder;
        var except = exceptPath is null ? null : RelativeOf(exceptPath);
        var text = (query ?? string.Empty).Trim();
        var files = state.Paths
            .Where(p => except is null || !string.Equals(p.Value, except, StringComparison.OrdinalIgnoreCase))
            .Select(p => new NoteLinkCandidate(p.Key, TitleOf(p.Value), FolderOf(p.Value), Path.Combine(notesFolder, p.Value.Replace('/', Path.DirectorySeparatorChar)), null))
            .Where(c => File.Exists(c.LocalPath));
        var others = state.Others.Select(o => new NoteLinkCandidate(o.Key, o.Value.Title, FolderOf(state, o.Value.FolderId), null, o.Value.Type));
        return files.Concat(others)
            .Where(c => text.Length == 0 || c.Title.Contains(text, StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(c => text.Length > 0 && !c.Title.StartsWith(text, StringComparison.CurrentCultureIgnoreCase))
            .ThenBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase)
            .Take(limit)
            .ToList();
    }

    /// <summary>The notes of other types of the open library (MatNote: rich text, Word, Excel, PDF, files), for the list.</summary>
    public static IReadOnlyList<OtherNote> OtherNotes()
    {
        var state = IsAvailable ? ShareService.State() : null;
        if (state is null)
        {
            return [];
        }

        return state.Others
            .Select(o => new OtherNote(o.Key, o.Value.Title, o.Value.Type, FolderOf(state, o.Value.FolderId), MomentOf(o.Value.Revision), ShareService.BrowserUrlOf(o.Key)))
            .ToList();
    }

    /// <summary>"Rich Text", "Word-Dokument", "Excel-Tabelle", "PDF", "Datei".</summary>
    public static string TypeText(string type) => type switch
    {
        "richtext" => "Rich Text",
        "docx" => T("Word-Dokument", "Word document"),
        "xlsx" => T("Excel-Tabelle", "Excel spreadsheet"),
        "pdf" => "PDF",
        "markdown" => "Markdown",
        "text" => "Text",
        "protected" => T("Mit Kennwort geschützt", "Protected with a password"),
        _ => T("Datei", "File"),
    };

    /// <summary>
    /// The text with the linked notes in it where MatNote's export puts them: after the paragraph that links (in a plain text after the line), each one as a
    /// section – Markdown: a rule, its title as a heading of its level, its text, a rule. <paramref name="read"/> gives a linked note's text, or null for one this
    /// computer cannot read (not here, another type, locked). Each note comes once, the note itself (<paramref name="selfId"/>) never, at most
    /// <see cref="MaxDepth"/> levels deep; links inside fenced code stay as they are.
    /// </summary>
    public static string Expand(string text, bool isPlainText, Func<long, LinkedText?> read, long? selfId = null)
    {
        ArgumentNullException.ThrowIfNull(read);
        var visited = new HashSet<long>();
        if (selfId is { } self)
        {
            visited.Add(self);
        }

        return Expand(text ?? string.Empty, isPlainText, read, visited, 0);
    }

    /// <summary>The text of the open library's note at <paramref name="path"/> with its linked notes in it (<see cref="Expand"/>), read from their files here.</summary>
    public static string ExpandInLibrary(string path, string text, bool isPlainText)
    {
        if (!IsAvailable || Find(text).Count == 0)
        {
            return text;
        }

        var state = ShareService.State();
        if (state is null)
        {
            return text;
        }

        var relative = RelativeOf(path);
        long? self = relative is null ? null : state.Paths.FirstOrDefault(p => string.Equals(p.Value, relative, StringComparison.OrdinalIgnoreCase)).Key is var id and > 0 ? id : null;
        return Expand(text, isPlainText, ReadFromLibrary(state), self);
    }

    /// <summary>
    /// What "Kopieren" puts on the clipboard: the text (with its linked notes when <paramref name="withLinkedNotes"/>), every link its title alone – a link to a
    /// note means nothing outside MatNote.
    /// </summary>
    public static string ForCopy(string path, string text, bool isPlainText, bool withLinkedNotes)
    {
        var expanded = withLinkedNotes ? ExpandInLibrary(path, text, isPlainText) : text;
        return Token().Replace(expanded, m => m.Groups[1].Value.Trim() is { Length: > 0 } title ? title : F("Notiz {0}", "Note {0}", m.Groups[2].Value));
    }

    private static string Expand(string text, bool isPlainText, Func<long, LinkedText?> read, HashSet<long> visited, int depth)
    {
        if (!text.Contains("](note:", StringComparison.Ordinal))
        {
            return text;
        }

        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var result = new StringBuilder();
        var pending = new List<long>();
        var inFence = false;

        void Flush(bool atEnd)
        {
            var sections = new StringBuilder();
            foreach (var id in pending)
            {
                AppendSection(sections, id, isPlainText, read, visited, depth);
            }

            pending.Clear();
            if (sections.Length > 0)
            {
                result.Append(atEnd ? "\n" : string.Empty).Append(sections);
            }
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (!isPlainText && Fence().IsMatch(line))
            {
                inFence = !inFence;
            }
            else if (!inFence && depth < MaxDepth)
            {
                pending.AddRange(Find(line).Select(link => link.Id));
            }

            result.Append(line);
            if (i < lines.Length - 1)
            {
                result.Append('\n');
            }

            // a paragraph ends at an empty line (a plain text: at every line)
            var endsBlock = isPlainText || i == lines.Length - 1 || (!inFence && lines[i + 1].Trim().Length == 0);
            if (endsBlock && pending.Count > 0)
            {
                Flush(atEnd: i == lines.Length - 1);
            }
        }

        return result.ToString();
    }

    private static void AppendSection(StringBuilder result, long id, bool isPlainText, Func<long, LinkedText?> read, HashSet<long> visited, int depth)
    {
        if (visited.Contains(id) || read(id) is not { } linked || !visited.Add(id))
        {
            return;
        }

        var title = linked.Title.Trim().Length > 0 ? linked.Title.Trim().Replace('\n', ' ') : F("Notiz {0}", "Note {0}", id.ToString(CultureInfo.InvariantCulture));
        var body = Expand(linked.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Trim('\n'), linked.IsPlainText, read, visited, depth + 1).TrimEnd('\n');
        result.Append('\n');
        if (isPlainText)
        {
            result.Append("— ").Append(title).Append(" —\n").Append(body).Append("\n— —\n");
            return;
        }

        result.Append("---\n\n").Append(new string('#', depth + 1)).Append(' ').Append(title).Append("\n\n").Append(body).Append("\n\n---\n");
    }

    private static Func<long, LinkedText?> ReadFromLibrary(MatNoteState state)
    {
        var notesFolder = SettingsService.NotesFolder;
        return id =>
        {
            if (!state.Paths.TryGetValue(id, out var relative))
            {
                return null;
            }

            var path = Path.Combine(notesFolder, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path) || NoteLibrary.GetKind(path) == NoteFileKind.Encrypted)
            {
                return null;
            }

            try
            {
                return new LinkedText(Path.GetFileNameWithoutExtension(path), NoteContent.Read(path), NoteLibrary.GetKind(path) == NoteFileKind.PlainText);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BusinessException)
            {
                return null;
            }
        };
    }

    private static string? RelativeOf(string path)
    {
        var relative = Path.GetRelativePath(SettingsService.NotesFolder, path).Replace('\\', '/');
        return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) || relative == "." ? null : relative;
    }

    private static string TitleOf(string relative) => Path.GetFileNameWithoutExtension(relative);

    private static string FolderOf(string relative) => relative.LastIndexOf('/') is var slash and > 0 ? relative[..slash] : string.Empty;

    private static string FolderOf(MatNoteState state, long? folderId) => folderId is { } id ? state.FolderPath(id) ?? string.Empty : string.Empty;

    /// <summary>The moment of MatNote's revision (microseconds since 0001-01-01, UTC).</summary>
    private static DateTime MomentOf(string revision)
        => long.TryParse(revision, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0 && value < DateTime.MaxValue.Ticks / 10
            ? new DateTime(value * 10, DateTimeKind.Utc)
            : DateTime.MinValue;
}
