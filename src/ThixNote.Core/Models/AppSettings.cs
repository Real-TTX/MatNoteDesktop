namespace ThixNote.Core.Models;

/// <summary>The setting "Erscheinungsbild" (DESK-02).</summary>
public enum ThemeChoice
{
    System,
    Light,
    Dark,
}

/// <summary>
/// The settings of this computer, stored as settings.json in the data folder (AppPaths). A record: a change is a new
/// object (SettingsService.Update / Remember). The notes themselves are files in <see cref="NotesFolder"/>.
/// </summary>
public sealed record AppSettings
{
    /// <summary>Where the notes live; empty = the default (Dokumente/ThixNote, or "Notizen" in a data folder of its own).</summary>
    public string NotesFolder { get; init; } = string.Empty;

    public List<string> Favorites { get; init; } = [];

    /// <summary>The tabs of the last session, restored at start (encrypted ones locked again).</summary>
    public List<string> OpenFiles { get; init; } = [];

    public string? ActiveFile { get; init; }

    /// <summary>The normal size of the main window (device-independent pixels; also while it is maximised: the size it goes back to).</summary>
    public double WindowWidth { get; init; } = 1180;

    public double WindowHeight { get; init; } = 760;

    /// <summary>
    /// Where the main window was: its top left corner in the units of the desktop (MatDesktop's MatWindowPlacement), null when it was never
    /// placed (it starts centred). At the start MatDesktop checks it against the screens connected now.
    /// </summary>
    public int? WindowX { get; init; }

    public int? WindowY { get; init; }

    /// <summary>How the main window was shown: Normal, Maximized or FullScreen (MatWindowMode; it starts so again).</summary>
    public string WindowMode { get; init; } = "Normal";

    /// <summary>The menu at the left folded to its icons (Ctrl/Cmd+B).</summary>
    public bool IsSidebarCollapsed { get; init; }

    /// <summary>The note list next to the editor hidden (Ctrl/Cmd+Shift+L): more room for writing.</summary>
    public bool IsListHidden { get; init; }

    /// <summary>
    /// The compact view (Ctrl/Cmd+Shift+K): ThixNote is a small editor like Notepad at any width – the tabs in the title
    /// bar, the formatting bar, the text, the status bar; no menu, the list over the editor. Below 900 px it is always so.
    /// </summary>
    public bool IsCompactMode { get; init; }

    public ThemeChoice Theme { get; init; } = ThemeChoice.System;

    /// <summary>The setting "Sprache": "de", "en" or null = like the system (MatDesign docs/LANGUAGES.md); takes effect at the next start.</summary>
    public string? Language { get; init; }

    /// <summary>The text size of the editor in percent (zoom: Ctrl/Cmd + plus / minus / 0).</summary>
    public int EditorZoom { get; init; } = 100;

    /// <summary>Long lines wrap at the edge of the editor (like "Zeilenumbruch" in Notepad).</summary>
    public bool WordWrap { get; init; } = true;

    public bool CheckForUpdates { get; init; } = true;

    /// <summary>A new version is downloaded by itself and installed when ThixNote is closed.</summary>
    public bool InstallUpdatesAutomatically { get; init; } = true;

    /// <summary>
    /// "Anwendung ins Tray minimieren" (installer.json, Einstellungen › Allgemein): on, the icon in the tray (macOS: the menu bar, in the Dock
    /// only while the window is open) and closing the window only hides it; off, no tray icon, closing the window ends ThixNote and a start
    /// in the background shows the window. Off by default: ThixNote is an ordinary program that ends with its window.
    /// </summary>
    public bool MinimizeToTray { get; init; }

    /// <summary>"Verlinkte Notizen einblenden": the preview and "Kopieren" put the linked notes into the text, as MatNote's button does (NoteLinks.Expand).</summary>
    public bool ShowLinkedNotes { get; init; }

    /// <summary>The values typed last for the parameters of notes (<c>{{name}}</c>), by name; only NoteParameters writes them (the last 40).</summary>
    public Dictionary<string, string> ParameterValues { get; init; } = [];

    /// <summary>The connection to MatCloud (only SyncService changes it).</summary>
    public CloudSettings Cloud { get; init; } = new();

    /// <summary>The libraries of this computer (docs/MATNOTE-CLIENT.md); empty before the first one was added: then the notes folder alone is the library.</summary>
    public List<LibrarySettings> Libraries { get; init; } = [];

    /// <summary>The library that is open; null = the first one.</summary>
    public string? ActiveLibraryId { get; init; }
}

/// <summary>
/// The connection to MatCloud, the cloud of the Thix apps (ThixNote keeps its notes in its general sync). The device token is
/// stored protected (DPAPI on Windows, the Keychain on macOS), never in plain text; the password is never stored.
/// </summary>
public sealed record CloudSettings
{
    /// <summary>The address of the cloud, e.g. https://cloud.example.com. Kept after signing out (the form shows it again).</summary>
    public string ServerUrl { get; init; } = string.Empty;

    public string UserName { get; init; } = string.Empty;

    public string DisplayName { get; init; } = string.Empty;

    /// <summary>The name of this computer in the cloud (and in the name of a conflict copy).</summary>
    public string DeviceName { get; init; } = string.Empty;

    /// <summary>The id of this device in the cloud; 0 = not signed in. A MatNote server names no device id: 1 there once signed in.</summary>
    public long DeviceId { get; init; }

    /// <summary>The device token, protected for this user (Windows DPAPI); on macOS it lives in the Keychain.</summary>
    public string ProtectedToken { get; init; } = string.Empty;

    /// <summary>What the address is: MatCloud (its general sync, or MatNote's module there) or a MatNote server (docs/MATNOTE-CLIENT.md).</summary>
    public CloudKind Kind { get; init; } = CloudKind.MatCloud;

    public bool IsConnected => ServerUrl.Length > 0 && DeviceId > 0;
}

/// <summary>The kind of server a library is connected to.</summary>
public enum CloudKind
{
    /// <summary>MatCloud, the cloud of the Thix apps.</summary>
    MatCloud = 0,

    /// <summary>A MatNote server (a standalone MatNote): MatNote's API for apps at /api/apps/v1.</summary>
    MatNote = 1,
}

/// <summary>
/// A library (docs/MATNOTE-CLIENT.md): a notes folder and where it is kept the same – nowhere ("Dieser Computer"), a MatNote server or MatCloud. The active
/// one is what <see cref="AppSettings.NotesFolder"/> and <see cref="AppSettings.Cloud"/> say; this entry holds them while another library is active.
/// </summary>
public sealed record LibrarySettings
{
    public string Id { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public string NotesFolder { get; init; } = string.Empty;

    public CloudSettings Cloud { get; init; } = new();
}
