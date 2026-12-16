using System.Runtime.Versioning;
using MatDesktop;
using MatNote.Controls;
using MatNote.Core.Business;
using MatNote.Core.Infrastructure;
using MatNote.Core.Models;

namespace MatNote.Setup;

/// <summary>
/// The Windows setup of MatNote in MatDesktop's setup window (SETUP-01, SETUP-02): one window for install, update and
/// uninstall, 600 × 560, the footer with "Version x · channel" (SETUP-07). Install: Welcome (per user, no administrator
/// rights, where to: SETUP-03) → Options → Progress → Finish. Update: Welcome with the installed and the new version →
/// Progress → Finish. Uninstall: what goes and "Auch meine Einstellungen löschen" (off; the notes are never deleted) →
/// Progress → Finish (SETUP-04). The work (InstallService) runs on a background task and reports its steps.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class MatNoteSetup
{
    /// <summary>Shows the assistant; <paramref name="finished"/> gets true when the program folder has to be removed after this process ended.</summary>
    public static void Run(bool isUninstall, Action<bool> finished)
    {
        var removeProgramFolder = false;
        var isUpdate = !isUninstall && InstallService.IsInstalled;
        var source = App.ExecutablePath;
        MatSetupWindow? window = null;
        window = Create(isUninstall, isUpdate, InstallService.InstalledVersion, InstallService.ProgramFolder, async run =>
        {
            void Report(string step) => run.Progress.Report(new MatSetupReport(step, MatSetupStepState.Done));
            try
            {
                if (isUninstall)
                {
                    removeProgramFolder = await Task.Run(() => InstallService.Uninstall(run.DeleteData, Report));
                    window!.Steps[^1].Text = UninstalledText(run.DeleteData);
                }
                else
                {
                    var choices = isUpdate ? null : Choices(run.Options);
                    await Task.Run(() =>
                    {
                        InstallService.Install(source, choices, Report);
                        if (!isUpdate)
                        {
                            LegacyInstallation.AfterFirstInstall(); // ThixNote's Start menu entry would start the old program
                        }
                    });
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException
                                                  or System.Runtime.InteropServices.COMException or System.Security.SecurityException)
            {
                Log.Error(isUninstall ? "Uninstall failed" : "Setup failed", exception);
                throw new InvalidOperationException(F("{0}\n\nDetails stehen im Protokoll ({1}).", "{0}\n\nThe details are in the log ({1}).", exception.Message, AppPaths.LogDirectory), exception);
            }
        });

        window.Finished += (_, _) =>
        {
            if (window.StartNow)
            {
                InstallService.StartInstalled();
            }

            finished(removeProgramFolder);
        };
        window.Show();
        window.Activate();
    }

    /// <summary>
    /// The window for install (or update) or uninstall, with what it shows decided here once: the mode, the installed
    /// version and the program folder. <paramref name="work"/> is the work of the Install, Update or Uninstall button.
    /// The self test and the snapshots pass work that touches nothing.
    /// </summary>
    public static MatSetupWindow Create(bool isUninstall, bool isUpdate, string? installedVersion, string programFolder, Func<MatSetupRun, Task> work)
    {
        var mode = isUninstall ? MatSetupMode.Uninstall : isUpdate ? MatSetupMode.Update : MatSetupMode.Setup;
        IReadOnlyList<MatSetupStep> steps = mode switch
        {
            MatSetupMode.Uninstall =>
            [
                MatSetupStep.Uninstall(T(
                    "Programm, Startmenü-Eintrag, Desktop-Verknüpfung und Dateitypen werden entfernt. Deine Notizen bleiben in jedem Fall erhalten.",
                    "The program, the Start menu entry, the desktop shortcut and the file types are removed. Your notes are kept in any case.")),
            ],
            MatSetupMode.Update =>
            [
                MatSetupStep.Welcome(string.Empty, Note(T("Ein laufendes MatNote speichert seine Notizen und wird beendet. Deine Notizen und Einstellungen bleiben erhalten.", "A running MatNote saves its notes and quits. Your notes and settings are kept."))),
            ],
            _ =>
            [
                // SETUP-03: for the user, without administrator rights, and where to. The folder on a line of its own: wrapped
                // inside a sentence the path breaks after "C:".
                MatSetupStep.Welcome(
                    T("MatNote ist eine einfache Notiz-App: Jede Notiz ist eine normale Datei – Markdown, Text oder mit Kennwort verschlüsselt – mit Tabs wie in einem Editor.",
                        "MatNote is a simple note app: every note is an ordinary file – Markdown, text or encrypted with a password – with tabs as in an editor."),
                    Note(F("Wird für dein Benutzerkonto installiert – ohne Administratorrechte – nach\n{0}", "Installed for your user account – without administrator rights – to\n{0}", programFolder))),
                MatSetupStep.WithOptions(null, [.. Options()]),
            ],
        };

        var finish = isUninstall
            ? MatSetupStep.Finish(UninstalledText(deleteData: false), offersStart: false)
            : MatSetupStep.Finish(F(
                "MatNote {0} ist installiert. Du findest es im Startmenü; ein Doppelklick auf eine Notiz öffnet sie in MatNote.",
                "MatNote {0} is installed. You find it in the Start menu; a double click on a note opens it in MatNote.", AppInfo.Version));
        var version = isUninstall ? installedVersion ?? AppInfo.Version : AppInfo.Version;
        return new MatSetupWindow(new MatSetup(AppInfo.ProductName, version, AppInfo.Channel, mode, steps, work)
        {
            Logo = Ui.Logo,
            WordMark = Ui.WordMark(MatTokens.Type.Fs2xl),
            InstalledVersion = installedVersion ?? T("eine ältere Version", "an older version"),
            Finish = finish,
            DeleteDataText = T("Auch meine Einstellungen löschen", "Also delete my settings"),
            DeleteDataDescription = T("Einstellungen und Protokolle auf diesem Computer. Deine Notizen bleiben in jedem Fall erhalten.", "Settings and logs on this computer. Your notes are kept in any case."),
        });
    }

    /// <summary>
    /// The switches of the Options step from the install options (installer.json, SETUP-08), each on as its default: the same
    /// questions MatLauncher asks before it installs quietly. File types: key "type:.md".
    /// </summary>
    internal static IEnumerable<MatSetupOption> Options()
    {
        var config = InstallerOptions.Config;
        var first = true;
        foreach (var type in config.FileTypes)
        {
            var description = first ? T("Sonst steht MatNote für diese Dateien unter „Öffnen mit“", "Otherwise MatNote is listed for these files under “Open with”") : null;
            yield return new MatSetupOption(FileTypeKey + type.Extension, F("{0} ({1}) mit MatNote öffnen", "Open {0} ({1}) with MatNote", type.DisplayName, type.Extension), description, type.Default);
            first = false;
        }

        if (config.Autostart is { } autostart)
        {
            yield return MatSetupOption.Autostart(T("MatNote startet mit deiner Anmeldung – mit „Anwendung ins Tray minimieren“ ohne Fenster", "MatNote starts when you sign in – with “Minimize to tray” without a window")) with { IsOn = autostart.Default };
        }

        if (config.MinimizeToTray is { } tray)
        {
            yield return new MatSetupOption("tray", TrayBehavior.Title, TrayBehavior.Description, tray.Default);
        }

        if (config.DesktopShortcut is { } shortcut)
        {
            yield return MatSetupOption.DesktopShortcut(T("Ein Startmenü-Eintrag wird immer angelegt", "A Start menu entry is always created")) with { IsOn = shortcut.Default };
        }

        if (config.AutomaticUpdates is { } updates)
        {
            yield return MatSetupOption.AutomaticUpdates(T("Neue Versionen werden installiert, wenn du MatNote schließt", "New versions are installed when you close MatNote")) with { IsOn = updates.Default };
        }
    }

    /// <summary>The answers of the Options step as install choices.</summary>
    internal static InstallChoices Choices(IReadOnlyDictionary<string, bool> options) => new(
        options.TryGetValue("shortcut", out var shortcut) ? shortcut : null,
        options.TryGetValue("autostart", out var autostart) ? autostart : null,
        options.TryGetValue("updates", out var updates) ? updates : null,
        InstallerOptions.Config.FileTypes.Where(type => options.GetValueOrDefault(FileTypeKey + type.Extension)).Select(type => type.Extension).ToList(),
        options.TryGetValue("tray", out var tray) ? tray : null);

    private const string FileTypeKey = "type:";

    /// <summary>A note under the text of a step, in the tint of information.</summary>
    private static InfoBar Note(string text)
    {
        var note = new InfoBar { Margin = new Avalonia.Thickness(0) };
        note.Show(text, InfoSeverity.Info);
        return note;
    }

    private static string UninstalledText(bool deleteData) =>
        deleteData
            ? T("Programm und Einstellungen wurden entfernt. Deine Notizen sind noch da.", "The program and the settings were removed. Your notes are still there.")
            : T("Das Programm wurde entfernt. Deine Notizen und Einstellungen bleiben erhalten.", "The program was removed. Your notes and settings are kept.");
}
