using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace ThixInstall.Core.Infrastructure;

/// <summary>
/// Keeps the device token of the cloud protected: Windows DPAPI (the protected value lives in agent.json; the service uses
/// the machine scope and agent.json is readable by SYSTEM and administrators only), macOS Keychain (generic password
/// "info.schmoldt.thixinstall.cloud"). The token never goes into a log.
/// No secret stands on a command line either, which every process of the computer may read (<see cref="MacKeychain"/>).
/// </summary>
internal static class TokenStore
{
    private const string KeychainService = "info.schmoldt.thixinstall.cloud";
    private static readonly byte[] Entropy = "ThixInstall.Cloud.DeviceToken"u8.ToArray();

    private static string? _testToken;
    private static bool _useTestStore;

    /// <summary>Stores the token; returns the value to keep in the settings (Windows) or an empty string (Keychain).</summary>
    public static string Save(string account, string token)
    {
        if (_useTestStore)
        {
            _testToken = token;
            return "test";
        }

        if (OperatingSystem.IsWindows())
        {
            return Convert.ToBase64String(Protect(token));
        }

        if (OperatingSystem.IsMacOS())
        {
            MacKeychain.OfThisUser.Save(KeychainService, account, token);
            return "";
        }

        return Convert.ToBase64String(Encoding.UTF8.GetBytes(token));
    }

    public static string? Read(string account, string protectedValue)
    {
        if (_useTestStore)
        {
            return _testToken;
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                return protectedValue.Length == 0 ? null : Unprotect(Convert.FromBase64String(protectedValue));
            }

            if (OperatingSystem.IsMacOS())
            {
                return MacKeychain.OfThisUser.Read(KeychainService, account);
            }

            return protectedValue.Length == 0 ? null : Encoding.UTF8.GetString(Convert.FromBase64String(protectedValue));
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or InvalidOperationException or IOException)
        {
            Log.Warning($"The device token could not be read: {exception.GetType().Name}");
            return null;
        }
    }

    public static void Delete(string account)
    {
        if (_useTestStore)
        {
            _testToken = null;
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            try
            {
                MacKeychain.OfThisUser.Delete(KeychainService, account);
            }
            catch (InvalidOperationException exception)
            {
                Log.Warning($"A secret could not be removed: {exception.Message}");
            }
        }
    }

    internal static void UseMemoryForTests(bool enabled)
    {
        _useTestStore = enabled;
        _testToken = null;
    }

    [SupportedOSPlatform("windows")]
    private static byte[] Protect(string token) =>
        ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, AppPaths.IsMachineAgent ? DataProtectionScope.LocalMachine : DataProtectionScope.CurrentUser);

    [SupportedOSPlatform("windows")]
    private static string Unprotect(byte[] data) =>
        Encoding.UTF8.GetString(ProtectedData.Unprotect(data, Entropy, AppPaths.IsMachineAgent ? DataProtectionScope.LocalMachine : DataProtectionScope.CurrentUser));
}
