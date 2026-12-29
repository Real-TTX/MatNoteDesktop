<p align="center"><img src="assets/logo/matnote-wordmark.svg" alt="MatNote" width="420"></p>

# MatNote Desktop

**Varianten:** [MatNote](https://github.com/Real-TTX/MatNote) (Web-App und Server, Haupt-Repo) · MatNote Desktop (dieses Repo, Windows, macOS und Linux)

Die Desktop-App von MatNote: eine bewusst einfache Notiz-App für Windows und macOS (C#, Avalonia mit MatDesktop). Bis 1.1 hieß sie **ThixNote**. Jede Notiz ist eine normale Datei. Aufgebaut wie Notepad: die Tabs in der Titelleiste, darunter die Formatierungsleiste, der Text und die Statusleiste. Daneben eine kleine Notizbibliothek, die in der Kompaktansicht ganz verschwindet. Aufbau, Setup und Updates folgen ThixClip und den Desktop-Regeln von MatDesign (DESK, SETUP).

![MatNote mit Notizbibliothek und Editor](docs/images/main-notes-light.png)

## Screenshots

| Markdown-Vorschau | Dunkel |
|---|---|
| ![Vorschau einer Notiz mit Tabelle und Aufgaben](docs/images/main-preview-light.png) | ![MatNote im dunklen Erscheinungsbild](docs/images/main-notes-dark.png) |

| Kompaktansicht wie Notepad | Kennwortgeschützte Notiz |
|---|---|
| ![Kompaktansicht: Tabs in der Titelleiste, Formatierungsleiste, Text, Statusleiste](docs/images/main-compact-light.png) | ![Gesperrte .txts-Notiz mit Kennwortabfrage](docs/images/main-locked-light.png) |

| Einstellungen | Setup (Windows) |
|---|---|
| ![Einstellungen mit Autostart, „Anwendung ins Tray minimieren“, Erscheinungsbild, Notizordner, Kompaktansicht, Zeilenumbruch und Textgröße](docs/images/main-settings-light.png) | ![Optionen des Setups](docs/images/setup-options-light.png) |

| Server verbinden | Verbunden |
|---|---|
| ![Einstellungen › Verbindungen: die geöffnete Bibliothek wird im Browser an einem MatNote-Server angemeldet, darunter die Bibliotheken](docs/images/main-settings-connections-code-light.png) | ![Einstellungen › Verbindungen: die geöffnete Bibliothek ist mit dem Server verbunden, Status und zuletzt synchronisiert](docs/images/main-settings-connections-light.png) |

Alle Bilder in [`docs/images`](docs/images) gibt es hell und dunkel. Sie entstehen mit `MatNote --snapshot` aus Beispielnotizen.

## Installation

Fertige Builds liegen unter [Releases](https://github.com/Real-TTX/MatNoteDesktop/releases):

- **Windows:** `MatNoteSetup.exe` installiert MatNote für dein Benutzerkonto, ohne Administratorrechte, nach `%LocalAppData%\Programs\MatNote`. Die Exe ist zugleich ihr eigenes Setup: Starten heißt installieren oder aktualisieren, „Installierte Apps“ ruft die Deinstallation auf.
- **macOS:** `MatNote-macOS-arm64.dmg` (Apple Silicon) oder `MatNote-macOS-x64.dmg` (Intel) öffnen und MatNote in „Programme“ ziehen.
- **Linux** (x64): `MatNote-linux-x64.tar.gz` entpacken und `./install.sh` starten – ohne Root-Rechte; `./install.sh --remove` entfernt es wieder.
- Oder über **MatLauncher**, der die Thix-Apps installiert und aktuell hält.

**Ohne Fenster** (MatLauncher, ThixInstall, Skripte, Intune) – die Optionen des Setups als Argumente (MatDesign SETUP-05/08;
was angeboten wird, steht in `src/MatNote.Core/installer.json` und im Update-Manifest unter `installer`):

| Befehl | Wirkung |
|---|---|
| `MatNoteSetup.exe --quiet [Optionen] [--start]` | installiert ohne Fenster; `--start` startet MatNote danach |
| `MatNoteSetup.exe --update [Optionen] [--restart]` | installiert oder aktualisiert still, mit `--restart` (oder `--start`) startet MatNote danach |
| `MatNote --configure [Optionen]` | wendet nur die Optionen auf das installierte MatNote an (Windows und macOS, dort nach dem Kopieren der App) |
| `MatNote.exe --uninstall [--quiet]` | deinstalliert, auch die Dateitypen; die Notizen bleiben immer erhalten |

| Option | Standard |
|---|---|
| `--desktop-shortcut=yes\|no` | `no` (ein Startmenü-Eintrag entsteht immer; nur Windows) |
| `--autostart=yes\|no` | `no` (startet mit der Anmeldung – mit „Anwendung ins Tray minimieren“ ohne Fenster) |
| `--automatic-updates=yes\|no` | `yes` (installiert wird beim Schließen von MatNote) |
| `--minimize-to-tray=yes\|no` | `no` („Anwendung ins Tray minimieren“, siehe unten) |
| `--file-types=.md,.txt,.txts\|none\|default` | `.md` und `.txts` öffnen mit MatNote, `.txt` nicht |

Für alle drei Dateitypen steht MatNote unter „Öffnen mit“; die gewählten öffnet ein Doppelklick in MatNote (Windows pro
Benutzer ohne Administratorrechte, macOS über Launch Services). Eine Wahl, die du selbst unter „Öffnen mit › Immer“ getroffen
hast, lässt Windows bestehen. Nicht angegebene Optionen: bei der Erstinstallation der Standard, bei einem Update bleibt es, wie
es ist. Eine unbekannte Option, ein falscher Wert oder ein Dateityp, den MatNote nicht öffnet, bricht mit Exit-Code 2 ab, ohne
etwas zu installieren. Eine Datei als Argument (`MatNote.exe Notiz.md`) öffnet sie als Tab, auch im schon laufenden MatNote.

**Anwendung ins Tray minimieren** (Einstellungen › Allgemein, Standard: aus): Aus ist MatNote ein gewöhnliches Programm –
kein Symbol im Infobereich, das Fenster zu schließen beendet MatNote (die Notizen sind gespeichert). An liegt MatNote im
Infobereich der Taskleiste bzw. in der Menüleiste („MatNote öffnen“, „Einstellungen …“, „Beenden“), Schließen blendet das
Fenster nur aus, der Autostart startet ohne Fenster, und auf dem Mac steht MatNote nur im Dock, solange sein Fenster offen ist.
Tray-Standard (entschieden 13.12.2026): Tray aus, Autostart bleibt Installationsoption mit Standard aus; fehlt der Wert in
settings.json, gilt der Standard (keine Migration). Das Verhalten auf dem Mac ist ungetestet.

### Updates

Jeder Kanal hat ein mitlaufendes Release: `release-channel` (Branch `main`) und `nightly-channel` (Branch `dev`). Darin liegt `matnote-update.json` mit Version, Build-Nummer und SHA-256 jedes Pakets. MatNote prüft kurz nach dem Start und danach alle 6 Stunden, lädt eine neue Version im Hintergrund und prüft die Prüfsumme.

**Installiert wird beim Schließen von MatNote**, nie mitten beim Schreiben (mit „Anwendung ins Tray minimieren“ beim „Beenden“ im Tray-Menü). Wer nicht warten will, nimmt „Jetzt installieren und neu starten“ unter Einstellungen › Updates; MatNote öffnet danach wieder mit allen Tabs. Lokale Builds aktualisieren sich nie selbst.

Administratoren können per Richtlinie eingreifen: Windows `HKLM\SOFTWARE\Policies\MatNote` (DWORD 1), macOS Konfigurationsprofil `info.schmoldt.matnote.desktop`:

- `LockConfiguration` sperrt die Einstellungen.
- `DisableCloud` schaltet die Synchronisierung mit MatCloud ab: keine Notiz verlässt den Computer.
- `DisableUpdates` schaltet die Updates ab.

## So funktioniert es

- **Notizen sind normale Dateien** in `Dokumente/MatNote` (in den Einstellungen änderbar). Der Dateiname ist der Titel, Unterordner sind Ordner. Es gibt keine Datenbank.
  - `.md`: Markdown (Standard für neue Notizen)
  - `.txt`: reiner Text
  - `.txts`: mit Kennwort verschlüsselt (AES-256-GCM, Schlüssel per PBKDF2-SHA256 mit 600 000 Iterationen)
- **Der Titel steht im Tab, nicht im Text.** Umbenennen geht mit F2 oder einem Doppelklick auf den Tab. Eine neue Notiz heißt nach ihrer ersten Zeile, bis du sie selbst umbenennst.
- **Aufgebaut wie Notepad:** Die Tabs stehen in der Titelleiste, direkt darunter die Formatierungsleiste, dann nur der Text, unten die Statusleiste mit Zeile, Spalte, Wörtern, Zeichen, Typ und Zoom. Die Suche steht über der Notizliste.
  - Die Formatierungsleiste bietet Überschrift, Fett, Kursiv, Durchgestrichen, Listen, Aufgaben, Link und Code. Bei `.txt` ist sie ausgegraut. Wird der Editor schmal, rückt sie zusammen.
- **Kompaktansicht** (Strg+Umschalt+K, „Mehr“-Menü oder Einstellungen; unter 900 px Fensterbreite immer): MatNote ist dann Notepad, nur Logo und Tabs in der Titelleiste, Formatierungsleiste, Text und Statusleiste. Das Menü verschwindet, die Notizliste öffnet sich über dem Editor (Strg+F oder das Seitenleisten-Symbol). MatNote merkt sich die Ansicht.
- **Wie Notepad nutzbar:** Doppelklick auf `.txts`, `.md` oder `.txt` öffnet die Datei in MatNote. Läuft MatNote schon, kommt sie als neuer Tab ins offene Fenster. Drag & Drop geht auch.
- **Tabs** werden beim nächsten Start wiederhergestellt. Verschlüsselte Tabs sind dann wieder gesperrt.
- **Kennwortschutz:** Eine `.txts` fragt im Tab nach dem Kennwort. Das Kennwort selbst wird nie gespeichert, nur der abgeleitete Schlüssel bleibt im Arbeitsspeicher, solange die Notiz entsperrt ist.
- Außerdem: automatisches Speichern, Favoriten, Ordner, Suche über alle Notizen, Markdown-Vorschau, Export als Markdown, HTML oder Text, Erscheinungsbild hell, dunkel oder wie das System. Löschen verschiebt in den Papierkorb.

### Tastenkürzel (macOS: ⌘ statt Strg)

| Kürzel | Aktion |
|---|---|
| Strg+N / Strg+T | Neue Notiz (neuer Tab) |
| Strg+O | Datei öffnen |
| Strg+S | Speichern (passiert auch automatisch) |
| Strg+W | Tab schließen |
| Strg+Tab / Strg+Umschalt+Tab | Nächster / vorheriger Tab |
| F2 | Notiz umbenennen |
| Strg+F / Strg+K | Suchen |
| Strg+E | Vorschau / Bearbeiten |
| Strg+B / Strg+I | Fett / Kursiv |
| Strg+D | Favorit |
| Strg+Umschalt+C | Notiz kopieren (fragt nach den Werten von `{{Platzhaltern}}`) |
| Strg+L | Verschlüsselte Notiz sperren |
| Strg+Plus / Strg+Minus / Strg+0 | Text größer / kleiner / Originalgröße |
| Strg+1 / Strg+2 / Strg+3 | Alle Notizen / Favoriten / Geteilt (Bibliothek auf einem Server) |
| Strg+Umschalt+L | Notizliste ein- und ausblenden |
| Strg+Umschalt+B | Menü einklappen |
| Strg+Umschalt+K | Kompaktansicht ein und aus |
| Strg+, | Einstellungen |

## Bibliotheken und Verbindungen

Deine Notizen liegen in **Bibliotheken**, jede in einem eigenen Notizordner. Eine Bibliothek liegt nur auf diesem Computer, auf einem **Server** (einem eigenen MatNote, z. B. `https://notes.example.com`) oder in **MatCloud**. Abgeglichen wird die geöffnete Bibliothek.

- **Einstellungen › Verbindungen** zeigt oben die geöffnete Bibliothek. Liegt sie nur hier, bietet MatNote „Server verbinden“ und „Mit MatCloud synchronisieren“ an, beide mit Anmeldung im Browser (MatCloud auch mit Benutzername und Passwort). „Trennen“ beendet den Abgleich, die Notizen bleiben hier und auf dem Server.
- Darunter stehen alle Bibliotheken: „Öffnen“, „Umbenennen“, „Trennen“ (die Bibliothek verschwindet aus MatNote, ihr Ordner und ihre Notizen bleiben). „Neue Bibliothek …“ fragt nach Name, Ordner (er folgt dem Namen, z. B. „MatNote Arbeit“ neben dem Notizordner) und wo die Notizen liegen. Auf einem Server oder in MatCloud folgt die Anmeldung gleich darunter.
- Mit mehr als einer Bibliothek steht die geöffnete in der Titelleiste vor den Tabs. Ein Klick listet die anderen. Beim Wechsel werden alle Tabs gespeichert, die Tabs der verlassenen Bibliothek schließen sich.
- Auf einem Server kommen Notizen vom Typ Markdown, Text und Geschützt als `.md`, `.txt` und `.txts` herunter. Andere Typen (Rich Text, Word, Excel, PDF, Dateien) bleiben auf dem Server: Sie stehen mit einer Weltkugel in der Liste und öffnen sich im Browser.

## Links und Platzhalter

| Links unter dem Text | Verlinkte Notizen eingeblendet |
|---|---|
| ![Eine Notiz mit Links zu zwei anderen; unter dem Text stehen die verlinkten Notizen, in der Liste ein Word-Dokument vom Server](docs/images/main-links-light.png) | ![Die Vorschau mit den verlinkten Notizen nach ihrem Absatz](docs/images/main-links-preview-light.png) |

| Notiz verlinken | Werte einsetzen |
|---|---|
| ![Notiz verlinken: Suche über die Notizen der Bibliothek](docs/images/dialog-note-link-light.png) | ![Werte einsetzen: ein Feld je Platzhalter, vor dem Kopieren](docs/images/dialog-parameters-light.png) |

- **Links zu Notizen** schreibt MatNote wie MatNote: `[Titel](note:42)`. In einer Bibliothek auf einem Server oder in MatCloud tippst du `[[` (oder den Knopf „Notiz verlinken“), suchst und nimmst die Notiz mit Enter. Ein Link öffnet seine Notiz als Tab: mit Strg+Klick im Text, mit einem Klick in der Vorschau oder unter dem Text („Verlinkt:“). Eine Notiz, die hier keine Datei ist (ein anderer Typ, eine geteilte), öffnet sich im Browser. Eine Notiz, die noch nicht abgeglichen ist, lässt sich noch nicht verlinken.
- **Verlinkte Notizen einblenden** („Mehr“-Menü, MatNote merkt es sich) setzt wie MatNote die verlinkten Notizen nach ihrem Absatz in den Text, jede einmal, bis zu drei Ebenen tief – in der Vorschau und beim Kopieren. So wird aus Bausteinen ein ganzer Prompt.
- **Platzhalter:** `{{name}}` oder `{{name|Vorgabe}}` im Text. „Kopieren“ (Strg+Umschalt+C, der Knopf über dem Editor) fragt nach den Werten – vorgeschlagen wird, was du zuletzt eingetragen hast – und kopiert die Notiz mit ihnen; Links stehen in der Kopie als ihr Titel. Das geht in jeder Bibliothek.

## Freigeben (Bibliothek auf einem Server oder in MatCloud)

| Geteilt | Freigeben |
|---|---|
| ![Geteilt: links die Ordner und Notizen, die andere mit dir teilen, rechts eine Notiz von Bea zum Bearbeiten](docs/images/main-shared-light.png) | ![Freigeben: eine Person mit ihrem Anmeldenamen, ein Link mit Passwort und letztem Tag](docs/images/dialog-share-light.png) |

Liegt die geöffnete Bibliothek auf einem MatNote-Server oder in einer MatCloud mit MatNote (dort unter `/Note`), teilt MatNote wie MatNote im Browser:

- **Freigeben:** der Knopf über dem Editor teilt die offene Notiz, „Ordner freigeben“ über der Liste den gezeigten Ordner. Eine Person nennst du mit ihrem Anmeldenamen, genau so geschrieben – MatNote zeigt nie eine Liste von Personen. Sie darf lesen oder bearbeiten. Ein Link geht ohne Konto, auf Wunsch mit Passwort, letztem Tag und ohne Herunterladen; er wird gleich kopiert.
- **Geteilt › Mit mir geteilt** (Strg+3): was andere mit dir teilen, Ordner als Baum. Eine Notiz öffnet sich rechts und speichert sich wie ein Tab (Strg+S oder nach einer kurzen Pause). Hat sie inzwischen jemand anders geändert, wird nichts überschrieben; deine Fassung bleibt stehen. Notizen anderer werden nie Dateien in deinem Notizordner. Rich Text, Word und geschützte Notizen öffnen sich im Browser.
- **Geteilt › Von mir geteilt:** alles, was du teilst – Link kopieren, Freigabe bearbeiten, beenden.

## Sync mit MatCloud

Mit MatCloud, der Cloud der Thix-Apps (selbst betrieben, Docker), sind deine Notizen auf allen PCs und Macs gleich – und im Browser unter `/Note` deiner MatCloud: lesen (Markdown als Seite), suchen, schreiben, umbenennen, verschieben, löschen; geschützte Notizen werden nur im Browser mit ihrem Kennwort geöffnet. MatNote legt seine Notizen in der allgemeinen Synchronisierung von MatCloud ab (App `note`); die Seiten im Browser (Modul `MatCloud.Apps.Note`) lesen und schreiben dieselben Einträge. „Im Browser öffnen“ in Einstellungen › Verbindungen führt dorthin.

**Verbinden:** Einstellungen › Verbindungen (Strg+, und dann der Tab „Verbindungen“, oder unten im Menü „Verbinden“), dort „Mit MatCloud synchronisieren“.

1. Die Adresse steht schon da (`https://matcloud.info`; nur ändern, wenn du eine eigene MatCloud betreibst). Den Namen dieses Geräts prüfen.
2. **Im Browser anmelden:** MatNote zeigt einen Code groß an und öffnet die Anmeldeseite der Cloud. Dort anmelden (mit Passwort oder über MatIdentity), den Code vergleichen und bestätigen. MatNote verbindet sich dann von selbst; „Abbrechen“ beendet das Warten.
3. Oder **mit Benutzername und Passwort** eines lokalen Kontos der Cloud. Das Passwort wird nur für die Anmeldung gebraucht und nie gespeichert.

Gespeichert wird nur ein Geräte-Token, geschützt für dein Benutzerkonto (Windows: DPAPI, macOS: Schlüsselbund). In der Cloud unter „Geräte“ lässt sich der Computer jederzeit entfernen; MatNote meldet sich dann ab. „Trennen“ in den Einstellungen tut dasselbe von hier aus, die Notizen auf dem Computer bleiben.

**Was abgeglichen wird:**

- Jede Notiz (`.md`, `.txt`, `.txts`) ist ein Eintrag mit einem festen Schlüssel: Inhalt, Umbenennen und Verschieben in einen anderen Ordner kommen auf den anderen Geräten an, auch wenn du die Datei im Explorer oder Finder verschiebst. Ordner kommen mit, auch leere.
- **Kennwortgeschützte Notizen (`.txts`) gehen nur verschlüsselt** in die Cloud, Byte für Byte wie die Datei. Die Cloud sieht ihren Text nie, entsperrt wird mit demselben Kennwort auf jedem Gerät.
- Gelöschte Notizen landen auf den anderen Geräten im Papierkorb, nicht im Nichts.
- **Konflikt:** Wurde eine Notiz hier und auf einem anderen Gerät geändert, bleiben beide. Die Fassung aus der Cloud behält den Namen, die von hier liegt daneben als „Titel (Konflikt Gerätename).md“ und wird als eigene Notiz abgeglichen.
- Eine Notiz, die in einem Tab ungespeicherte Änderungen hat, wird nie angefasst. Ihre Änderung aus der Cloud wartet, bis du speicherst. Offene Tabs folgen einer Umbenennung von anderswo und zeigen den neuen Text.
- Beim ersten Verbinden gehen alle Notizen dieses Computers hoch und alle aus der Cloud kommen herunter. Notizen, die es auf beiden Seiten schon gleich gab, werden zusammengeführt statt verdoppelt.
- MatNote gleicht im Hintergrund ab: sofort nach dem Speichern, und Änderungen anderer Geräte kommen innerhalb von Sekunden (Long Poll). Ohne Netz wartet es und versucht es wieder. Der Stand steht unten im Menü und unter Einstellungen › Verbindungen („Jetzt synchronisieren“).
- Wählst du einen anderen Notizordner, wird dieser mit der Cloud abgeglichen wie beim ersten Verbinden.

## Umstieg von ThixNote

MatNote hieß bis 1.1 ThixNote (Repository `Real-TTX/ThixNote`, jetzt `Real-TTX/MatNoteDesktop`).

- Eine installierte ThixNote aktualisiert sich wie gewohnt: Ihr Update ist MatNote. Unter Windows startet ihr Updater `MatNoteSetup.exe`, unter macOS legt er MatNote an die Stelle von ThixNote.app, und MatNote benennt sich beim ersten Start in MatNote.app um.
- MatNote übernimmt einmal den Datenordner von ThixNote: Einstellungen, Bibliotheken, Anmeldungen an Server und MatCloud, Sync-Stände. Kein neues Anmelden, kein neuer Abgleich.
- Die Notizen bleiben, wo sie sind. Lagen sie im Standardordner `Dokumente/ThixNote`, trägt MatNote diesen Ordner fest ein. Neue Installationen nehmen `Dokumente/MatNote`.
- Autostart, Desktop-Verknüpfung, automatische Updates, Tray und die Dateitypen von ThixNote gelten für MatNote weiter. Danach entfernt MatNote ThixNote: Programm, Verknüpfungen, Eintrag unter „Installierte Apps“, Dateitypen, unter macOS ThixNote.app und den LaunchAgent.
- Im MatLauncher heißt die App jetzt MatNote (ID `matnote`). Eine dort als ThixNote installierte Version erkennt er nicht mehr, sie wird über ihr eigenes Update zu MatNote.

## Umstieg von QuickNote

MatNote hieß davor QuickNote. Das alte Repository wird nicht weitergeführt.

- Beim ersten Start übernimmt MatNote die Einstellungen aus `AppData/QuickNote` und verschiebt `Dokumente/QuickNote` nach `Dokumente/MatNote`. Favoriten und offene Tabs zeigen danach auf die neuen Pfade. Ein selbst gewählter Notizordner bleibt, wo er ist.
- Das Setup entfernt eine alte QuickNote-Installation (Programmdateien, Verknüpfungen, Registry-Einträge). Die Notizen bleiben dabei unberührt.
- Verschlüsselte `.txts`-Dateien behalten ihre Formatkennung `QNSEC1` und lassen sich weiter öffnen.
- QuickNote hatte noch keine Updates: Die erste MatNote-Version muss einmal von Hand installiert werden.

## Aufbau

| Projekt | Inhalt |
|---|---|
| `src/MatNote.Core` | Modelle, Business-Layer (statische Klassen: `NoteLibrary`, `NoteContent`, `NoteEncryption`, `AccessGuard`, `NoteExporter`, `SettingsService`, `AccessPolicy`, `SyncService`, `NoteSync`, `InstallService`, `UpdateService`, `QuickNoteMigration` …), Infrastruktur (`AppPaths`, `AppInfo`, `SettingsStore`, `SyncIndex`, `TokenStore`, `Log`, `ProblemReports`) |
| `src/MatNote.Core/MatCloud` | Kopie des Vertrags von MatCloud (`MatCloud.Contract`: Routen, DTOs, `MatCloudClient`), wird hier nie bearbeitet |
| `src/MatNote` | Avalonia-App mit MatDesktop: Hauptfenster, Seiten (Notizen, Einstellungen, Über), Dialoge, Setup, Selbsttest, Snapshots |
| `src/MatNote/MatDesktop` | Kopie des Desktop-Toolkits aus MatDesign, wird hier nie bearbeitet |
| `tests/MatNote.Tests` | Business-Layer, Installation an Testorten, Update-Regeln, Oberfläche headless |
| `tools/IconGen` | Erzeugt PNG, ICO und ICNS aus den Logo-SVGs |
| `scripts/` | `package-macos.sh` (App-Bundle, Update-Zip, DMG), `Capture-Window.ps1` (Screenshot eines echten Fensters) |

## Bauen

```bash
dotnet build MatNote.slnx
dotnet test tests/MatNote.Tests
dotnet run --project src/MatNote
```

- Eigene Instanz mit eigenen Einstellungen und Notizen, ohne die echten anzufassen: Umgebungsvariable `MATNOTE_DATA_DIR=<ordner>` setzen (Notizen liegen dann in `<ordner>/Notizen`).
- Windows-Build wie in der CI: `dotnet publish src/MatNote -c Release -r win-x64 -o publish`. Ergebnis ist eine getrimmte Single-File-Exe von etwa 35 MB. Mit `publish\MatNote.exe --self-test bericht.txt` prüft sie sich selbst.
- Bilder für README und MatDesign: `dotnet run --project src/MatNote -- --snapshot docs/images`.
- Icons neu erzeugen: `dotnet run --project tools/IconGen -- .`
- Neuer Vertrag von MatCloud: `node ../MatCloud/tools/contract-copy.js src/MatNote.Core` (ein Test prüft die Kopie gegen `matcloud.version`).

## Versionierung

| Kanal | Branch | Format | Beispiel |
|---|---|---|---|
| Release | `main` | `<major>.<minor>.<build>-<builddate>` | `1.1.42-20261116` |
| Nightly | `dev` | `nightly-<build>-<builddate>` | `nightly-42-20261116` |
| Local | alles andere | `local-<builddate>` | `local-20261116` |

`major.minor` steht in `Directory.Build.props`, die Build-Nummer ist die Laufnummer der GitHub-Action `desktop`. Der Update-Check vergleicht sie.

## Hinweise

- macOS: Das DMG ist nur ad-hoc signiert (kein Apple-Developer-Konto). Beim ersten Start Rechtsklick auf die App und „Öffnen“ wählen.
- Windows: Setup und Exe sind nicht signiert. SmartScreen kann beim ersten Start nachfragen.
- Abstürze und Hänger landen als Bericht im Protokollordner und werden beim nächsten Start angezeigt.
