using ThixNote.Core.Models;

namespace ThixNote;

/// <summary>
/// How a library is named where it shows (the title bar, Einstellungen › Verbindungen), in the fixed words of Matthix.Apps docs/CONNECTIONS.md:
/// "Bibliothek auf diesem Computer", "Bibliothek auf dem Server", MatCloud without an article.
/// </summary>
internal static class LibraryWords
{
    /// <summary>The icon of where the notes are kept: this computer, a server, MatCloud.</summary>
    public static string Icon(LibrarySettings library) => !library.Cloud.IsConnected ? "monitor" : library.Cloud.Kind == CloudKind.MatNote ? "server" : "cloud";

    public static string Where(LibrarySettings library) => !library.Cloud.IsConnected
        ? "Bibliothek auf diesem Computer"
        : library.Cloud.Kind == CloudKind.MatNote
            ? $"Bibliothek auf dem Server · {Host(library.Cloud.ServerUrl)}"
            : $"Mit MatCloud synchronisiert · {Host(library.Cloud.ServerUrl)}";

    /// <summary>The server's name as people know it (photo.schmoldt.it), not the whole address.</summary>
    public static string Host(string serverUrl) => Uri.TryCreate(serverUrl, UriKind.Absolute, out var uri) ? uri.Authority : serverUrl;
}
