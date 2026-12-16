using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MatDesktop;
using MatNote.Core.Business;
using MatNote.Core.Infrastructure;
using MatNote.Core.Models;
using TrayIcon = MatNote.Tray.TrayIcon;

namespace MatNote;

/// <summary>
/// Start-up and end of MatNote.
///  - Windows: the published MatNote.exe is also its setup (RunSetupIfRequested).
///  - The look is MatDesktop's theme with MatNote's accent (DESK-02).
///  - One instance per user and data folder (MatSingleInstance, DESK-05): a second start (a double click on a note) hands
///    its files to the first one, which opens them as tabs.
///  - "Anwendung ins Tray minimieren" (TrayBehavior, off by default): off, no tray icon and closing the main window ends MatNote –
///    the notes are saved first, and a downloaded update is installed then; on, the icon in the tray (macOS: the menu bar), closing
///    the window only hides it, and a start at sign-in ("--autostart", "--tray") stays in the tray. "Beenden" there ends MatNote.
/// </summary>
public partial class App : Application
{
    /// <summary>
    /// MatNote's accent (IDENT-01): the orange of MatNote (Matthix.Apps data/inventory/MatNote.json, MatNote's app.css), white text on it reaches 4.5:1;
    /// MatDesktop derives every other accent token of light and dark from it. ThixNote had a gold accent.
    /// </summary>
    public const string Accent = "#C34F00";

    /// <summary>A start in the background: MatNote waits in the tray (with "Anwendung ins Tray minimieren" on).</summary>
    public const string TrayArgument = "--tray";

    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private MatSingleInstance? _instance;
    private MainWindow? _mainWindow;
    private TrayIcon? _trayIcon;
    private bool _mainWindowClosed;
    private bool _isExiting;

    /// <summary>The program file; shortcuts and file types point to it.</summary>
    public static string ExecutablePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MatNote");

    public static App Instance => (App)Current!;

    /// <summary>The main window (null during setup).</summary>
    public MainWindow? MainWindow => _mainWindow;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        // German or English (the system, or the setting Language): MatDesktop's texts, the windows and the core library follow this one choice.
        ApplyLanguage(LanguageForTests ?? SettingsService.Get().Language);
        MatTheme.Install(this, new MatThemeOptions(Accent) { Icon = Ui.AppIcon });
        // the menu of the program on macOS (instead of "About Avalonia"): Über MatNote = the About page, Einstellungen … = the settings page (the window comes to the front first)
        MatAppMenu.Install(this, "MatNote",
            about: () => { ShowMainWindow([]); _mainWindow?.ShowAbout(); },
            settings: () => { ShowMainWindow([]); _mainWindow?.ShowSettings(); });

        // What only MatNote has (tabs, editor, note list), after the theme so that it wins where it says something.
        Styles.Add(new StyleInclude(new Uri("avares://MatNote/App.axaml")) { Source = new Uri("avares://MatNote/Themes/MatNoteControls.axaml") });
    }

    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            return;
        }

        _desktop = desktop;
        var args = desktop.Args ?? [];

        var selfTest = Array.IndexOf(args, SelfTest.Argument);
        if (selfTest >= 0)
        {
            var report = selfTest + 1 < args.Length ? args[selfTest + 1] : Path.Combine(AppPaths.DataDirectory, "self-test.txt");
            Dispatcher.UIThread.Post(async () => EndProcess(await SelfTest.RunAsync(report)));
            return;
        }

        if (RunSetupIfRequested(args))
        {
            return;
        }

        var files = NoteFilesIn(args);
        if (!TakeSingleInstance(files))
        {
            EndProcess(0);
            return;
        }

        // the program of the old name (ThixNote) leaves its data, autostart and installation: taken over before anything reads the data folder
        if (!LegacyInstallation.TakeOver(ExecutablePath))
        {
            EndProcess(0);
            return;
        }

        Start(args, files);
    }

    /// <summary>
    /// Ends the process through the main loop. Shutting down straight from OnFrameworkInitializationCompleted (update,
    /// quiet uninstall, second instance) throws "Dispatcher shut down" because the loop has not started yet.
    /// </summary>
    private void EndProcess(int exitCode) => Dispatcher.UIThread.Post(() => _desktop?.Shutdown(exitCode));

    private void Start(string[] args, IReadOnlyList<string> files)
    {
        Dispatcher.UIThread.UnhandledException += OnUnhandledException;
        UiWatchdog.Start();
        Log.Info($"MatNote {AppInfo.Version} starting on {UpdateService.PlatformKey}");
        UpdateService.RemoveOldPackages();

        ApplyTheme(SettingsService.Get().Theme);
        SettingsService.Changed += (_, settings) => Ui.Post(() => ApplyTheme(settings.Theme));

        _mainWindow = new MainWindow();
        _mainWindow.Closed += (_, _) =>
        {
            _mainWindowClosed = true;
            ExitApplication();
        };
        _trayIcon = new TrayIcon(this, () => ShowMainWindow([]), () => ShowSettings(Pages.SettingsPage.GeneralTab), ExitApplication);
        // "Anwendung ins Tray minimieren": the icon only while it is on (Einstellungen › Allgemein changes it at once)
        TrayBehavior.ApplyTrayIcon();
        SettingsService.Changed += (_, _) => Ui.Post(TrayBehavior.ApplyTrayIcon);

        // A start at sign-in stays in the tray; without the tray it would leave nothing to see: then the window shows.
        var startHidden = (args.Contains(AutostartService.StartupArgument) || args.Contains(TrayArgument)) && files.Count == 0 && TrayBehavior.MinimizeToTray;
        if (!startHidden)
        {
            _desktop!.MainWindow = _mainWindow;
            TrayBehavior.ApplyDock(windowShown: true);
            _mainWindow.Show();
        }

        _mainWindow.Notes.ViewModel.OpenFiles(files);

        // Crashed or hung last time: say so, with the report.
        Dispatcher.UIThread.Post(() => Dialogs.ProblemReportDialog.ShowUnseen(), DispatcherPriority.Background);

        // macOS: Finder hands opened documents over as an activation; opening the app again shows the window.
        if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
        {
            activatable.Activated += (_, activation) =>
            {
                if (activation is FileActivatedEventArgs opened)
                {
                    var paths = opened.Files.Select(file => file.TryGetLocalPath()).OfType<string>().ToList();
                    Ui.Post(() => ShowMainWindow(paths));
                }
                else if (activation.Kind == ActivationKind.Reopen)
                {
                    Ui.Post(() => ShowMainWindow([]));
                }
            };
        }

        UpdateCoordinator.Start();
        SyncService.Start(); // MatCloud: only when this computer is signed in
        _ = ConnectFromLauncherAsync();
    }

    /// <summary>Installed by MatLauncher: its sign-in at MatCloud goes along (in the background; a cloud that does not answer changes nothing).</summary>
    private static async Task ConnectFromLauncherAsync()
    {
        if (await Task.Run(() => SyncService.ConnectFromLauncherAsync()) is { } account)
        {
            Ui.Post(() => MatNotification.Show(T("Mit der MatCloud verbunden", "Connected to MatCloud"),
                F("MatNote gleicht deine Notizen jetzt mit der MatCloud ab (Konto {0}, angemeldet von MatLauncher).", "MatNote now syncs your notes with MatCloud (account {0}, signed in by MatLauncher).", account),
                onClick: () => App.Instance.ShowSettings(Pages.SettingsPage.ConnectionsTab)));
        }
    }

    /// <summary>Brings the window to the front and opens the files as tabs (a second start, Finder, the tray).</summary>
    public void ShowMainWindow(IReadOnlyList<string> files)
    {
        if (_mainWindow is null || _isExiting)
        {
            return;
        }

        TrayBehavior.ApplyDock(windowShown: true);

        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _mainWindow.WindowState = WindowState.Normal;
        }

        _mainWindow.Show();
        _mainWindow.Activate();
        _mainWindow.Notes.ViewModel.OpenFiles(files);
    }

    /// <summary>The window on the screen with a tab of Einstellungen (the tray, a notification).</summary>
    public void ShowSettings(string tab)
    {
        ShowMainWindow([]);
        _mainWindow?.ShowSettings(tab);
    }

    /// <summary>The setting "Erscheinungsbild": Wie das System, Hell, Dunkel (DESK-02).</summary>
    public static void ApplyTheme(ThemeChoice theme) => MatTheme.SetAppearance(theme switch
    {
        ThemeChoice.Light => MatAppearance.Light,
        ThemeChoice.Dark => MatAppearance.Dark,
        _ => MatAppearance.System,
    });

    /// <summary>
    /// Ends MatNote (closing the window without the tray, "Beenden" in the tray): the notes and the session are saved (the window
    /// does that while it closes, also from the tray), then a downloaded update is installed when automatic updates are on – MatNote
    /// is closed anyway, nobody is interrupted.
    /// </summary>
    /// <summary>The language the tests run in, whatever the system and the settings say (set before the test app starts; else an English runner of CI starts the app in English).</summary>
    internal static string? LanguageForTests { get; set; }

    /// <summary>Sets the language of the process (null = the system); at the start, and in the tests and the snapshots.</summary>
    public static string ApplyLanguage(string? setting) => MatLanguage.Apply(setting);

    /// <summary>"Jetzt neu starten" of the setting Language: a new process waits for this one, which ends as Beenden does.</summary>
    public void Restart()
    {
        if (MatRestart.Start())
        {
            ExitApplication();
        }
    }

    public void ExitApplication()
    {
        if (_isExiting)
        {
            return;
        }

        _isExiting = true;
        UiWatchdog.Stop();
        SyncService.Stop();
        _trayIcon?.Dispose();
        if (_mainWindow is not null && !_mainWindowClosed)
        {
            _mainWindow.IsExiting = true;
            _mainWindow.Close();
        }

        var update = UpdateService.Downloaded;
        if (update is not null && SettingsService.Get().InstallUpdatesAutomatically && UpdateService.CanUpdate)
        {
            try
            {
                // Off the UI thread: its continuations must not wait for the thread that waits here.
                Task.Run(() => UpdateService.StartInstallerAsync(update, restart: false)).GetAwaiter().GetResult();
            }
            catch (Exception exception) when (exception is IOException or BusinessException or System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Log.Warning($"The waiting update could not be started: {exception.Message}");
            }
        }

        _instance?.Dispose();
        Log.Info("MatNote ended");
        _desktop?.Shutdown(0);
    }

    /// <summary>"Jetzt installieren": saves, starts the update and ends; the update opens MatNote again with its tabs.</summary>
    public async Task InstallUpdateNowAsync(DownloadedUpdate update)
    {
        _mainWindow?.Notes.ViewModel.SaveSession();
        await UpdateService.StartInstallerAsync(update, restart: true);
        _isExiting = true;
        UiWatchdog.Stop();
        SyncService.Stop();
        _trayIcon?.Dispose();
        if (_mainWindow is not null)
        {
            _mainWindow.IsExiting = true;
            _mainWindow.Close();
        }

        _instance?.Dispose();
        _desktop?.Shutdown(0);
    }

    /// <summary>
    /// The command line of SETUP-05 with the install options of SETUP-08 (InstallerOptions; a wrong value: exit code 2, nothing
    /// is installed). Windows: the published MatNote.exe is its own setup (InstallService):
    ///  - "--uninstall" (from "Installierte Apps"): the uninstall assistant, or silently with "--quiet".
    ///  - "--quiet [options]" (MatLauncher, ThixInstall, an administrator): installs without a window; "--start" starts it.
    ///  - "--update [options]" (the update, MatLauncher): installs itself silently, keeping what is not given; with "--restart"
    ///    (or "--start") it starts MatNote again.
    ///  - started anywhere else than the program folder (e.g. from Downloads): the setup assistant.
    /// Both systems: "--configure [options]" applies the options to the installed MatNote and ends (macOS: MatLauncher calls
    /// it after it copied the bundle). A development build (not single-file) runs as the application otherwise.
    /// </summary>
    private bool RunSetupIfRequested(string[] args)
    {
        SetupRequest request;
        try
        {
            request = InstallerOptions.Parse(args);
        }
        catch (BusinessException exception)
        {
            Log.Warning($"Setup arguments refused: {exception.Message}");
            Console.Error.WriteLine(exception.Message);
            EndProcess(2);
            return true;
        }

        if (request.Action == SetupAction.Configure)
        {
            var installed = OperatingSystem.IsWindows() && File.Exists(InstallService.InstalledExecutable) ? InstallService.InstalledExecutable : ExecutablePath;
            InstallerOptions.Apply(request.Choices, installed, Log.Info);
            EndProcess(0);
            return true;
        }

        return OperatingSystem.IsWindows() && RunWindowsSetup(request, args);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private bool RunWindowsSetup(SetupRequest request, string[] args)
    {
        if (request.Action == SetupAction.Uninstall)
        {
            if (request.Quiet)
            {
                if (InstallService.Uninstall(deleteUserData: false, Log.Info))
                {
                    InstallService.ScheduleProgramFolderRemoval();
                }

                EndProcess(0);
                return true;
            }

            Setup.MatNoteSetup.Run(isUninstall: true, removeProgramFolder =>
            {
                if (removeProgramFolder)
                {
                    InstallService.ScheduleProgramFolderRemoval();
                }

                EndProcess(0);
            });
            return true;
        }

        if (request.Action is SetupAction.Install or SetupAction.Update)
        {
            // "--update" also comes from ThixNote's updater (its manifest is a copy of MatNote's): its data comes over first
            var firstInstall = !InstallService.IsInstalled;
            LegacyInstallation.AdoptBeforeFirstInstall();
            var exitCode = 0;
            try
            {
                InstallService.Install(ExecutablePath, LegacyInstallation.ChoicesForFirstInstall(request.Choices), Log.Info);
                if (firstInstall)
                {
                    LegacyInstallation.AfterFirstInstall();
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException
                                                  or System.Runtime.InteropServices.COMException or System.Security.SecurityException)
            {
                Log.Error(request.Action == SetupAction.Update ? "Update failed" : "Quiet install failed", exception);
                Console.Error.WriteLine(exception.Message);
                exitCode = 1;
            }

            if ((request.Start || args.Contains(InstallService.RestartArgument)) && File.Exists(InstallService.InstalledExecutable))
            {
                InstallService.StartInstalled();
            }

            EndProcess(exitCode);
            return true;
        }

#if SINGLE_FILE
        const bool isPublishedBuild = true;
#else
        const bool isPublishedBuild = false;
#endif
        if (isPublishedBuild && !InstallService.IsInstalledExecutable(ExecutablePath) && NoteFilesIn(args).Count == 0)
        {
            LegacyInstallation.AdoptBeforeFirstInstall();
            Setup.MatNoteSetup.Run(isUninstall: false, _ => EndProcess(0));
            return true;
        }

        return false;
    }

    /// <summary>
    /// The notes named on the command line (a double click on a note, "Öffnen mit", MatNote.exe &lt;file&gt;), as full paths;
    /// what is no existing file (the setup arguments) is left out.
    /// </summary>
    internal static IReadOnlyList<string> NoteFilesIn(string[] args) =>
        args.Where(argument => !argument.StartsWith("--", StringComparison.Ordinal))
            .Select(argument =>
            {
                try
                {
                    return Path.GetFullPath(argument);
                }
                catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    return null;
                }
            })
            .OfType<string>()
            .Where(File.Exists)
            .ToList();

    /// <summary>
    /// One instance per user and data folder (MatSingleInstance, DESK-05: a named mutex and a pipe, on macOS a lock file
    /// and a socket): a second start hands its files to the first one, which opens them and comes to the front, and ends.
    /// A development run with its own MATNOTE_DATA_DIR does not meet the installed one. On Windows the setup may also ask
    /// the running instance to end (ListenForExitSignal).
    /// </summary>
    private bool TakeSingleInstance(IReadOnlyList<string> files)
    {
        _instance = CreateSingleInstance(paths => Ui.Post(() => ShowMainWindow(paths)));
        if (!_instance.TryClaim([.. files]))
        {
            Log.Info("MatNote runs already: the files were handed to it");
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            ListenForExitSignal();
        }

        return true;
    }

    /// <summary>
    /// The single instance of this user and data folder; <paramref name="secondStart"/> gets the notes a second start names
    /// (on a thread of the listener).
    /// </summary>
    internal static MatSingleInstance CreateSingleInstance(Action<IReadOnlyList<string>> secondStart)
    {
        var instance = new MatSingleInstance(AppInfo.ProductName, AppPaths.HasOverride ? AppPaths.DataDirectory : null);
        instance.SecondStart += (_, args) => secondStart(NoteFilesIn(args));
        return instance;
    }

    /// <summary>The setup asks a running MatNote to end (update, uninstall): it saves its notes and ends.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private void ListenForExitSignal()
    {
        if (AppPaths.HasOverride)
        {
            return; // a development run with its own data folder is none of the setup's business
        }

        var exitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, InstallService.ExitSignalName);
        var listener = new Thread(() =>
        {
            exitSignal.WaitOne();
            Ui.Post(() =>
            {
                Log.Info("Setup asked MatNote to end");
                ExitApplication();
            });
        })
        {
            IsBackground = true,
            Name = "MatNote exit signal listener",
        };
        listener.Start();
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled error", e.Exception);
        e.Handled = true;
        var text = e.Exception is BusinessException ? e.Exception.Message : F("{0} – Details im Protokoll ({1}).", "{0} – details in the log ({1}).", e.Exception.Message, AppPaths.LogDirectory);
        MatNotification.Show(e.Exception is BusinessException ? "MatNote" : T("Unerwarteter Fehler", "Unexpected error"), text, isWarning: true);
    }
}
