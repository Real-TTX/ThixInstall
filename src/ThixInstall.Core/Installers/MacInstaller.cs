using ThixInstall.Core.Business;
using ThixInstall.Core.Platform;
using ThixInstall.Shared;

namespace ThixInstall.Core.Installers;

/// <summary>
/// Installs, updates and removes apps on macOS. A cask whose download the cloud resolved is installed without Homebrew:
/// the .app of the disk image or zip is copied to /Applications, a .pkg goes through Apple's installer (which asks for an
/// administrator). Without a download, and for formulae, Homebrew does it; with both, the plan's <see cref="InstallPlan.Route"/> says which comes first
/// and the other is the fallback (<see cref="InstallRoutes"/>).
/// </summary>
internal static class MacInstaller
{
    private const string Applications = "/Applications";
    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(45);

    public static async Task<JobOutcome> InstallAsync(PackageDto package, bool isUpdate, JobContext context)
    {
        var plan = package.Install ?? throw new Models.BusinessException(F("{0} gibt es nicht für macOS.", "{0} is not available for macOS.", package.Name));

        // the cached dmg/zip/pkg and Homebrew: the order of the plan, each one the fallback of the other
        var routes = InstallRoutes.ForMac(plan, PackageManagers.Brew is not null);
        if (routes.Count == 0)
        {
            return plan.Method is InstallMethod.Homebrew or InstallMethod.HomebrewCask
                ? await BrewAsync(isUpdate ? "upgrade" : "install", plan.PackageId, plan.Method == InstallMethod.HomebrewCask, context)
                : JobOutcome.Fail(context, F("Für {0} ist kein Installer bekannt.", "No installer is known for {0}.", package.Name));
        }

        return await InstallRoutes.RunAsync(routes, route => route == InstallRouteStep.Cache
            ? InstallDownloadAsync(package, plan, isUpdate, context)
            : BrewAsync(isUpdate ? "upgrade" : "install", plan.PackageId, plan.Method == InstallMethod.HomebrewCask, context), context);
    }

    public static async Task<JobOutcome> UninstallAsync(PackageDto package, InstalledEntry? installed, JobContext context)
    {
        if (installed is { Source: "brew" })
        {
            return await BrewAsync("uninstall", installed.Key, installed.IsCask, context);
        }

        var bundle = installed?.Source == "app" ? installed.Key : AppBundlePath(package.Install?.AppBundleName ?? package.Detection?.AppBundleName);
        if (bundle is null || !Directory.Exists(bundle))
        {
            return JobOutcome.Fail(context, F("{0} ist nicht installiert.", "{0} is not installed.", package.Name));
        }

        context.Report(T("Lege die App in den Papierkorb …", "Moving the app to the Trash …"));
        var trash = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".Trash");
        var target = Path.Combine(trash, Path.GetFileName(bundle));
        if (Directory.Exists(target))
        {
            target = Path.Combine(trash, $"{Path.GetFileNameWithoutExtension(bundle)} {DateTime.Now:HH-mm-ss}.app");
        }

        try
        {
            Directory.CreateDirectory(trash);
            Directory.Move(bundle, target);
            context.Step(F("{0} in den Papierkorb gelegt", "Moved {0} to the Trash", bundle));
            return new JobOutcome(true, 0, context.Combine(null));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return JobOutcome.Fail(context, F("Die App konnte nicht entfernt werden: {0}", "The app could not be removed: {0}", exception.Message));
        }
    }

    private static async Task<JobOutcome> InstallDownloadAsync(PackageDto package, InstallPlan plan, bool isUpdate, JobContext context)
    {
        string? file = null;
        string? mount = null;
        try
        {
            file = await Downloads.FetchAsync(plan, context);
            if (RunningApps.IsLeftAlone(package))
            {
                // started while its setup was on the way
                return JobOutcome.Fail(context, RunningApps.Message(package));
            }

            context.Report(F("Installiere {0} …", "Installing {0} …", package.Name));
            switch (plan.InstallerKind)
            {
                case InstallerKind.Pkg:
                    return await InstallPackageAsync(file, context);

                case InstallerKind.Zip:
                {
                    var unpacked = Path.Combine(Path.GetDirectoryName(file)!, "unpacked");
                    var result = await ProcessRunner.RunAsync("/usr/bin/ditto", ["-x", "-k", file, unpacked], InstallTimeout, context.Cancellation);
                    if (!result.Succeeded())
                    {
                        return JobOutcome.Fail(context, T("Das Archiv konnte nicht entpackt werden.", "The archive could not be unpacked."), result.Output, result.ExitCode);
                    }

                    return await PlaceAppAsync(package, plan, isUpdate, FindApp(unpacked, plan.AppBundleName), context);
                }

                default:
                {
                    mount = Path.Combine(Path.GetDirectoryName(file)!, "mount");
                    Directory.CreateDirectory(mount);
                    // "Y" answers the licence agreement some disk images show.
                    var attach = await ProcessRunner.RunAsync("/usr/bin/hdiutil", ["attach", "-nobrowse", "-readonly", "-noautoopen", "-mountpoint", mount, file],
                        TimeSpan.FromMinutes(5), context.Cancellation, standardInput: "Y\n");
                    if (!attach.Succeeded())
                    {
                        mount = null;
                        return JobOutcome.Fail(context, T("Das Disk-Image konnte nicht geöffnet werden.", "The disk image could not be opened."), attach.Output, attach.ExitCode);
                    }

                    context.Step(T("Disk-Image geöffnet", "Disk image opened"));
                    var app = FindApp(mount, plan.AppBundleName);
                    if (app is null && Directory.EnumerateFiles(mount, "*.pkg").FirstOrDefault() is { } pkg)
                    {
                        return await InstallPackageAsync(pkg, context);
                    }

                    return await PlaceAppAsync(package, plan, isUpdate, app, context);
                }
            }
        }
        finally
        {
            if (mount is not null)
            {
                await ProcessRunner.RunAsync("/usr/bin/hdiutil", ["detach", mount, "-force"], TimeSpan.FromMinutes(1), CancellationToken.None);
            }

            Downloads.Remove(file);
        }
    }

    /// <summary>
    /// Copies the app to /Applications; a Thix app is then told its install options (SETUP-08): its own program with "--configure" and the
    /// options (<see cref="ThixAppSetup.MacConfigureArguments"/>). Exit code 2 = the app refused them.
    /// </summary>
    private static async Task<JobOutcome> PlaceAppAsync(PackageDto package, InstallPlan plan, bool isUpdate, string? app, JobContext context)
    {
        var copied = await CopyAppAsync(app, context);
        var arguments = plan.Method == InstallMethod.ThixApp ? ThixAppSetup.MacConfigureArguments(package.Installer, plan.Choices, isUpdate) : null;
        if (!copied.Succeeded || app is null || arguments is null)
        {
            return copied;
        }

        var bundle = Path.Combine(Applications, Path.GetFileName(app));
        var program = ThixAppInstall.MacExecutable(bundle);
        if (program is null)
        {
            return JobOutcome.Fail(context, F("In {0} fehlt das Programm: die Installationsoptionen konnten nicht angewandt werden.", "The program is missing in {0}: the installation options could not be applied.", Path.GetFileName(bundle)));
        }

        context.Step($"{Path.GetFileName(bundle)}/Contents/MacOS/{Path.GetFileName(program)} {string.Join(' ', arguments)}");
        context.Report(F("Richte {0} ein …", "Setting up {0} …", package.Name));
        var result = await ProcessRunner.RunAsync(program, arguments, TimeSpan.FromMinutes(2), context.Cancellation);
        if (result.Cancelled)
        {
            return new JobOutcome(false, null, context.Combine(result.Output), T("Abgebrochen.", "Canceled."), Cancelled: true);
        }

        if (result.ExitCode == ThixAppSetup.RefusedExitCode)
        {
            return JobOutcome.Fail(context, ThixAppInstall.RefusedMessage(package, result.Output), result.Output, result.ExitCode);
        }

        return result.Succeeded()
            ? new JobOutcome(true, 0, context.Combine(result.Output))
            : JobOutcome.Fail(context, F("Die Installationsoptionen konnten nicht angewandt werden (Code {0}).", "The installation options could not be applied (code {0}).", result.ExitCode?.ToString() ?? "–"), result.Output, result.ExitCode);
    }

    /// <summary>Copies an app bundle to /Applications, replacing an older one (which comes back if the copy fails).</summary>
    private static async Task<JobOutcome> CopyAppAsync(string? app, JobContext context)
    {
        if (app is null)
        {
            return JobOutcome.Fail(context, T("Im Download ist keine App enthalten.", "The download contains no app."));
        }

        var target = Path.Combine(Applications, Path.GetFileName(app));
        var backup = target + ".thixinstall-old";
        try
        {
            if (Directory.Exists(backup))
            {
                Directory.Delete(backup, recursive: true);
            }

            if (Directory.Exists(target))
            {
                Directory.Move(target, backup);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return JobOutcome.Fail(context, F("Die vorhandene App kann nicht ersetzt werden: {0}", "The existing app cannot be replaced: {0}", exception.Message));
        }

        context.Step(F("Kopiere {0} nach {1}", "Copying {0} to {1}", Path.GetFileName(app), Applications));
        var copy = await ProcessRunner.RunAsync("/usr/bin/ditto", [app, target], InstallTimeout, context.Cancellation);
        if (!copy.Succeeded())
        {
            if (Directory.Exists(backup))
            {
                if (Directory.Exists(target))
                {
                    Directory.Delete(target, recursive: true);
                }

                Directory.Move(backup, target);
            }

            return JobOutcome.Fail(context, T("Die App konnte nicht nach „Programme“ kopiert werden.", "The app could not be copied to “Applications”."), copy.Output, copy.ExitCode);
        }

        await ProcessRunner.RunAsync("/usr/bin/xattr", ["-dr", "com.apple.quarantine", target], TimeSpan.FromMinutes(1), CancellationToken.None);
        if (Directory.Exists(backup))
        {
            Directory.Delete(backup, recursive: true);
        }

        return new JobOutcome(true, 0, context.Combine(copy.Output));
    }

    /// <summary>A .pkg needs root: as root directly, else through an administrator prompt of macOS.</summary>
    private static async Task<JobOutcome> InstallPackageAsync(string pkg, JobContext context)
    {
        context.Step($"installer -pkg {Path.GetFileName(pkg)} -target /");
        var result = Elevation.IsElevated
            ? await ProcessRunner.RunAsync("/usr/sbin/installer", ["-pkg", pkg, "-target", "/"], InstallTimeout, context.Cancellation)
            : await RunAsAdministratorAsync($"/usr/sbin/installer -pkg {ShellQuote(pkg)} -target /", context);
        return result.Succeeded()
            ? new JobOutcome(true, 0, context.Combine(result.Output))
            : JobOutcome.Fail(context, result.Cancelled ? T("Abgebrochen.", "Canceled.") : T("Die Installation des Pakets ist fehlgeschlagen.", "The installation of the package failed."), result.Output, result.ExitCode);
    }

    private static async Task<JobOutcome> BrewAsync(string verb, string? name, bool cask, JobContext context)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return JobOutcome.Fail(context, T("Für dieses Paket ist kein Homebrew-Name hinterlegt.", "No Homebrew name is set for this package."));
        }

        var brew = PackageManagers.Brew;
        if (brew is null)
        {
            return JobOutcome.Fail(context, T("Homebrew ist nicht installiert (https://brew.sh).", "Homebrew is not installed (https://brew.sh)."));
        }

        var arguments = new List<string> { verb };
        if (cask)
        {
            arguments.Add("--cask");
        }

        arguments.Add(name);
        context.Step($"brew {string.Join(' ', arguments)}");
        context.Report(verb switch { "uninstall" => T("Deinstalliere mit Homebrew …", "Uninstalling with Homebrew …"), "upgrade" => T("Aktualisiere mit Homebrew …", "Updating with Homebrew …"), _ => T("Installiere mit Homebrew …", "Installing with Homebrew …") });
        var result = await ProcessRunner.RunAsync(brew, arguments, InstallTimeout, context.Cancellation,
            environment: new Dictionary<string, string> { ["HOMEBREW_NO_AUTO_UPDATE"] = "1", ["NONINTERACTIVE"] = "1" });
        if (result.Cancelled)
        {
            return new JobOutcome(false, null, context.Combine(result.Output), T("Abgebrochen.", "Canceled."), Cancelled: true);
        }

        return result.Succeeded()
            ? new JobOutcome(true, 0, context.Combine(result.Output))
            : JobOutcome.Fail(context, F("Homebrew meldet Fehler {0}.", "Homebrew reports error {0}.", result.ExitCode), result.Output, result.ExitCode);
    }

    /// <summary>Runs a shell command as root after macOS asked for an administrator ("do shell script … with administrator privileges").</summary>
    internal static Task<ProcessResult> RunAsAdministratorAsync(string shellCommand, JobContext context, TimeSpan? timeout = null)
    {
        var script = $"do shell script \"{shellCommand.Replace("\\", "\\\\").Replace("\"", "\\\"")}\" with administrator privileges";
        return ProcessRunner.RunAsync("/usr/bin/osascript", ["-e", script], timeout ?? InstallTimeout, context.Cancellation);
    }

    internal static string ShellQuote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    private static string? FindApp(string folder, string? appBundleName)
    {
        if (!Directory.Exists(folder))
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(appBundleName))
        {
            var named = Path.Combine(folder, Path.GetFileName(appBundleName));
            if (Directory.Exists(named))
            {
                return named;
            }
        }

        return Directory.EnumerateDirectories(folder, "*.app").FirstOrDefault()
               ?? Directory.EnumerateDirectories(folder).SelectMany(sub => Directory.EnumerateDirectories(sub, "*.app")).FirstOrDefault();
    }

    private static string? AppBundlePath(string? appBundleName) =>
        string.IsNullOrWhiteSpace(appBundleName) ? null : Path.Combine(Applications, Path.GetFileName(appBundleName));
}
