using Avalonia;
using Avalonia.Controls;
using MatDesktop;
using MatNote.Core.Infrastructure;

namespace MatNote;

internal static class Program
{
    /// <summary>
    /// One program for everything (App decides): the application and - on Windows - its setup. Closing the main window ends
    /// MatNote (App.ExitApplication saves the notes first) – unless "Anwendung ins Tray minimieren" is on (TrayBehavior): then it
    /// only hides, and "Beenden" in the tray ends it.
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        // after "Jetzt neu starten" of the setting Language: wait until the previous process has ended
        args = MatDesktop.MatRestart.WaitForPrevious(args);
        // First of all: no error ends MatNote without a report (and on Windows a message box).
        var isSnapshot = args.Contains(Snapshot.Argument);
        ProblemReports.Install(showMessageBox: !args.Contains(SelfTest.Argument) && !isSnapshot);

        // The self test and the snapshots work in a fresh folder of their own (before anything reads the data folder).
        if (args.Contains(SelfTest.Argument) || isSnapshot)
        {
            Environment.SetEnvironmentVariable(AppPaths.DataDirectoryVariable,
                Path.Combine(Path.GetTempPath(), isSnapshot ? "matnote-snapshot" : "matnote-self-test", Guid.NewGuid().ToString("N")));
        }

        // The snapshots draw the windows headless: no screen, no single-instance check, no update check.
        if (isSnapshot)
        {
            return Snapshot.Run(args);
        }

        // A Mac opens no window while its display sleeps (Avalonia cannot start): the start waits until somebody wakes it.
        MatDesktop.MatDisplay.WaitUntilOn(args);
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }

    /// <summary>Also used by the XAML previewer.</summary>
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .UseMatFonts()
            // "Anwendung ins Tray minimieren" on: it starts in the menu bar only, the Dock shows it while its window is open (TrayBehavior);
            // off (the default): an ordinary app in the Dock. These options also give the program's menu its own items in German (ausblenden,
            // beenden …) instead of UseMatAppMenu, whose own MacOSPlatformOptions would undo ShowInDock (the last With of a type wins)
            .With(new MacOSPlatformOptions
            {
                ShowInDock = !Core.Business.SettingsService.Get().MinimizeToTray,
                DisableDefaultApplicationMenuItems = true,
            })
            .With(new Win32PlatformOptions { OverlayPopups = true })
            .LogToTrace();
}
