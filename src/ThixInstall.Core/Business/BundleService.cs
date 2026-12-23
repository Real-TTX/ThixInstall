using ThixInstall.Core.Infrastructure;
using ThixInstall.Core.Models;
using ThixInstall.Core.Platform;
using ThixInstall.Shared;

namespace ThixInstall.Core.Business;

/// <summary>
/// The bundle runner: a ThixInstall that carries a <see cref="BundleTicket"/> installs what somebody picked on the start
/// page of the cloud, one item after the other, like Ninite: apps that are current are skipped, older ones updated, then
/// the scripts run. A bundle "with ThixInstall" then installs ThixInstall itself and connects it to the cloud with the
/// bundle's token (the device belongs to whoever made the bundle and gets its profile).
/// </summary>
public static class BundleService
{
    /// <summary>The argument that names a ticket: "--bundle &lt;cloud&gt; &lt;token&gt;".</summary>
    public const string BundleArgument = "--bundle";

    private static Func<JobRecord, Action<JobRecord>, CancellationToken, Task<JobRecord>>? _stepRunnerForTests;
    private static Func<Task<string>>? _agentInstallerForTests;

    /// <summary>
    /// The ticket of this start: appended to the program (Windows), a .thixinstall file as argument or next to the app
    /// (macOS: the zip of the cloud has it beside ThixInstall.app), or "--bundle &lt;cloud&gt; &lt;token&gt;".
    /// </summary>
    public static BundleTicket? FindTicket(string[] args)
    {
        var index = Array.IndexOf(args, BundleArgument);
        if (index >= 0 && index + 2 < args.Length)
        {
            var ticket = new BundleTicket(args[index + 1], args[index + 2]);
            return BundleTicket.IsValid(ticket) ? ticket : null;
        }

        foreach (var argument in args.Where(argument => argument.EndsWith(BundleTicket.FileExtension, StringComparison.OrdinalIgnoreCase)))
        {
            if (ReadTicketFile(argument) is { } fromFile)
            {
                return fromFile;
            }
        }

        if (OperatingSystem.IsWindows() && Environment.ProcessPath is { } program && BundleTicket.ReadTrailer(program) is { } appended)
        {
            return appended;
        }

        if (OperatingSystem.IsMacOS() && MacAppBundle.Current is { } bundle && !bundle.StartsWith("/Applications/", StringComparison.Ordinal))
        {
            var folder = Path.GetDirectoryName(bundle);
            if (folder is not null)
            {
                foreach (var file in Directory.EnumerateFiles(folder, "*" + BundleTicket.FileExtension))
                {
                    if (ReadTicketFile(file) is { } beside)
                    {
                        return beside;
                    }
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The configuration of the bundle: the one packed into the program (normal case), else the cloud's (a ticket of an
    /// older cloud, or "--bundle url token").
    /// </summary>
    public static async Task<BundleDto> LoadAsync(BundleTicket ticket, CancellationToken cancellationToken = default)
    {
        if (ticket.Bundle is { } packed)
        {
            return packed.Os == AppInfo.Os
                ? packed
                : throw new BusinessException(F("Dieses Paket ist für {0} gedacht.", "This package is meant for {0}.", packed.Os == TargetOs.MacOS ? "macOS" : "Windows"));
        }

        try
        {
            using var client = CloudClient.Create(ticket.CloudUrl);
            var bundle = await client.GetBundleAsync(ticket.Token, AppInfo.Architecture, cancellationToken);
            if (bundle.Os != AppInfo.Os)
            {
                throw new BusinessException(F("Dieses Paket ist für {0} gedacht.", "This package is meant for {0}.", bundle.Os == TargetOs.MacOS ? "macOS" : "Windows"));
            }

            return bundle;
        }
        catch (CloudException exception)
        {
            throw new BusinessException(exception.StatusCode == System.Net.HttpStatusCode.NotFound
                ? T("Dieses Paket gibt es in der Cloud nicht (mehr).", "This package is not in the Cloud (anymore).")
                : exception.Message);
        }
        catch (HttpRequestException exception)
        {
            throw new BusinessException(F("Die Cloud {0} ist nicht erreichbar: {1}", "The Cloud {0} cannot be reached: {1}", ticket.CloudUrl, exception.Message));
        }
    }

    /// <summary>The steps of a bundle, before anything ran (the window shows them as a list).</summary>
    public static IReadOnlyList<JobRecord> PlanSteps(BundleTicket ticket, BundleDto bundle)
    {
        var steps = new List<JobRecord>();
        foreach (var package in bundle.Packages)
        {
            steps.Add(JobService.NewJob(ActionKind.Install, ActionOrigin.Bundle, package: package, cloudUrl: ticket.CloudUrl));
        }

        foreach (var script in bundle.Scripts)
        {
            steps.Add(JobService.NewJob(ActionKind.RunScript, ActionOrigin.Bundle, script: script, cloudUrl: ticket.CloudUrl));
        }

        if (bundle.IncludesAgent && bundle.CanEnroll)
        {
            steps.Add(JobService.NewJob(ActionKind.Install, ActionOrigin.Bundle, cloudUrl: ticket.CloudUrl,
                title: bundle.ProfileName is null ? T("ThixInstall installieren und verbinden", "Install and connect ThixInstall") : F("ThixInstall installieren (Profil „{0}“)", "Install ThixInstall (profile “{0}”)", bundle.ProfileName)));
        }

        return steps;
    }

    /// <summary>The run of a bundle with all its steps open.</summary>
    public static BundleRun Prepare(BundleTicket ticket, BundleDto bundle) => new(ticket, bundle, PlanSteps(ticket, bundle));

    /// <summary>
    /// A failed step runs again: behind the open steps while the run goes on, else with the next <see cref="RunAsync"/>
    /// (the caller starts it when none is running). False when the step did not fail.
    /// </summary>
    public static bool Retry(BundleRun run, int index)
    {
        if (run.Reopen(index) is not { } step)
        {
            return false;
        }

        Log.Info($"Bundle step \"{step.Title}\" is tried again");
        return true;
    }

    /// <summary>
    /// Runs the open steps one by one until none is left; <paramref name="progress"/> gets every change of a step (index,
    /// step). An app that is installed and current is skipped, an older one updated. After a cancel the open steps end as
    /// cancelled.
    /// </summary>
    public static async Task RunAsync(BundleRun run, Action<int, JobRecord> progress, CancellationToken cancellationToken)
    {
        AppPaths.KeepLogDirectory();
        await Task.Run(InventoryService.Refresh, CancellationToken.None);
        while (run.TakeNext() is { } index)
        {
            var step = run.Steps[index];
            var gate = new object();
            var ended = false;

            // the progress of a download comes from other threads, also after the step has ended
            void Report(JobRecord update)
            {
                lock (gate)
                {
                    if (ended)
                    {
                        return;
                    }

                    ended = update.IsFinished;
                    run.Set(index, update);
                    progress(index, update);
                }

                if (update.IsFinished)
                {
                    LogEnd(update);
                }
            }

            if (cancellationToken.IsCancellationRequested)
            {
                Report(step with { State = ActionState.Cancelled, Status = T("Abgebrochen", "Canceled") });
                continue;
            }

            try
            {
                if (step.Package is { } package)
                {
                    var installed = InventoryService.FindInstalled(package);
                    if (installed is not null && !AppVersion.IsNewer(package.LatestVersion, installed.Version))
                    {
                        Report(step with { State = ActionState.Succeeded, Status = F("Bereits installiert ({0})", "Already installed ({0})", installed.Version ?? T("aktuell", "current")), InstalledVersion = installed.Version });
                        continue;
                    }

                    if (installed is not null)
                    {
                        step = step with { Kind = ActionKind.Update, Title = JobService.TitleFor(ActionKind.Update, package.Name) };
                    }

                    Report(await RunStep(step, Report, cancellationToken));
                }
                else if (step.Script is not null)
                {
                    Report(await RunStep(step, Report, cancellationToken));
                }
                else
                {
                    step = step with { StartedAt = DateTimeOffset.Now };
                    Report(step with { State = ActionState.Running, Status = T("Installiere ThixInstall …", "Installing ThixInstall …") });
                    var message = await (_agentInstallerForTests is { } installer ? installer() : InstallAgentAsync(run.Ticket, run.Bundle, cancellationToken));
                    Report(step with { State = ActionState.Succeeded, Status = message, FinishedAt = DateTimeOffset.Now });
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Report(step with { State = ActionState.Cancelled, Status = T("Abgebrochen", "Canceled"), FinishedAt = DateTimeOffset.Now });
            }
            catch (Exception exception)
            {
                // whatever it was: the other steps still run, and the window can be closed
                Log.Error($"Bundle step {step.Title} failed", exception);
                Report(step with { State = ActionState.Failed, Status = exception.Message, Output = exception.Message, FinishedAt = DateTimeOffset.Now });
            }
        }
    }

    /// <summary>
    /// The end of a step in the log, a failed one with its reason, exit code and the output of the installer: that is what
    /// "Protokoll öffnen" is for. Not the output of a script: a shell repeats the line that failed, and scripts are never logged.
    /// </summary>
    private static void LogEnd(JobRecord step)
    {
        var end = $"Bundle step \"{step.Title}\" ended: {step.State}{(step.ExitCode is { } code ? $" ({code})" : "")}{(step.Status is { } status ? $" – {status}" : "")}";
        if (step.State != ActionState.Failed)
        {
            Log.Info(end);
            return;
        }

        var hasOutput = step.Script is null && !string.IsNullOrWhiteSpace(step.Output) && step.Output != step.Status;
        Log.Error(hasOutput ? end + Environment.NewLine + step.Output : end);
    }

    /// <summary>Tests play the installation of ThixInstall itself; null = the real one.</summary>
    internal static void UseAgentInstallerForTests(Func<Task<string>>? installer) => _agentInstallerForTests = installer;

    /// <summary>Tests play the installers and scripts of a bundle; null = the real ones.</summary>
    internal static void UseStepRunnerForTests(Func<JobRecord, Action<JobRecord>, CancellationToken, Task<JobRecord>>? runner) => _stepRunnerForTests = runner;

    private static Task<JobRecord> RunStep(JobRecord step, Action<JobRecord> report, CancellationToken cancellationToken) =>
        _stepRunnerForTests is { } runner ? runner(step, report, cancellationToken) : JobService.RunNowAsync(step, report, cancellationToken);

    /// <summary>
    /// Installs ThixInstall for good and connects it with the bundle's token, before the agent starts: Windows into the
    /// program folder with the service (this process runs elevated), macOS into /Applications with the autostart.
    /// </summary>
    private static async Task<string> InstallAgentAsync(BundleTicket ticket, BundleDto bundle, CancellationToken cancellationToken)
    {
        var program = Environment.ProcessPath ?? throw new BusinessException(T("Das Programm von ThixInstall wurde nicht gefunden.", "The ThixInstall program was not found."));
        if (OperatingSystem.IsWindows())
        {
            InstallService.Install(program, InstallerOptions.Defaults, Log.Info, startService: false);
            AppPaths.IsMachineAgent = true;
            SettingsStore.Reset();
            var info = await CloudService.ConnectAsync(new ConnectRequest(ticket.CloudUrl, null, null, null, null), ticket.Token, startLoop: false, cancellationToken);
            InstallService.StartAgentService(Log.Info);
            return F("Installiert und verbunden mit {0}", "Installed and connected to {0}", info.UserDisplayName);
        }

        if (OperatingSystem.IsMacOS())
        {
            var installed = MacAppBundle.InstallIntoApplications();
            var info = await CloudService.ConnectAsync(new ConnectRequest(ticket.CloudUrl, null, null, null, null), ticket.Token, startLoop: false, cancellationToken);
            InstallerOptions.Apply(InstallerOptions.Defaults, installed, Log.Info);
            return F("Installiert und verbunden mit {0}", "Installed and connected to {0}", info.UserDisplayName);
        }

        throw new BusinessException(T("ThixInstall gibt es für dieses System nicht.", "ThixInstall is not available for this system."));
    }

    /// <summary>After the bundle: start the installed app (macOS; on Windows the not elevated starter does it).</summary>
    public static void OpenInstalledApp()
    {
        if (OperatingSystem.IsMacOS())
        {
            ProcessRunner.ReadOutput("/usr/bin/open", "-a", "/Applications/ThixInstall.app");
        }
    }

    private static BundleTicket? ReadTicketFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length < 4 * 1024 * 1024 ? BundleTicket.FromJson(File.ReadAllText(path)) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
