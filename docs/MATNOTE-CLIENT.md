# MatNote Desktop as MatNote's desktop client

**A design of 2026-12-16** (MatNote `docs/CLOUD-MODULE.md` section 6, step 5c). The owner decided that MatNote works like MatDo: the desktop app keeps
**libraries** side by side – a notes folder on this computer, a library on **a MatNote server** (a standalone MatNote, e.g. matnote.schmoldt.it) or
in **MatCloud** – and sharing works from the desktop. The desktop app was called ThixNote until 1.1; since 1.2 it is MatNote Desktop (D8, Matthix.Apps docs/NAMING.md: repository Real-TTX/MatNoteDesktop, MatNote.exe, bundle info.schmoldt.matnote.desktop, launcher id matnote; it takes an installed ThixNote over – README "Umstieg von ThixNote"). A device signs in at MatNote servers as `matnote-desktop` (MatNote's AppDeviceService.DesktopClient; devices ThixNote signed in as `thixnote` keep their tokens). Kept: the MatCloud app id `note`, the domain package ThixNote.Domain.

## 1. Libraries

| Kind | Where the notes are | Sync |
| --- | --- | --- |
| **Dieser Computer** | a notes folder, as today | none (a folder on an NAS works too) |
| **Server** | a local folder of the library | MatNote's API for apps at `<server>/api/apps/v1` (MatNote `docs/APP-API.md`), device sign-in in the browser |
| **MatCloud** | a local folder of the library | MatNote's API at `<cloud>/api/v1/note` (MatCloud's device token of the app `note`) once the cloud runs MatNote's module (MatCloud#9, built 2026-12-16): `SyncService` asks `me` there, an answer = `MatNoteTransport`, a refusal = the general sync of app `note` as before (asked again every 10 minutes); the first round takes the whole feed with the old keys from `legacy-ids` |

- `AppSettings.Libraries`: every library with its id, name, notes folder and connection (`CloudSettings` with a `Kind`: `matcloud` or `matnote`).
  `AppSettings.NotesFolder` and `AppSettings.Cloud` stay what the rest of the app reads: **the active library's** folder and connection. Switching a
  library stops the sync, swaps both, and starts the sync again. Only the active library syncs (as the notes folder alone did before).
- Every library has its own sync index (`sync-index-<library>.json`), so a switch never compares a folder with another library afresh.
- An installation of before keeps working: its notes folder (and its MatCloud connection, if any) becomes the first library.

## 2. One sync, two transports

`NoteSync` (the notes folder against items: moves, conflict copies, notes open with unsaved changes, protected notes, the trash) stays as it is.
What changes is what the items travel through: `ISyncTransport` with three calls – changes since a revision, a push of items, waiting for the next
change.

- **`CloudTransport`**: MatCloud's general sync (`MatCloudClient`), as today.
- **`MatNoteTransport`**: MatNote's API for apps, translated into the items `NoteSync` knows:
  - a note → item of collection `notes`: data `{path, content}` (Markdown `.md`, plain text `.txt`) or `{path, bytes}` (protected `.txts`); the path
    is the folder path + the title made a file name (`SanitizeTitle`, ` (2)` when two notes of one folder have one name). Notes of other types (rich
    text, Word, Excel, PDF, files) are not files here (D2: listed and opened in the browser, step 5c.4).
  - a folder → item of collection `folders`, key = its path (the folders of the person, by id, kept in the transport's state).
  - the key of a note: the key `NoteSync` gave it (a GUID) is mapped to MatNote's id in the transport's state (`matnote-state-<library>.json`); a note
    first seen from the server gets the key `n<id>`. MatCloud's old keys come from `GET legacy-ids`, so a library that moves from the general sync to
    MatNote's module keeps its index.
  - the revision is MatNote's (microseconds of the last change, a `long`); `UpdatedAt` is that moment.
  - a push: a new note `POST notes` (its folders made first), a change `PUT notes/{id}` with `base` (the revision it saw), a removal `DELETE`; a 409
    answers with MatNote's current note, which `NoteSync` applies as the state of the cloud (its conflict copy as today). A protected note goes up as
    its `.txts` bytes; the removal of the protection on purpose ("Schutz aufheben", the marker `unprotected`) is `POST notes/{id}/unprotect`, a note
    protected here `POST notes/{id}/protect`. MatNote makes a protected note plain only through `unprotect` (a text over it is 409 `protected`), so
    a note this computer has as `.txts` that comes down plain carries the marker `unprotected` – the same rule NoteSync knows from MatCloud's module.
  - waiting: MatNote has no long poll for devices; the transport waits 30 seconds (a local change ends the wait at once).
- **Signing in to a server**: `device/start` → the code shown big, the browser opened at `verificationUrl` → `device/poll` every 3 s → the token
  (`mno_…`) in the token store (DPAPI / Keychain), as MatCloud's. A 401 signs the library out ("Dieses Gerät wurde getrennt – bitte neu anmelden").

## 3. Steps

1. **5c.1 – the core** (no UI; built 2026-12-16): libraries in the settings, an index per library, `ISyncTransport` with `CloudTransport` and `MatNoteTransport`, the
   device sign-in to a server, `SyncService` choosing the transport by the library's kind. Tests against `FakeMatNote` (MatNote's API in memory) as
   `SyncTests` run against `FakeCloud`, and an end-to-end test against a real MatNote when `MATNOTE_SERVER_URL` and `MATNOTE_SERVER_TOKEN` are set (`MatNoteEndToEndTests`;
   passed against MatNote 17010d6). MatCloud with MatNote's module (`/api/v1/note`) as a third way came after 5c.4 (section 1, the table): passed end to end
   against a throwaway MatCloud that moved from the release image to the one with the module – the same files, the protected note as its bytes, a second
   computer, sharing on.
2. **5c.2 – Verbindungen** (built 2026-12-16): Einstellungen › Verbindungen (Matthix.Apps `docs/CONNECTIONS.md`: "Dieser Computer", "Server verbinden",
   "Mit MatCloud synchronisieren", "Trennen"), the library switcher in the title bar, the snapshots. The tab shows the open library first (its two ways to
   connect, its sign-in, or its connection with "Trennen" = the sync ends, the library stays here), then a card per library (Öffnen, Umbenennen, Trennen =
   it leaves this computer's list, its folder and notes stay) and "Neue Bibliothek …" (name, a folder that follows the name, where its notes are kept; the
   sign-in follows at once). A switch saves every tab and closes the tabs of the library left. A library the server signed out keeps its address and its
   kind, so the tab offers that server's sign-in again. Not yet: "Trennen" of a library that is not open forgets its token without signing the device out
   at the server (the server lists it until it is removed there).
3. **5c.3 – sharing** (built 2026-12-16): "Mit mir geteilt" (folders as a tree, notes, read only or editable; never files in a notes folder: D3), "Freigeben" (a person
   by the exact name, a link with password, last day, downloads), "Von mir geteilt". In MatNote: a page "Geteilt" (Ctrl+3) in the menu of a library on a
   server with both tabs – a shared text note opens at the right and is saved with its revision (Ctrl+S, or 2 s after the last change; somebody's change
   meanwhile refuses the save and the text stays), other types and protected notes open in the browser –, the share button above the editor and
   "Ordner freigeben" above the list of a folder open the dialog Freigeben. A note or folder this computer has not synced yet cannot be shared yet (its id is
   the transport's). "Von mir geteilt" needs `GET shares` (MatNote module 1.5.0, feature `myShares`); an older MatNote shows a note there instead. Passed
   end to end against MatNote cacbb31 with two accounts.
4. **5c.4 – links, parameters, other types** (built 2026-12-16): `[Title](note:ID)` opens the note (and shows it inline as MatNote does), `{{name}}` asks for values
   when copying, the notes of other types listed and opened in the browser (D2). In MatNote: `NoteLinks` resolves MatNote's id through the
   transport's state – the note file here opens as a tab, any other note (another type, one somebody shares, one unknown) MatNote's page; a link is
   followed by Ctrl/Cmd+click in the text, a click in the preview or under the text ("Verlinkt:"). `[[` or the button "Notiz verlinken" inserts one
   (only notes the server has: a link needs MatNote's id). "Verlinkte Notizen einblenden" (the more menu, remembered) puts the linked notes into the preview
   and the copy as MatNote's export does (after the paragraph, each once, never the note itself, three levels; notes this computer has as files only –
   rich text and locked notes are left out). "Kopieren" (Ctrl/Cmd+Shift+C) asks for the values of `{{name}}` / `{{name|default}}` (two-line fields,
   the last 40 values remembered) and copies every link as its title, in every library. The transport keeps the notes of other types in its state
   (title, type, folder, revision); a library synced before takes them from the whole feed once. Links in shared notes (Geteilt) are not followed yet.
