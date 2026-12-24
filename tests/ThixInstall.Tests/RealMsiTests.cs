using System.Diagnostics;
using ThixInstall.Core.Business;
using ThixInstall.Core.Installers;
using ThixInstall.Core.Platform;
using ThixInstall.Shared;
using Xunit.Abstractions;

namespace ThixInstall.Tests;

/// <summary>
/// Really installs, updates and removes an own app that comes as an .msi. It changes the computer, so it runs only on a throwaway runner of GitHub
/// that asks for it (THIXINSTALL_REAL_MSI = "ThixShot" or "MatTalk"); everywhere else it passes without doing anything.
/// </summary>
public sealed class RealMsiTests(ITestOutputHelper log)
{
    private static readonly string? App = Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" ? Environment.GetEnvironmentVariable("THIXINSTALL_REAL_MSI") : null;

    [Fact]
    public async Task An_own_app_as_msi_is_installed_with_its_options_updated_and_removed()
    {
        if (App is null || !OperatingSystem.IsWindows())
        {
            return;
        }

        using var data = new TestData();
        InventoryService.UseReaderForTests(null);
        RunningApps.UseReaderForTests(null);
        var repository = App == "MatTalk" ? "MatTalkDesktop" : App;
        var package = SampleCatalog.Package(9, App.ToLowerInvariant(), App, "Mat-Apps", "0.0.1") with
        {
            LeaveAloneWhileRunning = false,
            Install = new InstallPlan
            {
                Method = InstallMethod.ThixApp, InstallerKind = InstallerKind.Msi, SilentArguments = ThixAppSetup.MsiQuietArguments, FileName = App + "-win-x64.msi",
                DownloadUrl = $"https://github.com/Real-TTX/{repository}/releases/download/release-channel/{App}-win-x64.msi",
                Choices = new InstallChoices(Autostart: true),
            },
            Installer = new InstallerConfig { Autostart = new InstallerSwitch { Default = false } },
        };
        var program = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", App, App + ".exe");
        Assert.False(File.Exists(program));

        async Task<JobOutcome> RunAsync(Func<JobContext, Task<JobOutcome>> job)
        {
            var outcome = await job(new JobContext(null, null, (_, _) => { }, CancellationToken.None));
            log.WriteLine($"{outcome.Succeeded} {outcome.ExitCode} {outcome.Message}\n{outcome.Output}\n");
            InventoryService.Refresh();
            return outcome;
        }

        var installed = await RunAsync(context => WindowsInstaller.InstallAsync(package, isUpdate: false, context));
        Assert.True(installed.Succeeded, installed.Output);
        Assert.True(File.Exists(program));
        Assert.Contains("--configure --autostart=yes", installed.Output);
        var entry = InventoryService.FindInstalled(package)!;
        log.WriteLine(entry.ToString());
        Assert.NotNull(entry.Version);

        // an update closes the running app and starts it again
        using (Process.Start(program)) { }
        await Task.Delay(TimeSpan.FromSeconds(8));
        Assert.True(RunningApps.IsRunningNow(package), "does not run on this computer");
        var before = Process.GetProcessesByName(App).Select(process => process.Id).ToHashSet();
        var updated = await RunAsync(context => WindowsInstaller.InstallAsync(package, isUpdate: true, context));
        await Task.Delay(TimeSpan.FromSeconds(8));
        var after = Process.GetProcessesByName(App);
        log.WriteLine($"before {string.Join(',', before)}, after {string.Join(',', after.Select(process => process.Id))}");
        Assert.True(updated.Succeeded, updated.Output);
        Assert.Contains(after, process => !before.Contains(process.Id));

        foreach (var process in after)
        {
            process.Kill();
        }

        await Task.Delay(TimeSpan.FromSeconds(2));
        var removed = await RunAsync(context => WindowsInstaller.UninstallAsync(package, InventoryService.FindInstalled(package), context));
        Assert.True(removed.Succeeded, removed.Output);
        Assert.False(File.Exists(program));
        Assert.Null(InventoryService.FindInstalled(package));
    }
}
