using System.Diagnostics;
using System.Text.RegularExpressions;
using ThixInstall.Core.Platform;
using ThixInstall.Shared;

namespace ThixInstall.Core.Business;

/// <summary>
/// Apps that must not be updated while they run (<see cref="PackageDto.LeaveAloneWhileRunning"/>): they work on a job for hours (erasing a disk,
/// recovering a RAID), and their setup ends the running program, by force after a few seconds. Every way to an installer asks here: the job itself
/// (before the download and once more right before the setup), and "Alle Apps aktualisieren" and the automatic updates, which leave such an app out.
/// </summary>
internal static partial class RunningApps
{
    private static Func<PackageDto, InstalledEntry, bool> _isRunning = IsRunning;

    /// <summary>
    /// The app may never be ended by an update. A cloud that says nothing about it (an older one, a bundle packed before) gets the careful answer for
    /// our own apps: their setups all end the running program, and which of them works for hours is not known here.
    /// </summary>
    public static bool IsProtected(PackageDto package) => package.LeaveAloneWhileRunning ?? package.Install?.Method == InstallMethod.ThixApp;

    /// <summary>The app is protected, installed (as the inventory knows it) and runs right now. A first installation is never refused.</summary>
    public static bool IsLeftAlone(PackageDto package) =>
        IsProtected(package) && IsRunningNow(package);

    /// <summary>The app is installed (as the inventory knows it) and runs.</summary>
    public static bool IsRunningNow(PackageDto package) => InventoryService.FindInstalled(package) is { } installed && _isRunning(package, installed);

    /// <summary>Why nothing was installed, with what to do.</summary>
    public static string Message(PackageDto package) =>
        F("{0} läuft gerade. Beende es zuerst.", "{0} is running. Quit it first.", package.Name);

    /// <summary>
    /// The program names an installed app of Windows can have: its uninstaller (the program itself in our own apps; not msiexec) and its name.
    /// </summary>
    internal static IReadOnlySet<string> ProgramNames(PackageDto package, InstalledEntry installed)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { package.Name, installed.Name };
        if (ProgramOfCommand().Match(installed.UninstallCommand ?? "") is { Success: true } match && !match.Groups[1].Value.Equals("msiexec", StringComparison.OrdinalIgnoreCase))
        {
            names.Add(match.Groups[1].Value);
        }

        return names;
    }

    /// <summary>Tests say themselves what runs; null = the real processes.</summary>
    internal static void UseReaderForTests(Func<PackageDto, InstalledEntry, bool>? isRunning) => _isRunning = isRunning ?? IsRunning;

    /// <summary>
    /// Asks the system. Windows: by the name of the program only. The path of an elevated process or one of another user cannot be read, and a program
    /// that counts as running by mistake only asks for another try. macOS: a program out of the app bundle.
    /// </summary>
    private static bool IsRunning(PackageDto package, InstalledEntry installed)
    {
        if (OperatingSystem.IsMacOS())
        {
            return installed.Source == "app" && ProcessRunner.ReadOutput("/usr/bin/pgrep", "-f", $"{installed.Key.Replace(".", "[.]")}/Contents/MacOS/").Length > 0;
        }

        var isRunning = false;
        foreach (var process in ProgramNames(package, installed).SelectMany(Process.GetProcessesByName))
        {
            isRunning = true;
            process.Dispose();
        }

        return isRunning;
    }

    [GeneratedRegex(@"([^\\/""]+)\.exe\b", RegexOptions.IgnoreCase)]
    private static partial Regex ProgramOfCommand();
}
