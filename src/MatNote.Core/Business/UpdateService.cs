using System.Diagnostics;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using MatNote.Core.Infrastructure;
using MatNote.Core.Models;

namespace MatNote.Core.Business;

/// <summary>One downloadable file of a version (Windows setup, zipped Mac app).</summary>
public sealed record UpdatePackage(
    [property: JsonPropertyName("file")] string File,
    [property: JsonPropertyName("sha256")] string Sha256);

/// <summary>
/// The manifest CI publishes next to the packages in the rolling release of a channel (SETUP-06).
/// <see cref="Setup"/>/<see cref="Sha256"/> are the Windows setup; <see cref="Packages"/> holds one package per platform
/// ("win-x64", "osx-arm64", "osx-x64").
/// </summary>
public sealed record UpdateManifest(
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("channel")] string Channel,
    [property: JsonPropertyName("buildNumber")] int BuildNumber,
    [property: JsonPropertyName("setup")] string Setup,
    [property: JsonPropertyName("sha256")] string Sha256,
    [property: JsonPropertyName("publishedAt")] DateTimeOffset PublishedAt,
    [property: JsonPropertyName("packages")] Dictionary<string, UpdatePackage>? Packages = null);

/// <summary>What a check found. <paramref name="CanInstall"/>: MatNote can install the update itself; false: the person downloads it from the release page.
/// <paramref name="HasFailed"/>: it was tried before, and the build that runs is still the older one.</summary>
public sealed record UpdateCheckResult(bool IsUpdateAvailable, string Message, UpdateManifest? Manifest = null, bool CanInstall = true, bool HasFailed = false);

/// <summary>A downloaded update whose checksum is right: it waits for MatNote to close (or for "Jetzt installieren").</summary>
public sealed record DownloadedUpdate(UpdateManifest Manifest, string PackagePath);

/// <summary>
/// Over-the-air updates from GitHub releases. Each channel has one rolling release whose files every build replaces:
/// "release-channel" (branch main) and "nightly-channel" (branch dev). A build only looks at its own channel; local builds
/// never update themselves.
///
/// MatNote is an editor: it never replaces itself while somebody writes. An update is downloaded and checked (SHA-256)
/// first; it is installed when MatNote closes (automatic updates) or right away when the user asks for it – then MatNote
/// starts again with its tabs ("--restart").
///
/// Windows: the package is the new MatNote.exe itself, started with "--update" (InstallService): it ends a running
/// MatNote, replaces the program file and, with "--restart", starts MatNote again.
/// macOS: the package is the zipped MatNote.app; a small script replaces the bundle once MatNote has ended and, on
/// request, opens it again. The notes and settings stay as they are on both.
/// </summary>
public static class UpdateService
{
    public const string ManifestFileName = "matnote-update.json";

    /// <summary>The Windows program started by an update installs itself silently (InstallService).</summary>
    public const string WindowsUpdateArgument = "--update";

    /// <summary>With the update: start MatNote again afterwards.</summary>
    public const string RestartArgument = "--restart";

    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);

    private static HttpClient Http = CreateHttpClient();
    private static Func<bool> _canReplaceProgram = CanReplaceProgram;
    private static Action<string>? _startForTests;

    public static DateTimeOffset? LastCheck { get; private set; }

    public static UpdateCheckResult? LastResult { get; private set; }

    /// <summary>The update that is downloaded and waits to be installed (null: none).</summary>
    public static DownloadedUpdate? Downloaded { get; private set; }

    /// <summary>The package name of this platform: win-x64, osx-arm64 or osx-x64.</summary>
    public static string PlatformKey { get; } =
        (OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux") + "-" +
        (RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64");

    public static string ReleaseTag(string channel) => $"{channel}-channel";

    public static string ManifestUrl(string channel) =>
        $"https://github.com/{AppInfo.Repository}/releases/download/{ReleaseTag(channel)}/{ManifestFileName}";

    public static string ReleasePageUrl(string channel) =>
        $"https://github.com/{AppInfo.Repository}/releases/tag/{ReleaseTag(channel)}";

    /// <summary>A Mac app only updates itself as an app bundle (not when started with "dotnet run").</summary>
    public static bool CanUpdate => !AppInfo.IsLocalBuild && !AccessPolicy.AreUpdatesDisabled && !LauncherLink.IsManaged &&
                                    (OperatingSystem.IsWindows() || (OperatingSystem.IsMacOS() && MacAppBundle.Current is not null) ||
                                     (OperatingSystem.IsLinux() && LinuxApp.Current is not null));

    /// <summary>
    /// Whether an update may be installed without asking: MatNote can replace itself, and this build was not tried before. Nobody asks between the check and the
    /// restart: a MatNote that comes back as the old build would else download the same package again, end itself again, and so on.
    /// </summary>
    public static bool MayInstallAutomatically(UpdateManifest manifest) => _canReplaceProgram() && !WasAttempted(manifest);

    /// <summary>The installation of this build was started and the build that runs is still older: it failed.</summary>
    private static bool WasAttempted(UpdateManifest manifest)
    {
        try
        {
            return File.Exists(AttemptMarker) && File.ReadAllText(AttemptMarker).Trim() == Attempt(manifest);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Before the installation starts: whatever stops it leaves the old build, which finds this line again.</summary>
    private static void RememberAttempt(UpdateManifest manifest)
    {
        Directory.CreateDirectory(AppPaths.DataDirectory);
        File.WriteAllText(AttemptMarker, Attempt(manifest));
    }

    private static string Attempt(UpdateManifest manifest) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{manifest.Channel} {manifest.BuildNumber}");

    /// <summary>Beside the settings and not in the update folder, which may be emptied at a start.</summary>
    private static string AttemptMarker => Path.Combine(AppPaths.DataDirectory, "update-attempt");

    public static async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureUpdatesAllowed();
        if (AppInfo.IsLocalBuild)
        {
            return Remember(new UpdateCheckResult(false, T("Lokaler Build – keine automatischen Updates.", "Local build – no automatic updates.")));
        }

        try
        {
            var manifest = await Http.GetFromJsonAsync<UpdateManifest>(ManifestUrl(AppInfo.Channel), cancellationToken);
            if (manifest is null)
            {
                return Remember(new UpdateCheckResult(false, T("Update-Information ist leer.", "The update information is empty.")));
            }

            if (!IsNewer(manifest, AppInfo.Channel, AppInfo.BuildNumber))
            {
                return Remember(new UpdateCheckResult(false, T("MatNote ist aktuell.", "MatNote is up to date.")));
            }

            return Remember(PackageFor(manifest, PlatformKey) is null
                ? new UpdateCheckResult(false, F("Version {0} gibt es noch nicht für dieses System ({1}).", "Version {0} is not available for this system yet ({1}).", manifest.Version, PlatformKey))
                : Available(manifest));
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            Log.Warning($"Update check failed: {exception.Message}");
            return Remember(new UpdateCheckResult(false, T("Update-Prüfung fehlgeschlagen – keine Verbindung zu GitHub?", "Update check failed – no connection to GitHub?")));
        }
    }

    private static UpdateCheckResult Available(UpdateManifest manifest)
    {
        if (!_canReplaceProgram())
        {
            return new UpdateCheckResult(true, DownloadText(manifest), manifest, CanInstall: false);
        }

        var hasFailed = WasAttempted(manifest);
        return new UpdateCheckResult(true, hasFailed
            ? F("Version {0} ließ sich nicht installieren. Neuer Versuch oder Download von GitHub.", "Version {0} couldn’t be installed. Try again or download it from GitHub.", manifest.Version)
            : F("Version {0} ist verfügbar.", "Version {0} is available.", manifest.Version), manifest, HasFailed: hasFailed);
    }

    /// <summary>MatNote.app lies where this person may not write: they replace it by hand.</summary>
    private static string DownloadText(UpdateManifest manifest) =>
        F("Version {0} ist da: von GitHub laden und MatNote in „Programme“ ziehen.", "Version {0} is out: download it from GitHub and drag MatNote to Applications.", manifest.Version);

    private static bool CanReplaceProgram() => !OperatingSystem.IsMacOS() || MacAppBundle.CanReplace(MacAppBundle.Current, MacAppBundle.IsWritable);

    /// <summary>Same channel and a higher build number (build numbers only grow).</summary>
    public static bool IsNewer(UpdateManifest manifest, string channel, int buildNumber) =>
        string.Equals(manifest.Channel, channel, StringComparison.OrdinalIgnoreCase) && manifest.BuildNumber > buildNumber;

    /// <summary>The package of a platform; Windows falls back to the setup fields of the manifest.</summary>
    public static UpdatePackage? PackageFor(UpdateManifest manifest, string platformKey)
    {
        if (manifest.Packages?.TryGetValue(platformKey, out var package) == true)
        {
            return package;
        }

        return platformKey.StartsWith("win-", StringComparison.Ordinal) && manifest.Setup.Length > 0
            ? new UpdatePackage(manifest.Setup, manifest.Sha256)
            : null;
    }

    /// <summary>Downloads the package of this platform and checks its SHA-256; it then waits in <see cref="Downloaded"/>.</summary>
    public static async Task<DownloadedUpdate> DownloadAsync(UpdateManifest manifest, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureUpdatesAllowed();
        if (!_canReplaceProgram())
        {
            throw new BusinessException(DownloadText(manifest)); // before anything is downloaded
        }

        // every build replaces the package of the rolling channel: the manifest of an earlier check may name one that is gone
        manifest = await FreshManifestAsync(manifest, cancellationToken);
        if (Downloaded is { } waiting && waiting.Manifest.BuildNumber == manifest.BuildNumber && File.Exists(waiting.PackagePath))
        {
            return waiting;
        }

        var package = PackageFor(manifest, PlatformKey);
        if (package is null || !IsSafeFileName(package.File))
        {
            throw new BusinessException(T("Die Update-Information ist ungültig.", "The update information is invalid."));
        }

        Directory.CreateDirectory(AppPaths.UpdateDirectory);
        var packagePath = Path.Combine(AppPaths.UpdateDirectory, package.File);
        var url = $"https://github.com/{AppInfo.Repository}/releases/download/{ReleaseTag(manifest.Channel)}/{package.File}";

        using (var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? 0;
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var target = File.Create(packagePath);
            var buffer = new byte[81920];
            long received = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                received += read;
                if (total > 0)
                {
                    progress?.Report((double)received / total);
                }
            }
        }

        // Hashing runs off the calling (UI) thread.
        var hash = await Task.Run(() => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(packagePath))), cancellationToken);
        if (!string.Equals(hash, package.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(packagePath);
            // replaced by a newer build while it downloaded: that one (its build number is higher, so this ends)
            if (await NewerManifestAsync(manifest, cancellationToken) is { } newer)
            {
                return await DownloadAsync(newer, progress, cancellationToken);
            }

            throw new BusinessException(T("Das heruntergeladene Update ist beschädigt (Prüfsumme stimmt nicht).", "The downloaded update is damaged (checksum does not match)."));
        }

        Log.Info($"Update {manifest.Version} downloaded and checked");
        return Downloaded = new DownloadedUpdate(manifest, packagePath);
    }

    /// <summary>
    /// Starts the installation of a downloaded update. The caller ends MatNote right afterwards: the setup waits for it
    /// (Windows) or the bundle is replaced once it has ended (macOS). <paramref name="restart"/>: MatNote opens again.
    /// </summary>
    public static async Task StartInstallerAsync(DownloadedUpdate update, bool restart)
    {
        AccessPolicy.EnsureUpdatesAllowed();
        if (!File.Exists(update.PackagePath))
        {
            Downloaded = null;
            throw new BusinessException(T("Das Update ist nicht mehr da. Bitte erneut nach Updates suchen.", "The update is gone. Please check for updates again."));
        }

        Log.Info($"Starting update to {update.Manifest.Version} (restart: {restart})");
        RememberAttempt(update.Manifest);
        if (_startForTests is not null)
        {
            _startForTests(update.PackagePath);
            return;
        }

        if (OperatingSystem.IsLinux())
        {
            LinuxApp.StartReplacement(update.PackagePath, AppPaths.UpdateDirectory, Path.Combine(AppPaths.LogDirectory, "update.log"), restart ? "--restart" : null);
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            await Task.Run(() =>
            {
                if (OperatingSystem.IsMacOS())
                {
                    MacAppBundle.StartReplacement(update.PackagePath, reopen: restart); // unpacking takes a moment
                }
            });
            return;
        }

        // Windows checks a freshly downloaded, unsigned program (Defender / SmartScreen) inside CreateProcess: off the UI thread.
        var started = Stopwatch.StartNew();
        var arguments = restart ? $"{WindowsUpdateArgument} {RestartArgument}" : WindowsUpdateArgument;
        await Task.Run(() => Process.Start(new ProcessStartInfo(update.PackagePath, arguments)
        {
            UseShellExecute = false,
            WorkingDirectory = AppPaths.UpdateDirectory,
        })?.Dispose());
        if (started.Elapsed > TimeSpan.FromSeconds(2))
        {
            Log.Info($"Starting the update took {started.Elapsed.TotalSeconds:0} s (virus scan of the new program)");
        }
    }

    /// <summary>Removes packages of earlier updates (at start: the new version runs, its setup is no longer needed).</summary>
    public static void RemoveOldPackages()
    {
        try
        {
            if (Directory.Exists(AppPaths.UpdateDirectory))
            {
                Directory.Delete(AppPaths.UpdateDirectory, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Old update packages could not be removed: {exception.Message}");
        }
    }

    /// <summary>
    /// The manifest of the channel as it is now when it names a newer build for this system than <paramref name="manifest"/>, else
    /// <paramref name="manifest"/>. The rolling release puts every build under the same address and replaces the package there; the manifest
    /// of the last check may be hours old, and its checksum no longer matches the package: every update then failed with "Prüfsumme stimmt
    /// nicht" until the next check 6 hours later (the same as in the launcher, 6 December 2026). A manifest that cannot be read now leaves
    /// <paramref name="manifest"/>.
    /// </summary>
    internal static async Task<UpdateManifest> FreshManifestAsync(UpdateManifest manifest, CancellationToken cancellationToken) =>
        await NewerManifestAsync(manifest, cancellationToken) ?? manifest;

    /// <summary>The manifest of the channel now when it names a newer build than <paramref name="manifest"/> with a package for this system; else null.</summary>
    internal static async Task<UpdateManifest?> NewerManifestAsync(UpdateManifest manifest, CancellationToken cancellationToken)
    {
        try
        {
            var now = await Http.GetFromJsonAsync<UpdateManifest>(ManifestUrl(manifest.Channel), cancellationToken);
            if (now is not null && IsNewer(now, manifest.Channel, manifest.BuildNumber) && PackageFor(now, PlatformKey) is not null)
            {
                Log.Info($"Update {manifest.Version} was replaced by {now.Version} in the channel: downloading that one");
                return now;
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or System.Text.Json.JsonException ||
                                          exception is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            Log.Warning($"The update manifest could not be read again: {exception.Message}");
        }

        return null;
    }

    /// <summary>Tests answer the requests of the updater themselves (a rolling channel with a new build); disposing restores the client.</summary>
    internal static IDisposable UseHttpHandlerForTests(HttpMessageHandler handler)
    {
        var before = Http;
        Http = new HttpClient(handler);
        return new HttpRestore(before);
    }

    /// <summary>Tests see which package would start instead of starting it, and say whether MatNote may replace itself; disposing restores both.</summary>
    internal static IDisposable UseInstallerForTests(Action<string> start, bool canReplaceProgram = true)
    {
        _startForTests = start;
        _canReplaceProgram = () => canReplaceProgram;
        return new InstallerRestore();
    }

    private sealed class InstallerRestore : IDisposable
    {
        public void Dispose() => (_startForTests, _canReplaceProgram) = (null, CanReplaceProgram);
    }

    private sealed class HttpRestore(HttpClient before) : IDisposable
    {
        public void Dispose() => Http = before;
    }

    internal static bool IsSafeFileName(string fileName) =>
        fileName.Length > 0 &&
        (fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)) &&
        fileName.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !fileName.Contains("..") && !fileName.Contains('/') && !fileName.Contains('\\');

    /// <summary>Tests and snapshots set what the last check found.</summary>
    internal static void SetStateForTests(UpdateCheckResult? result, DateTimeOffset? lastCheck = null, DownloadedUpdate? downloaded = null)
    {
        LastResult = result;
        LastCheck = lastCheck;
        Downloaded = downloaded;
    }

    private static UpdateCheckResult Remember(UpdateCheckResult result)
    {
        LastCheck = AppClock.Now;
        LastResult = result;
        return result;
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"MatNote/{AppInfo.BuildNumber}");
        return client;
    }
}
