using System.Net;
using System.Text.Json;
using MatCloud.Contract;
using MatNote.Core.Infrastructure;
using MatNote.Core.Models;

namespace MatNote.Core.Business;

public enum CloudState
{
    Off,
    Connecting,
    Online,
    Syncing,
    Offline,
    SignedOut,
}

/// <summary>What the cloud connection does right now (settings page, the foot of the menu).</summary>
public sealed record SyncStatus(CloudState State, string Message, DateTimeOffset? LastSync = null);

/// <summary>A sign-in at a MatNote server that waits for the browser: the code, the page that allows it.</summary>
public sealed record ServerSignIn(string ServerUrl, string DeviceName, MatNoteDeviceStart Start)
{
    public string Code => Start.UserCode;

    public string VerificationUrl => Start.VerificationUrl;
}

/// <summary>A started sign-in in the browser: the code to show and the address to open; <see cref="SyncService.FinishBrowserSignInAsync"/> waits for it.</summary>
public sealed record BrowserSignIn(string ServerUrl, string DeviceName, DeviceLinkStart Link)
{
    public string Code => Link.Code;

    public string VerificationUrl => Link.VerificationUrl;
}

/// <summary>
/// The connection to MatCloud, the cloud of the Thix apps (see <see cref="SyncContract"/>; MatNote has no module there and
/// keeps its notes in the general sync, app <see cref="CloudApps.Note"/>): signing this computer in (in the browser with a
/// code, or with user name and password) and out, and one background loop that keeps the notes the same on every computer:
///   changes of the cloud come down -> local changes go up (<see cref="NoteSync"/>) -> long poll.
/// A local change (a save, rename, new note, the trash) wakes the loop (<see cref="NotifyLocalChange"/>), a change elsewhere
/// ends the long poll. Without network the loop waits and tries again (2 s, 4 s … 60 s); a removed device (401) signs out,
/// an app the administrator switched off (403) waits. The device token is kept protected (<see cref="TokenStore"/>); the
/// password is used once and never stored. Nothing here logs a title, a text, a password or a token.
/// </summary>
public static class SyncService
{
    /// <summary>The cloud a sign-in starts with while none was used yet; a MatCloud of one's own is typed over it.</summary>
    public const string DefaultServerUrl = "https://matcloud.info";

    private const int LongPollSeconds = 25;
    private static string NotConnected => T("Nicht verbunden", "Not connected");

    private static readonly TimeSpan KickSettle = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SwitchedOffWait = TimeSpan.FromMinutes(5);
    private static readonly object Gate = new();
    private static readonly HashSet<string> Unsaved = new(EncryptionSession.PathComparer);

    private static CancellationTokenSource? _stop;
    private static CancellationTokenSource _kick = new();
    private static Task? _loop;
    private static SyncStatus _status = new(CloudState.Off, NotConnected);

    /// <summary>Raised when <see cref="Status"/> changes (any thread).</summary>
    public static event EventHandler<SyncStatus>? StatusChanged;

    /// <summary>Raised when the sync changed notes in the folder (any thread): open tabs follow, the list is read again.</summary>
    public static event EventHandler<IReadOnlyList<NoteChange>>? NotesChanged;

    public static SyncStatus Status => _status;

    public static bool IsConnected => SettingsService.Get().Cloud.IsConnected;

    /// <summary>How MatNote introduces itself to the cloud ("MatNote/1.1.42-20261117 (Windows)"); the cloud shows the version with the device.</summary>
    public static string UserAgent => $"MatNote/{AppInfo.Version} ({AppInfo.PlatformName})";

    /// <summary>Tests talk to a cloud in memory.</summary>
    internal static Func<HttpMessageHandler>? HandlerForTests { get; set; }

    /// <summary>Tests run the rounds themselves (<see cref="SyncOnceAsync"/>): no background loop after a sign-in.</summary>
    internal static bool LoopDisabledForTests { get; set; }

    // ---- signing in and out ----

    /// <summary>
    /// Signs this computer in with the user name and password of a local account of the cloud. The password is used once
    /// and never stored. Then the notes are compared with the cloud: what is new on either side goes to the other.
    /// </summary>
    public static async Task ConnectAsync(string serverUrl, string userName, string password, string deviceName, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureCloudAllowed();
        var url = NormalizeServerUrl(serverUrl);
        var device = CheckDeviceName(deviceName);
        if (string.IsNullOrWhiteSpace(userName))
        {
            throw new BusinessException(T("Bitte den Benutzernamen angeben.", "Please enter the user name."), nameof(CloudSettings.UserName));
        }

        if (string.IsNullOrEmpty(password))
        {
            throw new BusinessException(T("Bitte das Passwort angeben.", "Please enter the password."), "Password");
        }

        await DisconnectIfConnectedAsync();
        SetStatus(new SyncStatus(CloudState.Connecting, T("Verbinde …", "Connecting …")));
        DeviceLoginResponse login;
        try
        {
            using var client = CreateClient(url, null);
            login = await client.LoginAsync(new DeviceLoginRequest(userName.Trim(), password, device, AppInfo.PlatformName, AppInfo.Version, CloudApps.Note), cancellationToken);
        }
        catch (Exception exception) when (IsCloudFailure(exception, cancellationToken))
        {
            SetStatus(new SyncStatus(CloudState.Off, NotConnected));
            throw exception is CloudException { IsUnauthorized: true }
                ? new BusinessException(T("Benutzername oder Passwort stimmen nicht.", "The user name or password is wrong."), "Password")
                : Explain(exception, url);
        }
        catch (OperationCanceledException)
        {
            SetStatus(new SyncStatus(CloudState.Off, NotConnected));
            throw;
        }

        SignedIn(url, login);
    }

    /// <summary>
    /// Starts the sign-in in the browser (it works with every account of the cloud, also one of MatIdentity): the answer has
    /// the code to show and the address to open. <see cref="FinishBrowserSignInAsync"/> then waits for the confirmation.
    /// </summary>
    public static async Task<BrowserSignIn> StartBrowserSignInAsync(string serverUrl, string deviceName, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureCloudAllowed();
        var url = NormalizeServerUrl(serverUrl);
        var device = CheckDeviceName(deviceName);
        try
        {
            using var client = CreateClient(url, null);
            var link = await client.StartLinkAsync(new DeviceLinkRequest(device, AppInfo.PlatformName, AppInfo.Version, CloudApps.Note), cancellationToken);
            return new BrowserSignIn(url, device, link);
        }
        catch (Exception exception) when (IsCloudFailure(exception, cancellationToken))
        {
            throw Explain(exception, url);
        }
    }

    /// <summary>Waits until the code is confirmed in the browser and signs this computer in; cancelling ends the wait (Abbrechen).</summary>
    public static async Task FinishBrowserSignInAsync(BrowserSignIn signIn, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureCloudAllowed();
        DeviceLoginResponse login;
        try
        {
            using var client = CreateClient(signIn.ServerUrl, null);
            login = await client.WaitForLinkAsync(signIn.Link, cancellationToken);
        }
        catch (Exception exception) when (IsCloudFailure(exception, cancellationToken))
        {
            throw Explain(exception, signIn.ServerUrl);
        }

        await DisconnectIfConnectedAsync();
        SignedIn(signIn.ServerUrl, login);
    }

    /// <summary>
    /// At start: the sign-in MatLauncher left when it installed MatNote (<see cref="CloudHandoff"/>). While this computer is not connected,
    /// MatNote fetches its own token with it and is connected without the browser; the hand-over is removed when it was used or had expired, and
    /// kept when the cloud did not answer (the next start tries again). Returns the account it signed in with, or null. Never throws.
    /// </summary>
    public static async Task<string?> ConnectFromLauncherAsync(CancellationToken cancellationToken = default)
    {
        if (IsConnected || AccessPolicy.IsCloudDisabled)
        {
            CloudHandoff.Remove(CloudApps.Note);
            return null;
        }

        if (CloudHandoff.Find(CloudApps.Note) is not { } handoff)
        {
            return null;
        }

        string url;
        DeviceLoginResponse? login;
        try
        {
            url = NormalizeServerUrl(handoff.ServerUrl);
            using var client = CreateClient(url, null);
            login = await client.RedeemHandoffAsync(handoff, cancellationToken);
        }
        catch (BusinessException)
        {
            CloudHandoff.Remove(CloudApps.Note);
            return null;
        }
        catch (Exception exception) when (IsCloudFailure(exception, cancellationToken))
        {
            Log.Warning($"The sign-in of MatLauncher could not be fetched ({exception.GetType().Name}); trying again at the next start");
            return null;
        }

        CloudHandoff.Remove(CloudApps.Note);
        if (login is null || IsConnected)
        {
            Log.Info("The sign-in of MatLauncher was used or had expired");
            return null;
        }

        SignedIn(url, login);
        Log.Info("Connected with the sign-in of MatLauncher");
        return login.Account.DisplayName.Length > 0 ? login.Account.DisplayName : login.Account.UserName;
    }

    // ---- a MatNote server (docs/MATNOTE-CLIENT.md) ----

    /// <summary>
    /// The client name of this app at a MatNote server (MatNote's AppDeviceService.DesktopClient, shown as "MatNote for the desktop" under "Connected apps").
    /// ThixNote signed in as "thixnote" (AppDeviceService.OldDesktopClient): those devices keep their tokens.
    /// </summary>
    public const string MatNoteClientName = "matnote-desktop";

    /// <summary>Tests poll the sign-in without waiting its interval.</summary>
    internal static TimeSpan? ServerPollIntervalForTests { get; set; }

    /// <summary>
    /// Starts the sign-in of the open library at a MatNote server: the code the person compares in the browser (<see cref="ServerSignIn.VerificationUrl"/>
    /// opens MatNote's page that allows it). No password ever passes through MatNote.
    /// </summary>
    public static async Task<ServerSignIn> StartServerSignInAsync(string serverUrl, string deviceName, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureCloudAllowed();
        var url = NormalizeServerUrl(serverUrl);
        var device = CheckDeviceName(deviceName);
        try
        {
            using var client = CreateMatNoteClient(url, null);
            var start = await client.StartDeviceSignInAsync(MatNoteClientName, device, cancellationToken);
            return new ServerSignIn(url, device, start);
        }
        catch (CloudException exception) when (exception.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        {
            throw new BusinessException(T("Unter dieser Adresse antwortet kein MatNote, das Geräte anmelden kann (ggf. MatNote aktualisieren).", "No MatNote that can sign in devices answers at this address (update MatNote if needed)."), nameof(CloudSettings.ServerUrl));
        }
        catch (Exception exception) when (IsCloudFailure(exception, cancellationToken))
        {
            throw Explain(exception, url);
        }
    }

    /// <summary>Waits until the person allowed the code in the browser, then the open library is connected and its notes are compared with the server.</summary>
    public static async Task FinishServerSignInAsync(ServerSignIn signIn, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureCloudAllowed();
        var deadline = DateTimeOffset.UtcNow.AddSeconds(Math.Max(30, signIn.Start.ExpiresIn));
        var interval = ServerPollIntervalForTests ?? TimeSpan.FromSeconds(Math.Clamp(signIn.Start.Interval, 1, 10));
        string token;
        try
        {
            using var client = CreateMatNoteClient(signIn.ServerUrl, null);
            while (true)
            {
                if (await client.PollDeviceSignInAsync(signIn.Start.DeviceCode, cancellationToken) is { } allowed)
                {
                    token = allowed.Token;
                    break;
                }

                if (DateTimeOffset.UtcNow > deadline)
                {
                    throw new BusinessException(T("Der Code ist abgelaufen – bitte erneut anmelden.", "The code has expired – please sign in again."), nameof(CloudSettings.ServerUrl));
                }

                await Task.Delay(interval, cancellationToken);
            }
        }
        catch (Exception exception) when (IsCloudFailure(exception, cancellationToken))
        {
            throw Explain(exception, signIn.ServerUrl);
        }

        await ConnectServerAsync(signIn.ServerUrl, signIn.DeviceName, token, cancellationToken);
    }

    /// <summary>The open library connected with a token of the server: who it is (<c>me</c>), the connection saved, the token in the token store.</summary>
    internal static async Task ConnectServerAsync(string serverUrl, string deviceName, string token, CancellationToken cancellationToken = default)
    {
        MatNoteMe me;
        try
        {
            using var signedIn = CreateMatNoteClient(serverUrl, token);
            me = await signedIn.MeAsync(cancellationToken);
        }
        catch (Exception exception) when (IsCloudFailure(exception, cancellationToken))
        {
            throw Explain(exception, serverUrl);
        }

        await DisconnectIfConnectedAsync();
        var cloud = new CloudSettings
        {
            ServerUrl = serverUrl,
            UserName = me.Person.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            DisplayName = me.Person.Name,
            DeviceName = deviceName,
            DeviceId = 1,
            Kind = CloudKind.MatNote,
        };
        var protectedToken = TokenStore.Save(AccountKey(cloud), token);
        SettingsService.UpdateCloud(_ => cloud with { ProtectedToken = protectedToken });
        NoteSync.Reset();
        Log.Info($"Connected to the MatNote server at {serverUrl}");
        SetStatus(new SyncStatus(CloudState.Connecting, T("Verbunden – gleiche die Notizen ab …", "Connected – syncing the notes …")));
        if (!LoopDisabledForTests)
        {
            Start();
        }
    }

    /// <summary>MatNote's API for the open library on a server or in a MatCloud with MatNote's module (sharing, the notes shared with the person); the caller disposes it.</summary>
    internal static MatNoteClient OpenServerClient()
    {
        AccessPolicy.EnsureCloudAllowed();
        var cloud = SettingsService.Get().Cloud;
        if (!cloud.IsConnected || !SpeaksMatNote(cloud) || ReadToken(cloud) is not { } token)
        {
            if (cloud.IsConnected && OperatingSystem.IsLinux() && LinuxApp.IsKeyringLocked())
            {
                throw new BusinessException(T("Der Schlüsselbund ist gesperrt. Bitte MatNote neu starten und sein Kennwort eingeben.", "The keyring is locked. Please restart MatNote and enter its password."));
            }

            throw new BusinessException(T("Freigaben gibt es für eine Bibliothek auf einem Server – diese ist nicht mit einem Server verbunden.", "Sharing is available for a library on a server – this one is not connected to a server."));
        }

        return CreateMatNoteClient(cloud, token);
    }

    /// <summary>
    /// The library speaks MatNote's API for apps: a MatNote server, or a MatCloud that runs MatNote's module (found by the sync: `me` at /api/v1/note answers).
    /// Then its notes sync through MatNote's API, and sharing and links work as on a server.
    /// </summary>
    internal static bool SpeaksMatNote(CloudSettings cloud)
    {
        if (cloud.Kind == CloudKind.MatNote)
        {
            return true;
        }

        lock (NoteModuleByAccount)
        {
            return NoteModuleByAccount.TryGetValue(AccountKey(cloud), out var known) && known.HasModule;
        }
    }

    /// <summary>MatNote's pages in the browser: a MatNote server's own, MatNote's module in MatCloud under /Note.</summary>
    internal static string BrowserBaseOf(CloudSettings cloud)
        => cloud.Kind == CloudKind.MatNote ? cloud.ServerUrl.TrimEnd('/') : cloud.ServerUrl.TrimEnd('/') + "/Note";

    /// <summary>The server no longer knows this device (a 401 outside the loop): signed out as the loop would.</summary>
    internal static void DeviceRefused()
    {
        var cloud = SettingsService.Get().Cloud;
        Stop();
        SignedOut(cloud, T("Dieses Gerät wurde in der Cloud entfernt – bitte neu anmelden.", "This device was removed in the cloud – please sign in again."));
    }

    /// <summary>The token of a connection leaves this computer (a library that is removed).</summary>
    internal static void ForgetToken(CloudSettings cloud)
    {
        if (cloud.ServerUrl.Length > 0)
        {
            TokenStore.Delete(AccountKey(cloud));
        }
    }

    /// <summary>Signs this computer out (the cloud forgets the device); the notes stay, and so does the index for a later sign-in.</summary>
    public static async Task DisconnectAsync()
    {
        var cloud = SettingsService.Get().Cloud;
        Stop();
        if (cloud.IsConnected && await Task.Run(() => ReadToken(cloud)) is { } token)
        {
            try
            {
                // MatCloud forgets the device through its own sign-out, whichever way its notes travel
                using ISyncTransport transport = cloud.Kind == CloudKind.MatNote
                    ? new MatNoteTransport(CreateMatNoteClient(cloud, token), LibraryService.TransportStateFile, AccountKey(cloud))
                    : new CloudTransport(CreateClient(cloud.ServerUrl, token));
                await transport.LogoutAsync(CancellationToken.None);
            }
            catch (Exception exception) when (IsCloudFailure(exception, CancellationToken.None))
            {
                Log.Warning($"Logout at the cloud failed ({exception.GetType().Name}); signing out locally");
            }
        }

        Forget(cloud);
        SetStatus(new SyncStatus(CloudState.Off, NotConnected));
    }

    /// <summary>The address as it is stored: http(s), "https://" added when missing, no trailing slash.</summary>
    public static string NormalizeServerUrl(string? serverUrl)
    {
        if (string.IsNullOrWhiteSpace(serverUrl))
        {
            throw new BusinessException(T("Bitte die Adresse angeben.", "Please enter the address."), nameof(CloudSettings.ServerUrl));
        }

        try
        {
            return MatCloudClient.NormalizeServerUrl(serverUrl);
        }
        catch (UriFormatException)
        {
            throw new BusinessException(T("Das ist keine gültige Adresse (z. B. https://matcloud.info).", "That is not a valid address (e.g. https://matcloud.info)."), nameof(CloudSettings.ServerUrl));
        }
    }

    // ---- the loop ----

    /// <summary>Starts the background loop when this computer is signed in (and the cloud is allowed).</summary>
    public static void Start()
    {
        var cloud = SettingsService.Get().Cloud;
        if (!cloud.IsConnected || AccessPolicy.IsCloudDisabled)
        {
            SetStatus(new SyncStatus(CloudState.Off, AccessPolicy.IsCloudDisabled ? T("Durch Richtlinie deaktiviert", "Turned off by policy") : NotConnected));
            return;
        }

        lock (Gate)
        {
            if (_loop is { IsCompleted: false })
            {
                return;
            }

            _stop = new CancellationTokenSource();
            var token = _stop.Token;
            _loop = Task.Run(() => RunAsync(token), token);
        }
    }

    public static void Stop()
    {
        Task? loop;
        lock (Gate)
        {
            _stop?.Cancel();
            _stop = null;
            _kick.Cancel();
            loop = _loop;
            _loop = null;
        }

        try
        {
            loop?.Wait(TimeSpan.FromSeconds(3));
        }
        catch (AggregateException)
        {
        }
    }

    /// <summary>"Jetzt synchronisieren", or the network is back: sync now instead of waiting.</summary>
    public static void Kick()
    {
        lock (Gate)
        {
            _kick.Cancel();
        }
    }

    /// <summary>A note was saved, created, renamed or put into the trash here: sync soon (nothing happens when not connected).</summary>
    internal static void NotifyLocalChange()
    {
        if (IsConnected)
        {
            Kick();
        }
    }

    /// <summary>
    /// MatNote moved a note (rename, protect, unprotect): it keeps its key in the cloud. <paramref name="unprotected"/>: the
    /// person removed the protection – the next push of the note says so (MatCloud keeps a protected note protected otherwise).
    /// </summary>
    internal static void NoteMoved(string oldPath, string newPath, bool unprotected = false)
    {
        var cloud = SettingsService.Get().Cloud;
        if (!cloud.IsConnected)
        {
            return;
        }

        try
        {
            NoteSync.Moved(AccountKey(cloud), oldPath, newPath, unprotected);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Warning($"Sync: a move could not be noted ({exception.GetType().Name}); it is found by its content");
        }

        Kick();
    }

    /// <summary>
    /// The editor tells which notes are open with changes it has not saved yet: the sync never writes, moves or deletes such a
    /// note – a change of the cloud for it waits until it is saved (and then becomes a conflict copy where both changed).
    /// </summary>
    public static void SetUnsavedChanges(string path, bool hasUnsavedChanges)
    {
        var full = Path.GetFullPath(path);
        lock (Unsaved)
        {
            if (hasUnsavedChanges)
            {
                Unsaved.Add(full);
            }
            else
            {
                Unsaved.Remove(full);
            }
        }
    }

    internal static bool HasUnsavedChanges(string path)
    {
        var full = Path.GetFullPath(path);
        lock (Unsaved)
        {
            return Unsaved.Contains(full);
        }
    }

    /// <summary>One round without the long poll (tests): what the loop does, with its handling of 401 and 403.</summary>
    internal static async Task SyncOnceAsync(CancellationToken cancellationToken = default)
    {
        var cloud = SettingsService.Get().Cloud;
        var token = ReadToken(cloud) ?? throw new InvalidOperationException("This computer is not connected.");
        try
        {
            using var transport = await CreateTransportAsync(cloud, token, cancellationToken);
            await RoundAsync(transport, AccountKey(cloud), cancellationToken);
            SetStatus(new SyncStatus(CloudState.Online, T("Synchronisiert", "Synced"), AppClock.Now));
        }
        catch (CloudException exception) when (exception.IsUnauthorized)
        {
            SignedOut(cloud, T("Dieses Gerät wurde in der Cloud entfernt – bitte neu anmelden.", "This device was removed in the cloud – please sign in again."));
        }
        catch (CloudException exception) when (exception.IsForbidden)
        {
            SetStatus(new SyncStatus(CloudState.Offline, exception.Message, _status.LastSync));
        }
    }

    /// <summary>Tests start disconnected and with nothing in memory.</summary>
    internal static void ResetForTests()
    {
        Stop();
        NoteSync.Reset();
        lock (Unsaved)
        {
            Unsaved.Clear();
        }

        _status = new SyncStatus(CloudState.Off, NotConnected);
        ForgetNoteModules();
    }

    /// <summary>The snapshots show a state without a cloud (null: not connected again).</summary>
    internal static void ShowStatusForSnapshot(SyncStatus? status) => SetStatus(status ?? new SyncStatus(CloudState.Off, NotConnected));

    private static async Task RunAsync(CancellationToken stopToken)
    {
        var delay = TimeSpan.FromSeconds(2);
        while (!stopToken.IsCancellationRequested)
        {
            CancellationToken kickToken;
            lock (Gate)
            {
                if (_kick.IsCancellationRequested)
                {
                    _kick.Dispose();
                    _kick = new CancellationTokenSource();
                }

                kickToken = _kick.Token;
            }

            var cloud = SettingsService.Get().Cloud;
            var token = ReadToken(cloud);
            if (cloud.IsConnected && token is null && OperatingSystem.IsLinux() && await LinuxApp.WaitForKeyringAsync(stopToken,
                    () => SetStatus(new SyncStatus(CloudState.Offline, T("Schlüsselbund gesperrt – zum Entsperren die App neu starten", "Keyring locked – restart the app to unlock it"), _status.LastSync))))
            {
                continue; // still signed in: a computer that signs in without a password has a closed keyring
            }

            if (!cloud.IsConnected || token is null)
            {
                SignedOut(cloud, T("Der Zugang zur Cloud fehlt – bitte neu anmelden.", "Access to the cloud is missing – please sign in again."));
                return;
            }

            var wait = delay;
            var settleOnly = false;
            try
            {
                using var transport = await CreateTransportAsync(cloud, token, stopToken);
                SetStatus(_status with { State = CloudState.Syncing, Message = T("Synchronisiere …", "Syncing …") });
                var account = AccountKey(cloud);
                await RoundAsync(transport, account, stopToken);
                SetStatus(new SyncStatus(CloudState.Online, T("Synchronisiert", "Synced"), AppClock.Now));
                delay = TimeSpan.FromSeconds(2);

                using var waitToken = CancellationTokenSource.CreateLinkedTokenSource(stopToken, kickToken);
                await transport.WaitAsync(NoteSync.LastRevision(account), LongPollSeconds, waitToken.Token);
                continue;
            }
            catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
            {
                return;
            }
            catch (OperationCanceledException) when (kickToken.IsCancellationRequested)
            {
                (wait, settleOnly) = (KickSettle, true); // a local change: a moment for the next saves, then the next round
            }
            catch (CloudException exception) when (exception.IsUnauthorized)
            {
                SignedOut(cloud, T("Dieses Gerät wurde in der Cloud entfernt – bitte neu anmelden.", "This device was removed in the cloud – please sign in again."));
                return;
            }
            catch (CloudException exception) when (exception.IsForbidden)
            {
                Log.Warning("Sync: the cloud refused MatNote (403)");
                SetStatus(new SyncStatus(CloudState.Offline, exception.Message, _status.LastSync));
                wait = SwitchedOffWait;
            }
            catch (Exception exception) when (IsCloudFailure(exception, stopToken))
            {
                Log.Warning($"Sync: {exception.GetType().Name}: {exception.Message}");
                SetStatus(new SyncStatus(CloudState.Offline, exception is CloudException ? exception.Message : T("Cloud nicht erreichbar – neuer Versuch folgt", "Cloud not reachable – trying again soon"), _status.LastSync));
                delay = TimeSpan.FromSeconds(Math.Min(60, delay.TotalSeconds * 2));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The notes folder could not be read or written (or something unforeseen): the loop goes on. The message of a file
                // error names the note, so only its kind and where it came from go into the log.
                Log.Warning($"Sync: {exception.GetType().Name} {exception.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}");
                SetStatus(new SyncStatus(CloudState.Offline, T("Der Notizordner ließ sich nicht abgleichen – neuer Versuch folgt", "The notes folder could not be synced – trying again soon"), _status.LastSync));
                delay = TimeSpan.FromSeconds(Math.Min(60, delay.TotalSeconds * 2));
            }

            try
            {
                // A kick ends the waiting after an error at once; after a kick it only lets the next saves gather.
                using var waitToken = settleOnly ? CancellationTokenSource.CreateLinkedTokenSource(stopToken) : CancellationTokenSource.CreateLinkedTokenSource(stopToken, KickToken());
                await Task.Delay(wait, waitToken.Token);
            }
            catch (OperationCanceledException) when (!stopToken.IsCancellationRequested)
            {
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>The token a kick cancels from now on (a fresh one when the last kick has been taken).</summary>
    private static CancellationToken KickToken()
    {
        lock (Gate)
        {
            if (_kick.IsCancellationRequested)
            {
                _kick.Dispose();
                _kick = new CancellationTokenSource();
            }

            return _kick.Token;
        }
    }

    /// <summary>changes of the cloud come down (and those that waited for an editor) -> local changes go up.</summary>
    private static async Task RoundAsync(ISyncTransport client, string account, CancellationToken cancellationToken)
    {
        Publish(NoteSync.RetryDeferred(account));
        await PullAsync(client, account, cancellationToken);
        await PushAsync(client, account, cancellationToken);
    }

    private static async Task PullAsync(ISyncTransport client, string account, CancellationToken cancellationToken)
    {
        while (true)
        {
            var since = NoteSync.LastRevision(account);
            var changes = await client.GetChangesAsync(since, SyncContract.MaxBatchSize, cancellationToken);
            Publish(NoteSync.ApplyRemote(account, changes.Items, changes.Latest));
            if (!changes.HasMore || changes.Items.Count == 0)
            {
                return;
            }
        }
    }

    private static async Task PushAsync(ISyncTransport client, string account, CancellationToken cancellationToken)
    {
        for (var round = 0; round < 50; round++)
        {
            var pending = NoteSync.PendingChanges(account, SyncContract.MaxBatchSize);
            if (pending.Count == 0)
            {
                return;
            }

            try
            {
                var response = await client.PushAsync(new SyncPushRequest(pending.Select(item => item.Item).ToList()), cancellationToken);
                Publish(NoteSync.ConfirmPushed(account, pending, response));
            }
            catch (CloudException exception) when (exception.StatusCode == HttpStatusCode.BadRequest)
            {
                // The cloud refuses a whole push for one item it does not take: push one by one, so that one note never
                // holds up the others; the refused one stays on this computer only (until it changes again).
                await PushOneByOneAsync(client, account, pending, cancellationToken);
            }
        }
    }

    private static async Task PushOneByOneAsync(ISyncTransport client, string account, List<PendingItem> pending, CancellationToken cancellationToken)
    {
        foreach (var item in pending)
        {
            try
            {
                var response = await client.PushAsync(new SyncPushRequest([item.Item]), cancellationToken);
                Publish(NoteSync.ConfirmPushed(account, [item], response));
            }
            catch (CloudException exception) when (exception.StatusCode == HttpStatusCode.BadRequest)
            {
                Log.Warning($"Sync: the cloud refused item {item.Item.Key} ({exception.Field ?? "no field"}); it stays on this computer");
                NoteSync.KeepLocalOnly(account, item);
            }
        }
    }

    private static void Publish(List<NoteChange> changes)
    {
        if (changes.Count > 0)
        {
            NotesChanged?.Invoke(null, changes);
        }
    }

    private static void SignedIn(string url, DeviceLoginResponse login)
    {
        var cloud = new CloudSettings
        {
            ServerUrl = url,
            UserName = login.Account.UserName,
            DisplayName = login.Account.DisplayName,
            DeviceName = login.Account.DeviceName,
            DeviceId = login.DeviceId,
        };
        var protectedToken = TokenStore.Save(AccountKey(cloud), login.Token);
        SettingsService.UpdateCloud(_ => cloud with { ProtectedToken = protectedToken });
        NoteSync.Reset();
        Log.Info($"Connected to MatCloud at {url} as device {login.DeviceId}");
        SetStatus(new SyncStatus(CloudState.Connecting, T("Verbunden – gleiche die Notizen ab …", "Connected – syncing the notes …")));
        if (!LoopDisabledForTests)
        {
            Start();
        }
    }

    private static async Task DisconnectIfConnectedAsync()
    {
        if (IsConnected)
        {
            await DisconnectAsync();
        }
    }

    private static string CheckDeviceName(string? deviceName)
    {
        var name = string.IsNullOrWhiteSpace(deviceName) ? AppInfo.MachineName : deviceName.Trim();
        if (name.Length > CloudContract.MaxDeviceNameLength)
        {
            throw new BusinessException(F("Der Gerätename ist zu lang (höchstens {0} Zeichen).", "The device name is too long (at most {0} characters).", CloudContract.MaxDeviceNameLength), nameof(CloudSettings.DeviceName));
        }

        return name;
    }

    /// <summary>The message of the cloud at its field (user name, password, device name), or "not reachable" at the address.</summary>
    private static BusinessException Explain(Exception exception, string url)
    {
        if (exception is not CloudException cloud)
        {
            return new BusinessException(F("Die Cloud ist unter {0} nicht erreichbar.", "The cloud can’t be reached at {0}.", url), nameof(CloudSettings.ServerUrl));
        }

        var field = cloud.Field?.ToLowerInvariant() switch
        {
            "username" => nameof(CloudSettings.UserName),
            "password" => "Password",
            "devicename" => nameof(CloudSettings.DeviceName),
            _ => cloud.StatusCode == HttpStatusCode.NotFound ? nameof(CloudSettings.ServerUrl) : null,
        };
        return new BusinessException(cloud.Message, field);
    }

    /// <summary>The cloud answered with an error, could not be reached or took too long (and nobody cancelled on purpose).</summary>
    private static bool IsCloudFailure(Exception exception, CancellationToken cancellationToken) =>
        exception is CloudException or HttpRequestException or JsonException or UriFormatException
        || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    private static MatCloudClient CreateClient(string serverUrl, string? token) => new(serverUrl, token, UserAgent, HandlerForTests?.Invoke());

    /// <summary>
    /// What the items travel through for this connection: a MatNote server's API; a MatCloud that runs MatNote's module the same API at /api/v1/note (its old
    /// notes moved into MatNote, their keys from `legacy-ids`, so the index stays); any other MatCloud its general sync.
    /// </summary>
    private static async Task<ISyncTransport> CreateTransportAsync(CloudSettings cloud, string token, CancellationToken cancellationToken)
        => cloud.Kind == CloudKind.MatNote || await HasNoteModuleAsync(cloud, token, cancellationToken)
            ? new MatNoteTransport(CreateMatNoteClient(cloud, token), LibraryService.TransportStateFile, AccountKey(cloud))
            : new CloudTransport(CreateClient(cloud.ServerUrl, token));

    /// <summary>A MatCloud without MatNote's module is asked again after this time (it may get the module meanwhile); one with it never goes back.</summary>
    internal static readonly TimeSpan NoteModuleRecheck = TimeSpan.FromMinutes(10);

    private static readonly Dictionary<string, (bool HasModule, DateTimeOffset Asked)> NoteModuleByAccount = [];

    /// <summary>
    /// Does this MatCloud run MatNote's module? `me` at /api/v1/note: an answer = yes; any refusal (404 of an older MatCloud, the app switched off, anything
    /// else) = no – the general sync then answers as it always did (a 401 signs out there). A cloud out of reach stays the sync's error.
    /// </summary>
    private static async Task<bool> HasNoteModuleAsync(CloudSettings cloud, string token, CancellationToken cancellationToken)
    {
        var account = AccountKey(cloud);
        lock (NoteModuleByAccount)
        {
            if (NoteModuleByAccount.TryGetValue(account, out var known) && (known.HasModule || AppClock.Now - known.Asked < NoteModuleRecheck))
            {
                return known.HasModule;
            }
        }

        bool hasModule;
        try
        {
            using var client = CreateMatNoteClient(cloud, token);
            await client.MeAsync(cancellationToken);
            hasModule = true;
        }
        catch (CloudException)
        {
            hasModule = false;
        }

        lock (NoteModuleByAccount)
        {
            NoteModuleByAccount[account] = (hasModule, AppClock.Now);
        }

        if (hasModule)
        {
            Log.Info("MatCloud runs MatNote's module: the notes sync through MatNote's API");
        }

        return hasModule;
    }

    /// <summary>Tests: every MatCloud is asked again.</summary>
    internal static void ForgetNoteModules()
    {
        lock (NoteModuleByAccount)
        {
            NoteModuleByAccount.Clear();
        }
    }

    private static MatNoteClient CreateMatNoteClient(string serverUrl, string? token) => new(serverUrl, token, UserAgent, HandlerForTests?.Invoke());

    private static MatNoteClient CreateMatNoteClient(CloudSettings cloud, string token)
        => new(cloud.ServerUrl, token, UserAgent, HandlerForTests?.Invoke(), cloud.Kind == CloudKind.MatNote ? MatNoteClient.ApiPath : MatNoteClient.CloudApiPath);

    private static void SignedOut(CloudSettings cloud, string message)
    {
        Log.Warning("Sync: signed out");
        Forget(cloud);
        SetStatus(new SyncStatus(CloudState.SignedOut, message));
    }

    private static void Forget(CloudSettings cloud)
    {
        if (cloud.ServerUrl.Length > 0)
        {
            TokenStore.Delete(AccountKey(cloud));
        }

        SettingsService.UpdateCloud(current => new CloudSettings { ServerUrl = current.ServerUrl, UserName = current.UserName, DeviceName = current.DeviceName, Kind = current.Kind });
    }

    private static string? ReadToken(CloudSettings cloud) =>
        cloud.IsConnected ? TokenStore.Read(AccountKey(cloud), cloud.ProtectedToken) : null;

    /// <summary>user@server (a MatNote server: matnote:user@server): the Keychain entry and the account the sync index belongs to.</summary>
    internal static string AccountKeyOf(CloudSettings cloud) => AccountKey(cloud);

    private static string AccountKey(CloudSettings cloud) => cloud.Kind == CloudKind.MatNote ? $"matnote:{cloud.UserName}@{cloud.ServerUrl}" : $"{cloud.UserName}@{cloud.ServerUrl}";

    private static void SetStatus(SyncStatus status)
    {
        if (status == _status)
        {
            return;
        }

        _status = status;
        StatusChanged?.Invoke(null, status);
    }
}
