using System.Diagnostics;
using ThixInstall.Core.Business;
using ThixInstall.Core.Installers;
using ThixInstall.Core.Platform;
using ThixInstall.Shared;
using Xunit.Abstractions;

namespace ThixInstall.Tests;

/// <summary>
/// Really installs, updates and removes an own app that comes as an .msi. It changes the computer, so it runs only on a throwaway runner of GitHub
/// that asks for it (THIXINSTALL_REAL_MSI = "ThixShot" or "MatTalk", THIXINSTALL_REAL_MSI_OLDER = the tag of an older release to update from: the
/// same .msi once more is no update for Windows); everywhere else it passes without doing anything. "Notion" does the same with an MSIX app of the
/// live catalog, which only its package family names.
/// </summary>
public sealed class RealMsiTests(ITestOutputHelper log)
{
    private static readonly string? App = Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" ? Environment.GetEnvironmentVariable("THIXINSTALL_REAL_MSI") : null;

    private static readonly string? Older = Environment.GetEnvironmentVariable("THIXINSTALL_REAL_MSI_OLDER") is { Length: > 0 } tag ? tag : null;

    [Fact]
    public async Task An_own_app_as_msi_is_installed_with_its_options_updated_and_removed()
    {
        if (App is null or "Notion" || !OperatingSystem.IsWindows())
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

        var first = Older is null ? package : package with { Install = package.Install with { DownloadUrl = package.Install.DownloadUrl!.Replace("release-channel", Older, StringComparison.Ordinal) } };
        var installed = await RunAsync(context => WindowsInstaller.InstallAsync(first, isUpdate: false, context));
        Assert.True(installed.Succeeded, installed.Output);
        Assert.True(File.Exists(program));
        Assert.Contains("--configure --autostart=yes", installed.Output);
        Assert.Null(installed.Message);
        var entry = InventoryService.FindInstalled(package)!;
        log.WriteLine(entry.ToString());
        Assert.NotNull(entry.Version);

        // it starts at sign-in, so it runs right away; an update closes it and starts it again, also when nothing was read about the computer yet
        await Task.Delay(TimeSpan.FromSeconds(8));
        Assert.True(RunningApps.IsRunningNow(package), "does not run");
        // quietly, as at sign-in: no window on the screen
        Assert.All(Process.GetProcessesByName(App), process => Assert.True(process.MainWindowHandle == 0 || App == "MatTalk", "opened its window"));
        if (Older is not null)
        {
            InventoryService.UseReaderForTests(() => []);
            InventoryService.Refresh();
            InventoryService.UseReaderForTests(null);
            var before = Process.GetProcessesByName(App).Select(process => process.Id).ToHashSet();
            var updated = await RunAsync(context => WindowsInstaller.InstallAsync(package, isUpdate: true, context));
            await Task.Delay(TimeSpan.FromSeconds(8));
            var after = Process.GetProcessesByName(App).Select(process => process.Id).ToList();
            var now = InventoryService.FindInstalled(package)!.Version;
            log.WriteLine($"before {string.Join(',', before)}, after {string.Join(',', after)}; {entry.Version} → {now}, file {FileVersionInfo.GetVersionInfo(program).ProductVersion}");
            Assert.True(updated.Succeeded, updated.Output);
            Assert.True(AppVersion.IsNewer(now, entry.Version));
            Assert.NotEmpty(after);
            // only in the tray it goes on until its next start, and the message says so
            Assert.Equal(after.Any(before.Contains), updated.Message is not null);
        }

        foreach (var process in Process.GetProcessesByName(App))
        {
            process.Kill();
        }

        await Task.Delay(TimeSpan.FromSeconds(2));
        var removed = await RunAsync(context => WindowsInstaller.UninstallAsync(package, InventoryService.FindInstalled(package), context));
        Assert.True(removed.Succeeded, removed.Output);
        Assert.False(File.Exists(program));
        Assert.Null(InventoryService.FindInstalled(package));
    }

    [Fact]
    public async Task An_msix_app_is_recognised_by_its_family_and_removed()
    {
        if (App != "Notion" || !OperatingSystem.IsWindows())
        {
            return;
        }

        using var data = new TestData();
        InventoryService.UseReaderForTests(null);
        const string cloud = "https://install.matcloud.info";
        using var http = new HttpClient();
        using var catalog = System.Text.Json.JsonDocument.Parse(await http.GetStringAsync(cloud + "/api/v1/catalog?os=windows&arch=x64"));
        var entry = catalog.RootElement.GetProperty("packages").EnumerateArray().Single(p => p.GetProperty("key").GetString() == "notion");
        var package = System.Text.Json.JsonSerializer.Deserialize<PackageDto>(entry.GetRawText(), ApiContract.Json)!;
        package = package with
        {
            Install = package.Install! with { DownloadUrl = cloud + package.Install.DownloadUrl },
            Detection = new DetectionRule { DisplayName = "Notion", PackageFamilyName = "com.notion.app.desktop.notion_87smfmv0eebam" },
        };
        Assert.Equal(InstallerKind.Msix, package.Install.InstallerKind);
        var context = new JobContext(null, null, (_, _) => { }, CancellationToken.None);
        var installed = await WindowsInstaller.InstallAsync(package, isUpdate: false, context);
        log.WriteLine($"{installed.Succeeded} {installed.ExitCode} {installed.Message}\n{installed.Output}\n");
        Assert.True(installed.Succeeded);
        InventoryService.Refresh();
        var found = InventoryService.FindInstalled(package);
        log.WriteLine($"{found}; catalog {package.LatestVersion}");
        Assert.NotNull(found);
        Assert.False(AppVersion.IsNewer(package.LatestVersion, found.Version));

        var removed = await WindowsInstaller.UninstallAsync(package, found, context);
        log.WriteLine($"{removed.Succeeded} {removed.ExitCode} {removed.Message}\n{removed.Output}\n");
        Assert.True(removed.Succeeded);
        InventoryService.Refresh();
        Assert.Null(InventoryService.FindInstalled(package));
    }
}
