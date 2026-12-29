using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace MatNote.Core.Infrastructure;

/// <summary>
/// Keeps the device token of MatCloud where only this user can read it: Windows DPAPI (the protected value lives in
/// settings.json), macOS Keychain (generic password "info.schmoldt.matnote.desktop.cloud"). The token never goes into a log.
/// Ported from ThixClip. A token ThixNote stored (MatNote until 1.1) is read with ThixNote's entropy or Keychain service when MatNote's do not open it
/// (LegacyInstallation takes ThixNote's data folder over, the protected value comes with its settings.json).
/// No secret stands on a command line either, which every process of the computer may read (<see cref="MacKeychain"/>).
/// </summary>
internal static class TokenStore
{
    private const string KeychainService = "info.schmoldt.matnote.desktop.cloud";
    private const string TestPrefix = "test:";
    private static readonly byte[] Entropy = "MatNote.MatCloud.DeviceToken"u8.ToArray();
    private const string OldKeychainService = "info.schmoldt.thixnote.cloud";
    private static readonly byte[] OldEntropy = "ThixNote.MatCloud.DeviceToken"u8.ToArray();

    private static bool _useTestStore;

    /// <summary>Stores the token; returns the value to keep in the settings (Windows) or an empty string (Keychain).</summary>
    public static string Save(string account, string token)
    {
        if (_useTestStore)
        {
            return TestPrefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(token));
        }

        if (OperatingSystem.IsWindows())
        {
            return Convert.ToBase64String(Protect(token));
        }

        if (OperatingSystem.IsMacOS())
        {
            MacKeychain.OfThisUser.Save(KeychainService, account, token);
            return string.Empty;
        }

        if (OperatingSystem.IsLinux())
        {
            Business.LinuxApp.SaveSecret(KeychainService, account, token);
            return string.Empty;
        }

        return Convert.ToBase64String(Encoding.UTF8.GetBytes(token));
    }

    public static string? Read(string account, string protectedValue)
    {
        try
        {
            if (_useTestStore)
            {
                return protectedValue.StartsWith(TestPrefix, StringComparison.Ordinal)
                    ? Encoding.UTF8.GetString(Convert.FromBase64String(protectedValue[TestPrefix.Length..]))
                    : null;
            }

            if (OperatingSystem.IsWindows())
            {
                return protectedValue.Length == 0 ? null : Unprotect(Convert.FromBase64String(protectedValue));
            }

            if (OperatingSystem.IsMacOS())
            {
                return MacKeychain.OfThisUser.Read(KeychainService, OldKeychainService, account);
            }

            if (OperatingSystem.IsLinux())
            {
                return Business.LinuxApp.ReadSecret(KeychainService, account);
            }

            return protectedValue.Length == 0 ? null : Encoding.UTF8.GetString(Convert.FromBase64String(protectedValue));
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or InvalidOperationException or IOException
                                              or System.ComponentModel.Win32Exception)
        {
            Log.Warning($"The device token could not be read: {exception.GetType().Name}");
            return null;
        }
    }

    public static void Delete(string account)
    {
        if (!_useTestStore && OperatingSystem.IsLinux())
        {
            Business.LinuxApp.DeleteSecret(KeychainService, account);
            return;
        }

        if (_useTestStore || !OperatingSystem.IsMacOS())
        {
            return; // Windows: the protected value goes with the settings
        }

        try
        {
            MacKeychain.OfThisUser.Delete(KeychainService, account);
        }
        catch (InvalidOperationException exception)
        {
            Log.Warning($"A secret could not be removed: {exception.Message}");
        }
    }

    /// <summary>
    /// Tests keep the token in the settings of each test device (base64, never the Keychain or DPAPI), so that two devices in
    /// one process have their own tokens.
    /// </summary>
    internal static void UseMemoryForTests(bool enabled) => _useTestStore = enabled;

    [SupportedOSPlatform("windows")]
    private static byte[] Protect(string token) =>
        ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.CurrentUser);

    /// <summary>MatNote's entropy, else ThixNote's (a value of ThixNote taken over with its data folder stays readable as it is).</summary>
    [SupportedOSPlatform("windows")]
    private static string Unprotect(byte[] data)
    {
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser));
        }
        catch (CryptographicException)
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(data, OldEntropy, DataProtectionScope.CurrentUser));
        }
    }

    /// <summary>Tests: a value protected the way ThixNote did.</summary>
    [SupportedOSPlatform("windows")]
    internal static string ProtectAsThixNoteForTests(string token) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(token), OldEntropy, DataProtectionScope.CurrentUser));

    /// <summary>Tests: reads a protected value as on Windows, also when the store is in memory.</summary>
    [SupportedOSPlatform("windows")]
    internal static string UnprotectForTests(string protectedValue) => Unprotect(Convert.FromBase64String(protectedValue));

}
