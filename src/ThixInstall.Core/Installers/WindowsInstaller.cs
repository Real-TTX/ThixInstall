using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using ThixInstall.Core.Business;
using ThixInstall.Core.Platform;
using ThixInstall.Shared;

namespace ThixInstall.Core.Installers;

/// <summary>
/// Installs, updates and removes apps on Windows: the installer from the cloud's cache (MSI, EXE, MSIX) and winget / Chocolatey (installed first when
/// it is missing) in the order of the plan (<see cref="InstallRoutes"/>: when one way fails the next follows), or the Microsoft Store (as the user).
/// Updating is installing the newer version over the old one (what every one of these installers does).
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class WindowsInstaller
{
    /// <summary>0, and "restart needed" / "restart started" of the Windows Installer.</summary>
    private static readonly int[] SuccessCodes = [3010, 1641];

    /// <summary>winget: "no newer version" and "already installed" are no failure of an update or installation.</summary>
    private static readonly int[] WingetNothingToDo = [unchecked((int)0x8A15002B), unchecked((int)0x8A150061)];

    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(45);

    public static async Task<JobOutcome> InstallAsync(PackageDto package, bool isUpdate, JobContext context)
    {
        var plan = package.Install ?? throw new Models.BusinessException(F("{0} gibt es nicht für Windows.", "{0} is not available for Windows.", package.Name));
        if (plan.Method == InstallMethod.MicrosoftStore)
        {
            return await StoreAsync(isUpdate ? "upgrade" : "install", plan.PackageId, context);
        }

        // the cached installer and winget / Chocolatey: the order of the plan, each one the fallback of the other
        var routes = InstallRoutes.ForWindows(plan, PackageManagers.Winget is not null);
        if (routes.Count == 0)
        {
            return JobOutcome.Fail(context, PackageManagers.Winget is null && InstallRoutes.WingetIdOf(plan) is not null
                ? T("winget (App-Installer) ist auf diesem Gerät nicht installiert.", "winget (App Installer) is not installed on this device.")
                : F("Für {0} ist kein Installer bekannt.", "No installer is known for {0}.", package.Name));
        }

        var verb = isUpdate ? "upgrade" : "install";
        return await InstallRoutes.RunAsync(routes, route => route switch
        {
            InstallRouteStep.Cache => InstallDownloadAsync(package, plan, isUpdate, context),
            InstallRouteStep.Winget => WingetAsync(verb, InstallRoutes.WingetIdOf(plan), context),
            _ => ChocolateyAsync(verb, InstallRoutes.ChocoIdOf(plan), context),
        }, context);
    }

    public static async Task<JobOutcome> UninstallAsync(PackageDto package, InstalledEntry? installed, JobContext context)
    {
        var plan = package.Install;
        if (plan?.Method == InstallMethod.MicrosoftStore && plan.PackageId is not null)
        {
            return await StoreAsync("uninstall", plan.PackageId, context);
        }

        if (installed?.QuietUninstallCommand is { Length: > 0 } quiet)
        {
            context.Step(T("Deinstalliere mit dem Befehl des Herstellers", "Uninstalling with the vendor's command"));
            return await RunCommandLineAsync(quiet, context);
        }

        if (installed?.Source == "appx")
        {
            return await RemoveMsixAsync(installed.Key, context);
        }

        var productCode = ProductCode(installed) ?? package.Detection?.ProductCode ?? plan?.ProductCode;
        if (productCode is not null)
        {
            context.Step(F("Deinstalliere das MSI-Paket {0}", "Uninstalling the MSI package {0}", productCode));
            context.Report(T("Deinstalliere …", "Uninstalling …"));
            var result = await MsiexecAsync($"/x {productCode} /qn /norestart", context);
            return Outcome(result, context, SuccessCodes);
        }

        // Chocolatey removes its own apps (so it does not keep them as installed)
        if (plan?.Method == InstallMethod.Chocolatey && InstallRoutes.ChocoIdOf(plan) is { } ownChocoId && PackageManagers.Chocolatey is not null)
        {
            return await ChocolateyAsync("uninstall", ownChocoId, context);
        }

        if (plan is not null && InstallRoutes.WingetIdOf(plan) is { } wingetId && PackageManagers.Winget is not null)
        {
            return await WingetAsync("uninstall", wingetId, context);
        }

        if (plan is not null && InstallRoutes.ChocoIdOf(plan) is { } chocoId && PackageManagers.Chocolatey is not null)
        {
            return await ChocolateyAsync("uninstall", chocoId, context);
        }

        if (installed?.UninstallCommand is { Length: > 0 } command && SilentSwitchFor(command) is { } silent)
        {
            context.Step(T("Deinstalliere still mit dem Deinstallationsprogramm", "Uninstalling silently with the uninstaller"));
            return await RunCommandLineAsync(command + " " + silent, context);
        }

        return JobOutcome.Fail(context, installed is null
            ? F("{0} ist nicht installiert.", "{0} is not installed.", package.Name)
            : F("Für {0} ist keine stille Deinstallation bekannt – bitte unter „Installierte Apps“ entfernen.", "No silent uninstallation is known for {0} – please remove it under “Installed apps”.", package.Name));
    }

    private static async Task<JobOutcome> InstallDownloadAsync(PackageDto package, InstallPlan plan, bool isUpdate, JobContext context)
    {
        string? file = null;
        try
        {
            file = await Downloads.FetchAsync(plan, context);
            if (RunningApps.IsLeftAlone(package))
            {
                // started while its setup was on the way
                return JobOutcome.Fail(context, RunningApps.Message(package));
            }

            context.Report(F("Installiere {0} …", "Installing {0} …", package.Name));
            // a Thix app: its setup with the install options (SETUP-08), the same command line for every Thix app
            var isThixApp = plan.Method == InstallMethod.ThixApp;
            if (isThixApp && plan.InstallerKind == InstallerKind.Msi)
            {
                return await InstallThixMsiAsync(package, plan, file, isUpdate, context);
            }

            var arguments = isThixApp ? string.Join(' ', ThixAppSetup.WindowsArguments(package.Installer, plan.Choices, isUpdate)) : plan.SilentArguments ?? "";
            ProcessResult result;
            switch (plan.InstallerKind)
            {
                case InstallerKind.Msi:
                    context.Step($"msiexec /i {Path.GetFileName(file)} {DefaultIfEmpty(arguments, "/qn /norestart")}");
                    result = await MsiexecAsync($"/i {Elevation.Quote(file)} {DefaultIfEmpty(arguments, "/qn /norestart")}", context);
                    break;
                case InstallerKind.Msix:
                    context.Step(Elevation.IsLocalSystem ? T("Stelle das MSIX-Paket für alle Benutzer bereit", "Provisioning the MSIX package for all users") : T("Installiere das MSIX-Paket", "Installing the MSIX package"));
                    var command = Elevation.IsLocalSystem
                        ? $"Add-AppxProvisionedPackage -Online -PackagePath '{file.Replace("'", "''")}' -SkipLicense | Out-String"
                        : $"Add-AppxPackage -Path '{file.Replace("'", "''")}' -ForceApplicationShutdown";
                    result = await ProcessRunner.RunAsync("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", command],
                        InstallTimeout, context.Cancellation);
                    break;
                default:
                    context.Step($"{Path.GetFileName(file)} {arguments}".TrimEnd());
                    result = await ProcessRunner.RunAsync(file, null, InstallTimeout, context.Cancellation, workingDirectory: Path.GetDirectoryName(file), rawArguments: arguments);
                    break;
            }

            if (isThixApp && result.ExitCode == ThixAppSetup.RefusedExitCode)
            {
                return JobOutcome.Fail(context, ThixAppInstall.RefusedMessage(package, result.Output), result.Output, result.ExitCode);
            }

            return Outcome(result, context, SuccessCodes);
        }
        finally
        {
            Downloads.Remove(file);
        }
    }

    /// <summary>
    /// A Thix app that comes as an .msi (ThixShot, MatTalk): msiexec knows nothing of the install options, so the installed program applies them
    /// (<see cref="ThixAppSetup.ConfigureArguments"/>); an update keeps the choices. The Windows Installer closes the window of the running app: afterwards it runs again
    /// (one that is only in the tray goes on in its old version until its next start, and the message says so), and it starts right away when it is to start at sign-in (the setups of the other Thix apps do both themselves). Options that cannot be applied are
    /// said in the message, but the app is installed: a second try would find it there and change nothing.
    /// </summary>
    private static async Task<JobOutcome> InstallThixMsiAsync(PackageDto package, InstallPlan plan, string file, bool isUpdate, JobContext context)
    {
        // the app that runs a job for the service has not read the inventory yet
        await Task.Run(InventoryService.Refresh, context.Cancellation);
        var starts = RunningApps.IsRunningNow(package)
            || (!isUpdate && package.Installer is { } offered && ThixAppSetup.Effective(offered, plan.Choices).Autostart == true);
        context.Step($"msiexec /i {Path.GetFileName(file)} {ThixAppSetup.MsiQuietArguments}");
        var installed = Outcome(await MsiexecAsync($"/i {Elevation.Quote(file)} {ThixAppSetup.MsiQuietArguments}", context), context, SuccessCodes);
        var arguments = ThixAppSetup.ConfigureArguments(package.Installer, plan.Choices, isUpdate);
        if (!installed.Succeeded || (arguments is null && !starts))
        {
            return installed;
        }

        InventoryService.Refresh();
        var programs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
        var program = ThixAppInstall.WindowsProgram(programs, InventoryService.FindInstalled(package)?.Name, package.Name);
        if (arguments is not null)
        {
            var result = program is null ? null : await ThixAppInstall.RunConfigureAsync(package, program, Path.GetFileName(program), arguments, context);
            installed = installed with { Output = context.Combine(result?.Output) };
            if (result?.Succeeded() != true)
            {
                installed = installed with { Message = F("{0} ist installiert, aber die Optionen wurden nicht übernommen. Stelle sie in der App ein.", "{0} is installed, but the options were not applied. Set them in the app.", package.Name) };
            }
        }

        if (RunningApps.IsRunningNow(package))
        {
            // the Windows Installer closes windows, not an app that is only in the tray; it may be recording, so nobody ends it by force
            return isUpdate ? installed with { Message = F("{0} ist aktualisiert. Die neue Version läuft nach dem nächsten Start der App.", "{0} is updated. The new version runs after the next start of the app.", package.Name) } : installed;
        }

        if (starts && program is not null)
        {
            StartAsUser(program);
        }

        return installed;
    }

    /// <summary>
    /// Runs the Windows Installer. It does one installation at a time and refuses a second one (1618): the service and the app of the user can meet there,
    /// or another setup is at work, so this waits up to ten minutes for its turn.
    /// </summary>
    private static async Task<ProcessResult> MsiexecAsync(string arguments, JobContext context)
    {
        const int AnotherInstallation = 1618;
        for (var attempt = 0; ; attempt++)
        {
            var result = await ProcessRunner.RunAsync("msiexec.exe", null, InstallTimeout, context.Cancellation, rawArguments: arguments);
            if (result.ExitCode != AnotherInstallation || attempt == 60)
            {
                return result;
            }

            context.Report(T("Wartet auf eine andere Installation …", "Waiting for another installation …"));
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), context.Cancellation);
            }
            catch (OperationCanceledException)
            {
                return result with { Cancelled = true };
            }
        }
    }

    /// <summary>
    /// Starts a Thix app as at sign-in ("--autostart": in the tray, not with its window on top of this one), through the shell, so that it does not inherit
    /// administrator rights; the shell takes arguments only from a shortcut. It is only a courtesy: a failure is no failure of the job.
    /// </summary>
    private static void StartAsUser(string program)
    {
        try
        {
            var link = Path.Combine(Path.GetTempPath(), $"ThixInstall-{Path.GetFileNameWithoutExtension(program)}.lnk");
            Platform.Windows.ShellLink.Write(link, program, Path.GetDirectoryName(program)!, "", program, "--autostart");
            using var _ = Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), Elevation.Quote(link)) { UseShellExecute = false });
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            Infrastructure.Log.Warning($"Could not start {program}: {exception.Message}");
        }
    }

    private static async Task<JobOutcome> WingetAsync(string verb, string? packageId, JobContext context)
    {
        if (string.IsNullOrWhiteSpace(packageId))
        {
            return JobOutcome.Fail(context, T("Für dieses Paket ist keine winget-Id hinterlegt.", "No winget ID is set for this package."));
        }

        var winget = PackageManagers.Winget;
        if (winget is null)
        {
            return JobOutcome.Fail(context, T("winget (App-Installer) ist auf diesem Gerät nicht installiert.", "winget (App Installer) is not installed on this device."));
        }

        var arguments = new List<string> { verb, "--id", packageId, "--exact", "--silent", "--disable-interactivity", "--accept-source-agreements" };
        if (verb != "uninstall")
        {
            arguments.Add("--accept-package-agreements");
        }

        context.Step($"winget {string.Join(' ', arguments)}");
        context.Report(verb switch { "uninstall" => T("Deinstalliere mit winget …", "Uninstalling with winget …"), "upgrade" => T("Aktualisiere mit winget …", "Updating with winget …"), _ => T("Installiere mit winget …", "Installing with winget …") });
        var result = await ProcessRunner.RunAsync(winget, arguments, InstallTimeout, context.Cancellation);
        return Outcome(result, context, [.. SuccessCodes, .. WingetNothingToDo]);
    }

    private static async Task<JobOutcome> ChocolateyAsync(string verb, string? packageId, JobContext context)
    {
        if (string.IsNullOrWhiteSpace(packageId))
        {
            return JobOutcome.Fail(context, T("Für dieses Paket ist keine Chocolatey-Id hinterlegt.", "No Chocolatey ID is set for this package."));
        }

        var choco = PackageManagers.Chocolatey;
        if (choco is null && verb != "uninstall")
        {
            choco = await InstallChocolateyAsync(context);
        }

        if (choco is null)
        {
            return JobOutcome.Fail(context, Elevation.IsElevated
                ? T("Chocolatey konnte nicht installiert werden (Ausgabe oben).", "Chocolatey could not be installed (output above).")
                : T("Chocolatey ist auf diesem Gerät nicht installiert – ThixInstall kann es nur mit Administratorrechten nachinstallieren (installiert läuft ThixInstall als Dienst und kann das).",
                    "Chocolatey is not installed on this device – ThixInstall can only add it with administrator rights (once installed, ThixInstall runs as a service and can do that)."));
        }

        string[] arguments = [verb, packageId, "-y", "--no-progress"];
        context.Step($"choco {string.Join(' ', arguments)}");
        context.Report(verb == "uninstall" ? T("Deinstalliere mit Chocolatey …", "Uninstalling with Chocolatey …") : T("Installiere mit Chocolatey …", "Installing with Chocolatey …"));
        var result = await ProcessRunner.RunAsync(choco, arguments, InstallTimeout, context.Cancellation);
        return Outcome(result, context, SuccessCodes);
    }

    /// <summary>
    /// Chocolatey is missing: install it the way chocolatey.org documents (its install script, run once with administrator rights - the
    /// service is LocalSystem). Returns choco.exe, or null when that failed or ThixInstall has no administrator rights.
    /// </summary>
    private static async Task<string?> InstallChocolateyAsync(JobContext context)
    {
        if (!Elevation.IsElevated)
        {
            return null;
        }

        context.Step(T("Chocolatey fehlt: installiere es (community.chocolatey.org/install.ps1)", "Chocolatey is missing: installing it (community.chocolatey.org/install.ps1)"));
        context.Report(T("Installiere Chocolatey …", "Installing Chocolatey …"));
        const string command = "Set-ExecutionPolicy Bypass -Scope Process -Force; " +
                               "[System.Net.ServicePointManager]::SecurityProtocol = [System.Net.ServicePointManager]::SecurityProtocol -bor 3072; " +
                               "iex ((New-Object System.Net.WebClient).DownloadString('https://community.chocolatey.org/install.ps1'))";
        var result = await ProcessRunner.RunAsync("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", command],
            TimeSpan.FromMinutes(10), context.Cancellation);
        var output = result.Output.Trim();
        context.Step(F("Installation von Chocolatey beendet (Code {0})", "Installation of Chocolatey finished (code {0})", result.ExitCode?.ToString() ?? "–") +
                     (output.Length == 0 ? "" : ":" + Environment.NewLine + (output.Length > 2000 ? "…" + output[^2000..] : output)));
        return PackageManagers.Chocolatey;
    }

    /// <summary>
    /// An app of the Microsoft Store through winget's "msstore" source. Runs as the signed-in user: the service hands these jobs to the
    /// app (<see cref="Models.JobRecord.RunsAsUser"/>); as LocalSystem winget cannot use the store.
    /// </summary>
    private static async Task<JobOutcome> StoreAsync(string verb, string? storeId, JobContext context)
    {
        if (string.IsNullOrWhiteSpace(storeId))
        {
            return JobOutcome.Fail(context, T("Für diese App ist keine Store-Id hinterlegt.", "No Store ID is set for this app."));
        }

        if (Elevation.IsLocalSystem)
        {
            return JobOutcome.Fail(context, T("Apps aus dem Microsoft Store installiert ThixInstall beim angemeldeten Benutzer – dafür muss die ThixInstall-App laufen.",
                "ThixInstall installs apps from the Microsoft Store for the signed-in user – the ThixInstall app has to be running for that."));
        }

        var winget = PackageManagers.Winget;
        if (winget is null)
        {
            return JobOutcome.Fail(context, T("winget (App-Installer) ist auf diesem Gerät nicht installiert.", "winget (App Installer) is not installed on this device."));
        }

        var arguments = new List<string> { verb, "--id", storeId, "--source", "msstore", "--exact", "--silent", "--disable-interactivity", "--accept-source-agreements" };
        if (verb != "uninstall")
        {
            arguments.Add("--accept-package-agreements");
        }

        context.Step($"winget {string.Join(' ', arguments)}");
        context.Report(verb switch
        {
            "uninstall" => T("Deinstalliere aus dem Microsoft Store …", "Uninstalling from the Microsoft Store …"),
            "upgrade" => T("Aktualisiere aus dem Microsoft Store …", "Updating from the Microsoft Store …"),
            _ => T("Installiere aus dem Microsoft Store …", "Installing from the Microsoft Store …"),
        });
        var result = await ProcessRunner.RunAsync(winget, arguments, InstallTimeout, context.Cancellation);
        return Outcome(result, context, [.. SuccessCodes, .. WingetNothingToDo]);
    }

    /// <summary>A command line of an uninstall entry ("C:\…\uninst.exe" /S) through cmd, which understands its quoting.</summary>
    private static async Task<JobOutcome> RunCommandLineAsync(string commandLine, JobContext context)
    {
        context.Report(T("Deinstalliere …", "Uninstalling …"));
        var result = await ProcessRunner.RunAsync("cmd.exe", null, InstallTimeout, context.Cancellation, rawArguments: $"/d /s /c \"{commandLine}\"");
        return Outcome(result, context, SuccessCodes);
    }

    private static JobOutcome Outcome(ProcessResult result, JobContext context, int[] successCodes)
    {
        if (result.Cancelled)
        {
            return new JobOutcome(false, null, context.Combine(result.Output), T("Abgebrochen.", "Canceled."), Cancelled: true);
        }

        if (result.Succeeded(successCodes))
        {
            var message = result.ExitCode is 3010 or 1641 ? T("Erfolgreich – ein Neustart wird benötigt.", "Succeeded – a restart is needed.") : null;
            return new JobOutcome(true, result.ExitCode, context.Combine(result.Output), message);
        }

        var reason = result.TimedOut ? T("Zeitüberschreitung.", "Timeout.")
            : result.ExitCode is { } code ? F("Fehlercode {0} (0x{0:X8}).", "Error code {0} (0x{0:X8}).", code)
            : T("Das Programm konnte nicht gestartet werden.", "The program could not be started.");
        return new JobOutcome(false, result.ExitCode, context.Combine(result.Output), reason);
    }

    /// <summary>Removes an MSIX app by its package family; the service, which provided it for all users, also takes it away from all.</summary>
    private static async Task<JobOutcome> RemoveMsixAsync(string family, JobContext context)
    {
        context.Step(F("Entferne das MSIX-Paket {0}", "Removing the MSIX package {0}", family));
        context.Report(T("Deinstalliere …", "Uninstalling …"));
        var name = family.Replace("'", "''");
        var command = "$ErrorActionPreference = 'Stop'; $ProgressPreference = 'SilentlyContinue'; " + (Elevation.IsLocalSystem
            ? $"$n, $p = '{name}' -split '_(?=[^_]*$)'; Get-AppxProvisionedPackage -Online | Where-Object {{ $_.DisplayName -eq $n -and $_.PublisherId -eq $p }} | Remove-AppxProvisionedPackage -Online | Out-Null; " +
              $"Get-AppxPackage -AllUsers | Where-Object PackageFamilyName -eq '{name}' | Remove-AppxPackage -AllUsers"
            : $"Get-AppxPackage | Where-Object PackageFamilyName -eq '{name}' | Remove-AppxPackage");
        var result = await ProcessRunner.RunAsync("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", command], InstallTimeout, context.Cancellation);
        return Outcome(result, context, SuccessCodes);
    }

    private static string? ProductCode(InstalledEntry? installed)
    {
        if (installed is null)
        {
            return null;
        }

        if (ProductCodePattern().IsMatch(installed.Key))
        {
            return installed.Key;
        }

        var match = installed.UninstallCommand is null ? null : MsiInCommand().Match(installed.UninstallCommand);
        return match is { Success: true } ? match.Groups[1].Value : null;
    }

    /// <summary>The silent switch of the common setup builders, recognised by their uninstaller's name.</summary>
    private static string? SilentSwitchFor(string command)
    {
        var lower = command.ToLowerInvariant();
        if (lower.Contains("unins000") || lower.Contains("unins001"))
        {
            return "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART";
        }

        return lower.Contains("uninstall.exe") || lower.Contains("uninst.exe") ? "/S" : null;
    }

    private static string DefaultIfEmpty(string value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value;

    [GeneratedRegex(@"^\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}$")]
    private static partial Regex ProductCodePattern();

    [GeneratedRegex(@"msiexec(?:\.exe)?\s+/[IX]\s*(\{[0-9A-Fa-f-]{36}\})", RegexOptions.IgnoreCase)]
    private static partial Regex MsiInCommand();
}
