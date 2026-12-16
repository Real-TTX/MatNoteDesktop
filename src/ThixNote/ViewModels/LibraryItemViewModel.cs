using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using ThixNote.Core.Business;
using ThixNote.Core.Infrastructure;
using ThixNote.Core.Models;

namespace ThixNote.ViewModels;

/// <summary>A row of the note list: title, the first words, when and where – or a note of another type on the MatNote server (<see cref="Other"/>), opened in the browser.</summary>
public sealed partial class LibraryItemViewModel : ObservableObject
{
    private static readonly Regex MarkdownSymbols = new(@"\*\*|__|`|\*(?=\S)|(?<=\S)\*", RegexOptions.Compiled);

    /// <summary>A link to a note (<c>[Title](note:42)</c>) or to the web: the list shows its title alone.</summary>
    private static readonly Regex Links = new(@"\[([^\]\r\n]*)\]\((?:note:\d{1,18}|https?://[^)\s]*)\)", RegexOptions.Compiled);

    [ObservableProperty] private NoteFile file;
    [ObservableProperty] private bool isFavorite;

    public LibraryItemViewModel(NoteFile file, bool isFavorite)
    {
        this.file = file;
        this.isFavorite = isFavorite;
    }

    /// <summary>A note of another type (rich text, Word …) of a library on a MatNote server: no file, MatNote's page opens it.</summary>
    public LibraryItemViewModel(OtherNote other)
    {
        Other = other;
        file = new NoteFile
        {
            // never the path of a note: the row is no file
            FullPath = Path.Combine(AppPaths.DataDirectory, "matnote-other", other.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            Title = other.Title,
            FolderName = other.Folder,
            Kind = NoteFileKind.Markdown,
            ModifiedUtc = other.ModifiedUtc,
        };
    }

    public OtherNote? Other { get; }

    public bool IsOther => Other is not null;

    public string FullPath => File.FullPath;
    public string Title => File.Title;
    public bool IsEncrypted => File.Kind == NoteFileKind.Encrypted;
    public bool IsPlainText => File.Kind == NoteFileKind.PlainText;
    public string FolderText => File.FolderName;
    public bool HasFolder => File.FolderName.Length > 0;

    public string PreviewText => Other is { } other
        ? F("{0} · öffnet im Browser", "{0} · opens in the browser", other.TypeText)
        : IsEncrypted
            ? T("Mit Kennwort geschützt", "Protected with a password")
            : BuildPreview(File.Content);

    /// <summary>"14:28", "Gestern, 17:56", "12.11., 09:14" – and the folder, if the note is in one.</summary>
    public string MetaText => HasFolder ? $"{Ui.FormatTime(File.ModifiedUtc)} · {FolderText}" : Ui.FormatTime(File.ModifiedUtc);

    partial void OnFileChanged(NoteFile value) => OnPropertyChanged(string.Empty);

    private static string BuildPreview(string content)
    {
        var lines = content.Split('\n')
            .Select(line => line.Trim().TrimStart('#', '>', '-', '*', ' ').Replace("[ ]", "☐").Replace("[x]", "☑"))
            .Where(line => line.Length > 0)
            .Take(3);
        var preview = MarkdownSymbols.Replace(Links.Replace(string.Join(" ", lines), "$1"), string.Empty);
        return preview.Length == 0 ? T("Leer", "Empty") : preview.Length > 140 ? preview[..140] + "…" : preview;
    }
}
