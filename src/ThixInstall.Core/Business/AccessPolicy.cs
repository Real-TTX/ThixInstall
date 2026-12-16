using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Win32;
using ThixInstall.Core.Infrastructure;
using ThixInstall.Core.Models;

namespace ThixInstall.Core.Business;

/// <summary>
/// The permission checks of the business layer. Every service calls them itself before it changes something, whatever
/// the UI shows or hides.
///
/// An administrator can restrict ThixInstall with machine policies (value 1 / true):
///   Windows: HKLM\SOFTWARE\Policies\ThixInstall (DWORD)
///   macOS:   a configuration profile for the domain info.schmoldt.thixinstall (/Library/Managed Preferences)
/// Policies:
///   LockConfiguration   the settings are read-only (the history itself stays usable)
///   DisableCloud        no connection to ThixInstall.Cloud (nothing leaves the computer)
///   DisableUpdates      no update check, no update installation
/// </summary>
public static class AccessPolicy
{
    public const string MacPolicyDomain = "info.schmoldt.thixinstall";

    private const string PolicyKeyPath = @"SOFTWARE\Policies\ThixInstall";

    private static readonly string MacPolicyFile = $"/Library/Managed Preferences/{MacPolicyDomain}.plist";

    private static Func<string, bool> _readPolicy = ReadMachinePolicy;

    private static (DateTime Written, Dictionary<string, bool> Values) _macPolicies = (DateTime.MinValue, []);

    public static bool IsConfigurationLocked => _readPolicy("LockConfiguration");

    public static bool IsCloudDisabled => _readPolicy("DisableCloud");

    public static bool AreUpdatesDisabled => _readPolicy("DisableUpdates");

    public static bool AreUserInstallsDisabled => _readPolicy("DisableUserInstalls");

    public static bool AreScriptsDisabled => _readPolicy("DisableScripts");

    public static void EnsureConfigurationEditable()
    {
        if (IsConfigurationLocked)
        {
            throw new BusinessException(T("Die Einstellungen wurden von einem Administrator gesperrt (Richtlinie LockConfiguration).", "Settings were locked by an administrator (LockConfiguration policy)."));
        }
    }

    public static void EnsureCloudAllowed()
    {
        if (IsCloudDisabled)
        {
            throw new BusinessException(T("Die Cloud-Synchronisierung wurde von einem Administrator deaktiviert (Richtlinie DisableCloud).", "Cloud sync was turned off by an administrator (DisableCloud policy)."));
        }
    }

    public static void EnsureUpdatesAllowed()
    {
        if (AreUpdatesDisabled)
        {
            throw new BusinessException(T("Updates wurden von einem Administrator deaktiviert (Richtlinie DisableUpdates).", "Updates were turned off by an administrator (DisableUpdates policy)."));
        }
    }

    public static void EnsureScriptsAllowed()
    {
        if (AreScriptsDisabled)
        {
            throw new BusinessException(T("Skripte wurden von einem Administrator deaktiviert (Richtlinie DisableScripts).", "Scripts were turned off by an administrator (DisableScripts policy)."));
        }
    }

    /// <summary>A person on the device starts or removes an app: allowed unless only administrators may (DisableUserInstalls).</summary>
    public static void EnsureUserMayInstall(AgentCaller caller)
    {
        if (AreUserInstallsDisabled && !caller.IsAdministrator)
        {
            throw new BusinessException(T("Nur Administratoren dürfen auf diesem Gerät Apps installieren (Richtlinie DisableUserInstalls).", "Only administrators may install apps on this device (DisableUserInstalls policy)."));
        }
    }

    /// <summary>Tests replace the registry with their own answers.</summary>
    internal static void UsePolicyReaderForTests(Func<string, bool>? reader) => _readPolicy = reader ?? ReadMachinePolicy;

    private static bool ReadMachinePolicy(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            return ReadWindowsPolicy(name);
        }

        return OperatingSystem.IsMacOS() && ReadMacPolicies().GetValueOrDefault(name);
    }

    [SupportedOSPlatform("windows")]
    private static bool ReadWindowsPolicy(string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey(PolicyKeyPath);
        return key?.GetValue(name) is int value && value == 1;
    }

    /// <summary>The managed preferences are a (binary) plist; plutil turns it into JSON. Read again only after a change.</summary>
    private static Dictionary<string, bool> ReadMacPolicies()
    {
        var written = File.Exists(MacPolicyFile) ? File.GetLastWriteTimeUtc(MacPolicyFile) : DateTime.MinValue;
        if (written == _macPolicies.Written)
        {
            return _macPolicies.Values;
        }

        var values = new Dictionary<string, bool>();
        if (written != DateTime.MinValue)
        {
            try
            {
                var startInfo = new ProcessStartInfo("/usr/bin/plutil") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var argument in new[] { "-convert", "json", "-o", "-", MacPolicyFile })
                {
                    startInfo.ArgumentList.Add(argument);
                }

                using var process = Process.Start(startInfo)!;
                var json = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                using var document = JsonDocument.Parse(json);
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    values[property.Name] = property.Value.ValueKind == JsonValueKind.True ||
                                            (property.Value.ValueKind == JsonValueKind.Number && property.Value.GetInt32() == 1);
                }
            }
            catch (Exception exception) when (exception is IOException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Log.Warning($"Could not read the policies in {MacPolicyFile}: {exception.Message}");
            }
        }

        _macPolicies = (written, values);
        return values;
    }
}
