using ThixNote.Core.Infrastructure;

namespace ThixNote.Core.Business;

/// <summary>
/// A small library of made-up notes (two folders, Markdown, plain text, a protected note) for the snapshots of the README,
/// the UI tests and the self test – never real notes. Times are relative to <see cref="AppClock"/>, so a pinned clock gives
/// the same pictures every day. Only ever written into a test or temporary folder.
/// </summary>
public static class SampleNotes
{
    /// <summary>The password of the protected sample note.</summary>
    public const string Password = "demo";

    public static string Plan => T(@"Arbeit\Projektplan Q1.md", @"Work\Project plan Q1.md");
    public static string Shopping => T(@"Privat\Einkaufsliste.txt", @"Personal\Shopping list.txt");
    public static string Secret => T("Zugangsdaten WLAN.txts", "Wi-Fi access.txts");

    /// <summary>Writes the sample notes into <paramref name="folder"/> (created if needed) and returns their paths by their keys.</summary>
    public static IReadOnlyDictionary<string, string> Create(string folder)
    {
        var now = AppClock.Now.LocalDateTime;
        var paths = new Dictionary<string, string>();
        Directory.CreateDirectory(Path.Combine(folder, T("Arbeit", "Work")));
        Directory.CreateDirectory(Path.Combine(folder, T("Privat", "Personal")));

        void Note(string relative, string content, double hoursAgo)
        {
            var path = Path.Combine(folder, relative.Replace('\\', Path.DirectorySeparatorChar));
            File.WriteAllText(path, content.Replace("\r\n", "\n"));
            File.SetLastWriteTime(path, now.AddHours(-hoursAgo));
            paths[relative] = path;
        }

        Note(Plan, T("""
            Ziel: **Version 2.0** bis Ende März ausliefern.

            ## Meilensteine

            | Woche | Thema | Status |
            |---|---|---|
            | 2 | Konzept abstimmen | erledigt |
            | 5 | Prototyp | in Arbeit |
            | 9 | Beta für das Team | offen |
            | 12 | Release | offen |

            ## Nächste Schritte

            - [x] Budget freigeben lassen
            - [x] Kick-off mit allen Beteiligten
            - [ ] Testplan schreiben
            - [ ] Release-Notes vorbereiten

            > Nächste Abstimmung: Donnerstag, 10 Uhr.
            """, """
            Goal: ship **version 2.0** by the end of March.

            ## Milestones

            | Week | Topic | Status |
            |---|---|---|
            | 2 | Agree on the concept | done |
            | 5 | Prototype | in progress |
            | 9 | Beta for the team | open |
            | 12 | Release | open |

            ## Next steps

            - [x] Get the budget approved
            - [x] Kick-off with everyone involved
            - [ ] Write the test plan
            - [ ] Prepare the release notes

            > Next meeting: Thursday, 10 am.
            """), 0.4);
        Note(T(@"Arbeit\Meeting 12.11.md", @"Work\Meeting Nov 12.md"), T("""
            - Feedback zum Prototyp sammeln
            - Termine für die Beta festlegen
            - *Aufgabe:* Folien bis Freitag
            """, """
            - Collect feedback on the prototype
            - Set the dates for the beta
            - *Task:* slides by Friday
            """), 26);
        Note(T(@"Arbeit\Ideen Newsletter.md", @"Work\Newsletter ideas.md"), T("""
            1. Rückblick auf das Quartal
            2. Tipps & Tricks
            3. Vorschau auf neue Funktionen
            """, """
            1. A look back at the quarter
            2. Tips & tricks
            3. A preview of new features
            """), 75);
        Note(Shopping, T("Milch\nBrot\nÄpfel\nKaffee\nHaferflocken\nTomaten\n", "Milk\nBread\nApples\nCoffee\nOats\nTomatoes\n"), 3);
        Note(T(@"Privat\Rezept Linsensuppe.md", @"Personal\Lentil soup recipe.md"), T("""
            **Zutaten:** 250 g rote Linsen, 1 Zwiebel, 2 Karotten, 1 l Gemüsebrühe, Kreuzkümmel

            1. Zwiebel und Karotten anschwitzen
            2. Linsen und Brühe dazugeben, 20 Minuten köcheln
            3. Pürieren, mit Zitrone abschmecken
            """, """
            **Ingredients:** 250 g red lentils, 1 onion, 2 carrots, 1 l vegetable stock, cumin

            1. Sweat the onion and carrots
            2. Add the lentils and stock, simmer for 20 minutes
            3. Purée, season with lemon
            """), 50);
        Note(T(@"Privat\Urlaub Norwegen.md", @"Personal\Norway trip.md"), T("""
            - Fähre buchen
            - Regenjacke nicht vergessen
            - Route: Bergen → Geirangerfjord → Ålesund
            """, """
            - Book the ferry
            - Don’t forget the rain jacket
            - Route: Bergen → Geirangerfjord → Ålesund
            """), 140);
        Note(T("Lesestoff.md", "Reading list.md"), T("- Artikel über Markdown\n- Buchtipp von Anna\n", "- Article about Markdown\n- Book tip from Anna\n"), 200);

        var secret = Path.Combine(folder, Secret);
        File.WriteAllBytes(secret, NoteEncryption.Encrypt(T("WLAN Gäste\nKennwort: Sommer-2026\n", "Wi-Fi guests\nPassword: Summer-2026\n"), Password));
        File.SetLastWriteTime(secret, now.AddHours(-8));
        paths[Secret] = secret;
        return paths;
    }
}
