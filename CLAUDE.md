# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code: update it whenever architecture, interfaces or conventions change.

## What MatNote is

**MatNote Desktop** (Matthix.Apps docs/NAMING.md: the desktop variant of MatNote, repository Real-TTX/MatNoteDesktop; "Desktop" only under About) – a deliberately simple note app for **Windows, macOS and Linux**: every note is a plain file (`.md` Markdown, `.txt` text, `.txts`
password-protected), the file name is the title, sub folders are folders. Laid out like Notepad: the TABS in the title bar,
ONE formatting bar right below, the text alone, the status bar; beside it a small library (menu, note list with the search).
The compact view (Ctrl/Cmd+Shift+K, remembered; always below 900 px) is Notepad itself: no menu, the list over the editor.
The title is never part of the text (F2 / double click on the tab renames; a new note is named after its first line until renamed).
With **MatCloud** (the cloud of the Thix apps, `../MatCloud`) the notes are the same on every PC and Mac: MatNote keeps them
in its general sync (app `note`). Installed by MatLauncher, MatNote signs in with the sign-in the launcher left for it
(`SyncService.ConnectFromLauncherAsync` at start, `CloudHandoff` of the contract: used once, kept while the cloud does not answer). MatNote is **MatNote's desktop client**
(docs/MATNOTE-CLIENT.md, MatNote docs/CLOUD-MODULE.md section 6): **libraries** side by side, each a notes folder – "Dieser Computer", a
**MatNote server** (a standalone MatNote, its API for apps at `<server>/api/apps/v1`, signed in in the browser) or MatCloud; only the open one syncs. UI in **German and English** (MatDesign docs/LANGUAGES.md): the system decides, the setting Sprache/Language (Allgemein) overrides it at the next start; code, comments and identifiers English. Called **ThixNote** until 1.1 (`LegacyInstallation` + `ThixNoteTakeover` take an installed ThixNote over; kept from then: the MatCloud app id `note`, the domain package `ThixNote.Domain`, the ProgIDs of 1.1 that an install removes),
before that **QuickNote** (`QuickNoteMigration`, the encryption magic `QNSEC1` stays for compatibility).

Stack: **.NET 10**, C#, **Avalonia 11.3** with **MatDesktop 0.6.8** (the desktop toolkit of MatDesign), CommunityToolkit.Mvvm,
Markdig (export), Markdown.Avalonia (preview). The sister project **ThixClip** (`../ThixClip`) is the reference for structure,
setup, update and tests; MatDesign (`../MatDesign`, docs/DESKTOP.md) holds the rules DESK, SETUP and TRAY that MatNote follows
("Anwendung ins Tray minimieren", off by default: no tray icon and closing the window ends MatNote; on: MatDesktop's tray, closing
only hides the window).

## Build / run / test

- `dotnet build MatNote.slnx` – expected: 0 warnings, 0 errors.
- `dotnet test tests/MatNote.Tests` – business layer (notes, encryption, settings, policies, QuickNote takeover), the sync
  with MatCloud against `FakeCloud` (in memory: two computers = two data folders, the sign-in with password and in the browser;
  `GuardsProtectedNotes` = the Note module's rule for protected notes, off = an older cloud; `CarriesUnprotectMarker` = the
  module keeps `"unprotected":true` on the later plain states of an unprotected note (a plain push over a plain note carrying
  it is stored with it, every other property as pushed, written as MatCloud writes it; the marker may go beyond the length of an
  item by its own length, as on MatCloud), off = a cloud that keeps it with the one push only; `HideChangesAbove` = a change that
  arrives between a computer's pull and its push; `SaveInBrowser` = a save on the cloud's pages), a library on a MatNote server against `FakeMatNote` (`MatNoteSyncTests`: MatNote's API for apps in memory – the device sign-in allowed or
  refused in "the browser", revisions with 409 `current` and `protected`, folders, types that are no files, 401 –; the libraries of one computer,
  the takeover of old settings; links to notes, the notes of other types), links and parameters without a server (`NoteLinksTests`), the installation in test locations (Windows), the update rules, and the **UI rendered headless** with Avalonia + Skia
  (`UiTests`: keyboard flows, the narrow window, Einstellungen › Verbindungen against FakeCloud / FakeMatNote, a new library and the switch, the snapshots; `MATNOTE_SCREENSHOTS=<folder>` keeps the pictures – look at
  them). Tests never touch the real notes, settings, registry values, Keychain or recycle bin, and never open a browser
  (`TestData`, `InstallService.UseLocationsForTests`, `Ui.OpenExternalForTests`).
  `MATNOTE_CLOUD_URL` / `_USER` / `_PASSWORD` enable `CloudEndToEndTests` (two computers against a real MatCloud, e.g. the local stack of
  `../MatCloud` on http://localhost:4950, an account with a password; it works in a folder of its own and signs both out at the end).
  `MATNOTE_SERVER_URL` / `_TOKEN` enable `MatNoteEndToEndTests` (two computers against a real MatNote server, e.g. `dotnet run --project
  ../MatNote/src/MatNote`; the token of a device signed in once: `device/start`, allowed on /Account/Apps/Link, `device/poll`; the run's folder goes
  into MatNote's trash at the end); with `_SHARE_WITH` (the sign-in name of a second account) and `_TOKEN2` (a device token of it) also the sharing:
  a person, a link, a folder, the other account reading and writing, a stale save refused, all stopped. A throwaway server: `MATNOTE_DB` on a throwaway
  PostgreSQL, the setup and a second user in the browser, the two tokens as rows of `public."AppDevice"` (`TokenHash` = SHA-256 hex)).
- **UI tests** (`[AvaloniaFact]`) run on the UI thread, so the app goes on only when the test lets it: through `Settle`, `WaitUntil` and `RunFor` of `UiLoop`
  (`using static MatNote.Tests.UiLoop;`), never through a pump of their own. `Dispatcher.RunJobs` looks at the timers only after a job it ran: in a window at
  rest no `DispatcherTimer` fired. `TestData` begins and ends every test: it waits until the app of the UI test before is gone, and closes the windows a test
  left (`UiTestApp`; `UiTestAppTests` holds both). Every step that runs tests has `timeout-minutes` and `--blame-hang-timeout` (`WorkflowTests`): a test that
  hangs is named and ends the job.
- Run: `dotnet run --project src/MatNote`; with `MATNOTE_DATA_DIR=<folder>` an instance of its own (settings, logs and the
  notes in `<folder>/Notizen`), which never meets the installed one.
- **Snapshots:** `dotnet run --project src/MatNote -- --snapshot docs/images [--language en]` draws every window headless from the sample
  notes (`SampleNotes`), pinned clock 16.11.2026 14:32, version 1.2.0, ANNA-PC, light and dark: `setup-*`,
  `main-{notes,preview,locked,compact (the compact view),folded,settings,about}`, `main-settings-connections{-signin,-code,}` (Einstellungen ›
  Verbindungen with three libraries: the sign-in at a server, the code waiting for the browser, the open library connected – fixed values, no
  server; `SettingsPage.DisplayPathForSnapshot` shows Anna's folders), `main-shared{,-mine}` (Geteilt: a note of Bea open, then "Von mir geteilt"),
  `dialog-share` (Freigeben; both with fixed shares, no server), `main-links{,-preview}` (a prompt built from snippets: the links under the text, a Word
  note of the server in the list, then the preview with the linked notes in it), `dialog-{note-link,parameters}` (a fixed state of the transport, no server), `dialog-{password,rename}`,
  `toast`. The README uses them (German; `--language en` draws them in English); a new window or page goes into `Snapshot.cs`. No real path or note may show in a picture.
- The Windows publish (win-x64) is a **trimmed** single file (`TrimMode=partial`, about 35 MB). `MatNote.exe --self-test
  <report>` checks the published program (JSON, encryption, export, the cloud contract, sync index and
  token protection, the embedded document icon, the install options, COM, every window); CI runs it.
- `scripts/package-macos.sh` builds `MatNote.app` (Info.plist with the document types, icns, ad-hoc signature), the update
  zip and the dmg. `scripts/Capture-Window.ps1` takes a picture of a real window (needs a screen).
- **Linux** (x86-64): `scripts/package-linux.sh` builds `MatNote-linux-x64.tar.gz` with its `install.sh` (no root,
  `~/.local/opt/MatNote`; the app's own values in `scripts/linux-app.conf`), `scripts/smoke-linux.sh` installs and starts it on an
  empty desktop in the CI job `linux`. The three scripts and `LinuxApp.cs` are COPIES from MatLauncher (`tools/linux`; package,
  places and limits: its docs/LINUX.md): never edit them here, change them there and run `node tools/linux/copy.mjs
  ../MatNoteDesktop`.
- Icons: `dotnet run --project tools/IconGen -- .` renders `assets/logo/*.svg` into `assets/icons` (PNG, ICO, ICNS); copy the
  app icon and logo into `src/MatNote/Assets` when they change.
- **MatDesktop** (`src/MatNote/MatDesktop/`) is a COPY from MatDesign (branch `dev`,
  `src/MatDesktop`): never edit it here. Change it in MatDesign and copy again with
  `node tools/matdesktop-copy.js <path>/MatNote/src/MatNote`; `UiTests.The_copy_of_MatDesktop_is_unchanged` holds the
  files to `matdesktop.version`. An icon the sprite lacks is added to MatDesign first.
  The macOS menu of the program is MatDesktop's (`MacOSPlatformOptions.DisableDefaultApplicationMenuItems` in `Program.BuildAvaloniaApp` – not `UseMatAppMenu()`, its options would undo `ShowInDock`, `MatAppMenu.Install` in `App.Initialize`):
  "Über MatNote" opens the About page, "Einstellungen …" (⌘,) the settings page – both bring the main window to the front first.
- **MatCloud contract** (`src/MatNote.Core/MatCloud/`: routes, DTOs, limits, JSON options, `MatCloudClient`) is a COPY from
  MatCloud (`src/MatCloud.Contract`): never edit it here. Copy it again with
  `node ../MatCloud/tools/contract-copy.js src/MatNote.Core`; `SyncTests.The_copy_of_the_MatCloud_contract_is_unchanged` holds the
  files to `matcloud.version`. What the contract lacks is worked around here and asked for in MatCloud.
- **Texts: German and English.** Every text a person reads is a pair, German first: `T("Speichern", "Save")` / `F("{0} Notizen", "{0} notes", n)` in `src/MatNote`
  (global static using of `MatDesktop.MatLanguage`), the same in `src/MatNote.Core` (`CoreLanguage`), `{mat:T Speichern, Save}` in AXAML. `App.ApplyLanguage` (in `App.Initialize`,
  from `AppSettings.Language`; `App.LanguageForTests` first) sets the cultures of the process; `Program.Main` starts with `MatRestart.WaitForPrevious`; "Jetzt neu starten" = `App.Restart`.
  Data stays as it is: notes, their titles (= file names) and folders, the notes folder `Notizen`, the conflict copy "Titel (Konflikt Gerät)", "MatNote <name>" of a new
  library's folder, the sync index and JSON, logs and problem reports, `installer.json` (its type names are shown through `InstallerFileType.DisplayName`, which Explorer gets too).
  ThixNote.Domain's exceptions are German; the UI shows a pair chosen by their type. Written once in the language of the program, then the person's: the welcome note, the name of the
  first library ("Dieser Computer"), "Neue Notiz". The sample notes (`SampleNotes`) follow the language. Never change the German text of a pair without the tests (they read German:
  `GermanTexts` pins it in both test projects, formats de-DE; `MATNOTE_TEST_SYSTEM_CULTURE=en-US` plays an English CI runner – run the tests once with it before a push);
  `LanguageTests` looks at every window the snapshot draws in English (`Snapshot.InspectForTests`) and fails for a German word. The self test runs in German.

## Map

```
src/ThixNote.Domain     the domain package (MatDesign docs/DOMAIN-PACKAGES.md; this repository takes it as a project, MatCloud's module Note as the
                        NuGet package): NoteEncryption (+ EncryptionKey, InvalidPasswordException, InvalidNoteFileException: .txts = "QNSEC1" |
                        iterations | salt | nonce | tag | ciphertext), NoteItems + NoteData (the items of the general sync: collections, source-generated
                        JSON, content hash), Fixtures/encryption.json (MatCloud's browser code, note-crypt-core.js, passes it too). A change needs a
                        new <Version> in ThixNote.Domain.csproj (.github/workflows/domain.yml publishes it, tag ThixNote.Domain/v<version>), then
                        ThixNoteDomainVersion in MatCloud. Tests: tests/ThixNote.Domain.Tests (MATNOTE_WRITE_FIXTURES=1 writes the fixtures anew).
src/MatNote.Core       (no UI) models, business layer (static classes), infrastructure
  Models/               NoteFile, AppSettings (record: notes folder, tabs, favourites, window – WindowX / WindowY / WindowWidth / WindowHeight / WindowMode, MatDesktop's MatWindowPlacement –, compact view, theme, zoom, word
                        wrap, updates, MinimizeToTray = "Anwendung ins Tray minimieren" (off by default), Cloud = CloudSettings: server, user, device, protected token, Kind = MatCloud | MatNote – only SyncService writes it; Libraries =
                        LibrarySettings {Id, Name, NotesFolder, Cloud} + ActiveLibraryId: the open library's values live in NotesFolder / Cloud,
                        its entry holds them while another one is open – only LibraryService writes them),
                        Exceptions (BusinessException with Field), ExportFormat
  Business/             NoteLibrary (files, folders, rename, trash), NoteContent (read/write/protect/unprotect; the encryption is ThixNote.Domain's),
                        EncryptionSession (keys of unlocked notes in memory), AccessGuard (permission checks), NoteExporter,
                        LegacyNotes (GUID-named notes of the very first build), QuickNoteMigration, SampleNotes (tests, snapshots),
                        SettingsService (Update: checked + LockConfiguration; Remember: what the app remembers), AccessPolicy
                        (LockConfiguration, DisableCloud, DisableUpdates),
                        SyncService (MatCloud: sign-in with password or in the browser (code), its notes through MatNote's API at /api/v1/note once
                        the cloud runs MatNote's module – `me` answers there (SpeaksMatNote, asked again every 10 min while not), else its general
                        sync; BrowserBaseOf = <cloud>/Note or the server; a MatNote server: StartServerSignInAsync /
                        FinishServerSignInAsync – the code, MatNote's page /Account/Apps/Link, poll, me; account key matnote:<person id>@<server>; sign-out, the loop: changes
                        of the cloud down -> local changes up -> long poll; 401 signs out, 403 waits; status, NotesChanged),
                        LibraryService (the libraries: All, Active, Add, Open – stops the sync, swaps notes folder and connection, starts again –,
                        Rename, Remove = "Trennen": token, index and state go, the notes stay; SuggestFolder = "MatNote <name>" beside the
                        default notes folder, one no library uses; FolderOf; "main" = the library of an installation of before,
                        its index keeps sync-index.json, others sync-index-<id>.json),
                        ISyncTransport (SyncTransport.cs: what NoteSync's items travel through – CloudTransport = MatCloud's general sync,
                        MatNoteTransport = MatNote's API translated into the same items: notes of type markdown / text / protected as .md / .txt /
                        .txts, other types never come down (one that becomes one leaves the folder); folders keyed by path, a renamed folder = the old
                        path gone + the new one, its notes fetched again; key n<id> or NoteSync's key, mapped in MatNoteState
                        (matnote-state-<library>.json: keys, paths, folders, revisions – never a text), legacy-ids once; the notes of other types kept in the state (Others: title, type, folder, revision – a state of before
                        5c.4 takes them from the whole feed once); PUT with base, 409 -> the
                        server's note as the state of the refused push (NoteSync's conflict copy); a note this computer has as .txts that comes down
                        plain carries "unprotected":true – MatNote makes a note plain only through unprotect on purpose; 30 s between rounds),
                        MatNoteClient (MatNote's API: device start / poll, me, changes, notes, protect / unprotect, folders, legacy-ids, shared,
                        shares of a note / folder, all shares (GET shares, feature myShares), POST / PUT / DELETE shares; errors are CloudExceptions, a
                        409 with current a MatNoteConflict),
                        ShareService (sharing of a library on a MatNote server, docs/MATNOTE-CLIENT.md 5c.3: IsAvailable, FeaturesAsync (me, once per
                        account), SharedWithMeAsync / OpenAsync / SaveAsync – notes of others read and written through the API with their revision,
                        never files (D3), a stale save = SharedNoteChangedException with the note as it is now –; TargetOf = a note file or folder of
                        the open library -> MatNote's id from the transport's state (not synced yet = a BusinessException); ShareWithPersonAsync
                        (the exact sign-in name, never a list), CreateLinkAsync (LinkOptions), ChangePermissionAsync, StopAsync, SharedByMeAsync
                        (with LocalPath); 401 signs out (SyncService.DeviceRefused), 422 at the fields ShareUserName / SharePassword / ShareUntil),
                        NoteLinks (5c.4: links as MatNote writes them, [Title](note:42) with MatNote's id – Find / At / TokenOf; in a library on a
                        MatNote server Resolve = the note file here (the transport's state) or MatNote's page in the browser, TokenFor (not synced
                        yet = a BusinessException), Candidates ("Notiz verlinken"), OtherNotes (the notes of other types, for the list); Expand =
                        the linked notes after their paragraph (a plain text: their line) as MatNote's export – a rule, the title as a heading of
                        its level, the text, a rule –, each once, never the note itself, three levels deep, not in fenced code; ForCopy = every
                        link its title),
                        NoteParameters ({{name}} / {{name|default}} as MatNote's: Find, Fill, Suggestion / Remember – the last 40 values in
                        AppSettings.ParameterValues),
                        NoteSync (notes folder <-> general sync: collection "notes" key = GUID, data {path, content} or
                        {path, bytes = the encrypted .txts}, + "unprotected":true on the one push after "Schutz aufheben" of a
                        note the cloud has protected; "folders"; moves keep the key; conflict copy "Titel (Konflikt
                        Gerät).md"; tombstone -> trash; never touches a note with unsaved changes – it waits in the index),
                        InstallService (Windows self-installing exe, QuickNote removal, replaces the file types of 1.1:
                        ThixNote.SecureNote / ThixNote.Note – an update keeps .txts with MatNote),
                        InstallerOptions (SETUP-08 of MatDesign: installer.json – embedded, and as "installer" in the update
                        manifest – says what the setup offers: desktop shortcut, autostart (off), automatic updates,
                        "Anwendung ins Tray minimieren" (minimizeToTray, off), the file types .md (on), .txt (off), .txts (on);
                        the command line --quiet / --update / --configure [--desktop-shortcut=yes|no --autostart=yes|no
                        --automatic-updates=yes|no --minimize-to-tray=yes|no --file-types=.a,.b|none|default] [--start], a bare
                        --autostart is the start at sign-in, a wrong value or an option not offered = exit code 2, nothing
                        installed; Current/Apply), AutostartService (HKCU Run / LaunchAgent "--autostart"; UseInMemoryEntry for
                        tests – TestData; an uninstall removes it), UpdateService +
                        MacAppBundle (OTA from the rolling releases; install on exit or "now"; BundleId),
                        ThixNoteTakeover (what a note app adds to the take-over of ThixNote: PinNotesFolder = Dokumente/ThixNote written into
                        the settings and every library left at the default; Windows OldFileTypes = ThixNote's handlers as the first install's
                        choice, RemoveOldFileTypes = its ProgIDs ThixNote.<ext> and Applications\ThixNote.exe, only when there)
  Infrastructure/       AppPaths (data folder, MATNOTE_DATA_DIR; the default notes folder Dokumente/MatNote), AppInfo (version, channel, build; Pin for snapshots), AppClock,
                        SettingsStore (settings.json), SyncIndex (sync-index.json: key <-> path, hash, UpdatedAt, a removal of
                        the protection still to go up, last revision, deferred changes; per account and notes folder), TokenStore (device token: DPAPI / Keychain), Log,
                        ProblemReports (crash / hang reports, shown at the next start)
  MatCloud/             COPY of MatCloud's contract (never edited here, see Build / run / test)
  Platform/Windows/     ShellLink (.lnk through generated COM), FileAssociations (HKCU\Software\Classes, per user: ProgID
                        MatNote.<ext> and "Öffnen mit" for EVERY type of installer.json, the handler only for the chosen ones)
  Platform/Mac/         MacFileAssociations (Launch Services default handler; the bundle declares the types in Info.plist,
                        scripts/package-macos.sh – ServiceTests hold them to installer.json)
src/MatNote            (Avalonia app)
  Program / App         start-up: ProblemReports, self test, snapshot, setup mode (InstallerOptions.Parse: --configure on both
                        systems; Windows --update [--restart], --quiet [--start], --uninstall), the notes named on the command
                        line (NoteFilesIn) open as tabs, single instance (CreateSingleInstance: a second start hands its notes
                        to the running one – UiTests hold it), UpdateCoordinator; the tray (Tray/TrayIcon, its icon only with
                        "Anwendung ins Tray minimieren" on – TrayBehavior.ApplyTrayIcon, also after every change; "--autostart" /
                        "--tray" start hidden only then; macOS ShowInDock = not the option);
                        ExitApplication (the window closed without the tray, "Beenden" in the tray) saves – it closes a hidden
                        window too – and starts a downloaded update; InstallUpdateNowAsync; ShowMainWindow / ShowSettings (tray,
                        second start, Finder, a notification) put the window back – macOS: into the Dock first
  LegacyInstallation    ThixNote (the name until 1.1) taken over with MatDesktop's MatLegacyInstall: the setup before a first install
                        adopts ThixNote's data folder (settings, libraries, protected tokens – TokenStore reads ThixNote's DPAPI entropy and
                        Keychain service –, sync indexes, states) and keeps its notes folder, takes its autostart, desktop shortcut, updates,
                        tray and file types as choices and removes ThixNote right after (AfterFirstInstall); every start of the installed
                        MatNote: macOS renames ThixNote.app (filled by its updater) to MatNote.app, then the same in the background. CI
                        writes thixnote-update.json as a copy of matnote-update.json, so ThixNote's updater installs MatNote.
  TrayBehavior          "Anwendung ins Tray minimieren" (AppSettings.MinimizeToTray): Title / Description (the words of Einstellungen,
                        the setup and MatLauncher), ApplyTrayIcon (the tray icon shown or hidden – the TrayIcon object stays),
                        ApplyDock (macOS, only in the running app: NSApplication's activation policy – in the Dock only while the
                        window is shown, always with the option off)
  Tray/                 TrayIcon (MatDesktop's MatTray, TRAY-01: MatNote öffnen, Einstellungen …, Beenden; Windows the logo,
                        macOS a template image drawn from the sprite's "file-text")
  MainWindow            MatWindow, starts where it was (MatWindow.RestorePlacement: off the screens connected now centred in its default size, maximised or full screen again
                        on the screen where it was – else the primary one – with normal bounds that fit; PlacementChanged → SettingsService.Remember);
                        OnClosing: with "Anwendung ins Tray minimieren" on the X / Alt+F4 / Cmd+W only hide it (HideToTray, out of
                        the Dock), off it closes and App ends MatNote; MatTitleBar (logo + word mark, the TABS of NotesPage; before them the open
                        library when there is more than one – a click lists the others and "Verbindungen …", OpenLibrary –), MatNav (Alle Notizen,
                        Favoriten, Geteilt (Ctrl+3; a library on a MatNote server only: RefreshLibrary sets it and NotesViewModel.CanShare), the folders, Settings; foot: new folder, notes folder, the state of the open library's connection -> Einstellungen › Verbindungen;
                        version = About), page host; hands the sync's NotesChanged to NotesViewModel; ALL shortcuts
                        (OnPreviewKeyDown); ApplyLayout switches to the Notepad layout (compact view, or below 900 px)
  Pages/                NotesPage (search + list of MatCardRow cards – a note of another type of a MatNote server with a globe, opened in
                        the browser –; editor: format bar – it sheds groups when narrow; "Notiz verlinken" in a library on a MatNote server,
                        "Kopieren" –, text (`[[` opens "Notiz verlinken", Ctrl/Cmd+click follows a link), "Verlinkt:" – the notes it links to –,
                        status bar; the preview follows a link through Markdown.Avalonia's HyperlinkCommand; the Markdown helpers),
                        TabStrip (shown in the title bar), SettingsPage (Allgemein – first "Mit der Anmeldung starten" and
                        "Anwendung ins Tray minimieren" – | Verbindungen | Updates | Erweitert; Verbindungen (Matthix.Apps
                        docs/CONNECTIONS.md): first the open library – on this computer "Server verbinden" / "Mit MatCloud synchronisieren",
                        then its sign-in: address (MatCloud: `SyncService.DefaultServerUrl` = https://matcloud.info until one was used, that one stays; a server: empty), device name, "Im Browser anmelden" shows the code big and waits (Abbrechen), for MatCloud
                        user name + password as the second way; connected: account, server, state, last sync, "Jetzt synchronisieren",
                        "Im Browser öffnen", "Trennen" (SyncService.DisconnectAsync) –, then a card per library (Öffnen, Umbenennen, Trennen =
                        LibraryService.Remove) and "Neue Bibliothek …" (name, folder following the name, where: this computer, a server,
                        MatCloud; made and opened, the sign-in follows)),
                        AboutPage, SharedPage (Geteilt: "Mit mir geteilt" – the shared folders as a tree, the notes in them or alone; a text opens at
                        the right, editable when allowed, saved with Ctrl+S (MainWindow) or 2 s after the last change, a refused save keeps the text
                        and the note chosen; other types: "Im Browser öffnen" – and "Von mir geteilt" – a card per share: copy the link,
                        Freigabe bearbeiten, Beenden)
  LibraryWords          how a library is named (CONNECTIONS.md: "Bibliothek auf diesem Computer", "Bibliothek auf dem Server · host",
                        MatCloud), its icon (monitor, server, cloud)
  ViewModels/           NotesViewModel (list, view, search, tabs, commands; ApplySyncChanges: tabs follow the sync; OpenLibrary: every tab
                        saved, the tabs of the library left closed, then LibraryService.Open and the list of the other one), DocumentViewModel
                        (one tab: autosave, title from the first line, caret for the status bar, lock/unlock; tells SyncService
                        when it has unsaved changes), LibraryItemViewModel (a note file, or an OtherNote of the server)
  Dialogs/              ConfirmDialog, TextInputDialog (rename, new folder), PasswordDialog, ProblemReportDialog, NoteLinkDialog ("Notiz verlinken":
                        the search over NoteLinks.Candidates, Enter takes the marked note), ParametersDialog ("Werte einsetzen": a two-line field
                        per {{name}}, Ctrl/Cmd+Enter copies), ShareDialog ("Freigeben": people –
                        Lesen / Bearbeiten, Beenden – and a new one by the sign-in name; links – copy, Beenden – and a new one with label, password,
                        last day, downloads; opened by the share button of the format bar, "Ordner freigeben" above the list of a folder, and
                        "Freigabe bearbeiten" on Geteilt)
  Setup/                MatNoteSetup: MatSetupWindow for install (Welcome → Options → Progress → Finish), update and uninstall;
                        the switches of Options come from installer.json (file types: key "type:.ext", then "autostart", "tray" –
                        TrayBehavior's words –, "shortcut", "updates")
  Controls/             IconLabel, ActionBar, InfoBar, FormErrors (from ThixClip)
  Themes/               MatNoteControls.axaml: tabs, the frameless editor, the bars – every value a MatDesktop resource
tests/MatNote.Tests    see above (FakeCloud = MatCloud in memory, SyncTests; FakeMatNote = a MatNote server in memory with other people to share
                        with and notes / folders they share with the person, MatNoteSyncTests)
```

## Conventions

- **Microsoft C# coding conventions**, file-scoped namespaces, human-readable names, early returns. Core keeps its
  existing camelCase-without-underscore fields where they are; new UI code follows ThixClip (`_camelCase`).
- **Business layer = static classes.** UI and view models never touch files, the registry or HTTP directly; validation and
  permission checks (AccessGuard, AccessPolicy) live in the business layer. Errors are `BusinessException(message, field)`;
  the settings page shows them at the `MatFormField` whose `controls:FormErrors.Field` is that field.
- **Colours only from MatDesktop's theme** (DESK-02): `{DynamicResource Mat.Surface}` … in XAML, `control.Use(property, key)` in
  code; the only literals are `App.Accent` (#8C5F08) and `App.AccentText` (#9E6C0E), the gold of the icon (#CA8A04) dark enough for
  white text on it and for text on white. `UiTests.No_window_writes_a_colour_of_its_own` checks it.
  Icons are MatDesktop's (`<mat:MatIcon Icon="lock"/>`); B, I, S and "1." in the format bar are letters on purpose.
- The version reads `Version x · channel` everywhere (MatVersion, SETUP-07). Icon-only buttons get `AutomationProperties.Name`
  and a tooltip naming the shortcut (`Ui.Shortcut`).
- An editor never restarts under the user's hands: automatic updates install when MatNote closes (with "Anwendung ins Tray
  minimieren" on: when it ends through "Beenden", hiding into the tray is no end).
- Never log note contents, titles (= file names and paths) or passwords, nor the device token of MatCloud; the sync logs keys only.
- **Sync rules:** a note is never written, moved or deleted under an editor with unsaved changes (the change of the cloud waits in
  the sync index); deleting moves into the trash; when both sides changed, both versions stay (conflict copy). The business layer
  tells the sync what MatNote did (`SyncService.NoteMoved`, `NotifyLocalChange` in NoteLibrary / NoteContent); anything else
  (Explorer, Finder) is found by comparing the folder with the sync index. The cloud never sees the text of a `.txts` note.
- **A protected note stays protected** unless the person removes the protection: only `NoteContent.Unprotect`
  (`SyncService.NoteMoved(…, unprotected: true)`) makes the next push of a note the cloud has protected carry
  `"unprotected":true` in its data (once). MatCloud's Note module refuses a plain version of a protected note without it and
  answers with the protected one: the device's edit becomes a conflict copy, the protected note comes back – also when that
  protected state is the one synced here last (`ConfirmPushed` → `ApplyNote(kept: true)`; a refused push that is not older than
  the cloud's state never waits to be pushed and refused again every round). The module keeps the marker on the later plain
  states of the note (edits, renames, saves in the browser) until it is protected again or deleted, so a computer that was away
  during the removal still gets it marked and applies it like any change: the `.txts` unchanged here becomes the plain note,
  one changed here too stays protected as "Titel (Konflikt Gerät).txts" (a conflict), one deleted here comes back plain, one
  open with unsaved changes waits. MatNote's hash of a note covers only its content, so the marker in the cloud's data
  changes no comparison. A plain version
  without the marker over a `.txts` here (a stale version on an older cloud, or – on a cloud that keeps the marker with the one
  push only – a later state after a removal on purpose this computer missed) is never written into
  the `.txts` and the `.txts` is never pushed back over it (that would undo the removal): the plain version takes key and name,
  the `.txts` keeps its bytes as "Titel (Konflikt Gerät).txts", a note whose key follows from the note's key and the bytes (one
  note, however many computers held it).

## Versioning, branches, CI

- `Directory.Build.props` holds major/minor (1.2). CI sets `Channel`, `BuildNumber` (run number of `desktop.yml`), `BuildDate`.
- Branches: `main` = release, `dev` = nightly. **Commits are authored by Matthias Schmoldt only – no co-author trailers, no
  other names, no "generated with" lines.**
- `.github/workflows/desktop.yml`: Windows (test, publish win-x64 single file, self test, `MatNoteSetup.exe`), macOS (test,
  publish osx-arm64 + osx-x64, `package-macos.sh`), Linux (test, publish linux-x64, `package-linux.sh` → tar.gz, `smoke-linux.sh`), publish (manifest `matnote-update.json`, rolling releases
  `release-channel` / `nightly-channel`, versioned release `v<version>` on main). GitHub Actions must be enabled for the
  repository (Settings › Actions › General) before the first push builds anything.
