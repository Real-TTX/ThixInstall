using System.Net;
using ThixInstall.Core.Business;
using ThixInstall.Core.Infrastructure;
using ThixInstall.Core.Installers;
using ThixInstall.Core.Models;
using ThixInstall.Core.Platform;
using ThixInstall.Shared;

namespace ThixInstall.Tests;

/// <summary>The rules of the business layer that need no cloud: versions, tickets, recognising apps, the catalog view.</summary>
public sealed class CoreTests
{
    [Theory]
    [InlineData("133.0", "132.0.2", 1)]
    [InlineData("1.95.3", "1.95.3.0", 0)]
    [InlineData("24.09", "24.08", 1)]
    [InlineData("2.3.4-beta", "2.3.4", -1)]
    [InlineData("v3.0.21", "3.0.20", 1)]
    [InlineData("10.0", "9.9.9", 1)]
    [InlineData(null, "1.0", -1)]
    public void Versions_compare_number_by_number(string? left, string? right, int expected) =>
        Assert.Equal(expected, Math.Sign(AppVersion.Compare(left, right)));

    [Fact]
    public void An_update_needs_two_known_versions()
    {
        Assert.True(AppVersion.IsNewer("133.0", "132.0"));
        Assert.False(AppVersion.IsNewer("133.0", "133.0"));
        Assert.False(AppVersion.IsNewer("133.0", null));
        Assert.False(AppVersion.IsNewer(null, "1.0"));
        Assert.False(AppVersion.IsNewer("133.0", "latest"));
    }

    [Fact]
    public void A_ticket_appended_to_a_program_is_found_and_stripped_again()
    {
        var ticket = new BundleTicket("https://install.example.com", "Token1234ABCD");
        var program = Enumerable.Range(0, 5000).Select(index => (byte)index).ToArray();
        using var stream = new MemoryStream([.. program, .. ticket.ToTrailer()]);
        Assert.Equal(ticket, BundleTicket.ReadTrailer(stream));
        Assert.Equal(program.Length, BundleTicket.ProgramLength(stream));

        using var plain = new MemoryStream(program);
        Assert.Null(BundleTicket.ReadTrailer(plain));
        Assert.Equal(program.Length, BundleTicket.ProgramLength(plain));
    }

    [Fact]
    public async Task The_whole_bundle_configuration_is_packed_into_the_program()
    {
        using var data = new TestData();
        var catalog = SampleCatalog.Create();
        var bundle = new BundleDto("Token1234ABCD", "Büro-PC", AppInfo.Os, IncludesAgent: true, CanEnroll: true, "Büro",
            catalog.Packages.Take(3).ToList(), catalog.Scripts, DateTimeOffset.Now);
        var ticket = new BundleTicket("https://unreachable.invalid", "Token1234ABCD", bundle);
        var program = Path.Combine(data.Folder, "ThixInstall-Buero-PC.exe");
        File.WriteAllBytes(program, [.. new byte[2048], .. ticket.ToTrailer()]);

        var read = BundleTicket.ReadTrailer(program);
        Assert.NotNull(read?.Bundle);
        Assert.Equal(["firefox", "chrome", "7zip"], read.Bundle.Packages.Select(package => package.Key));

        // No network needed: the configuration comes from the program itself.
        var loaded = await BundleService.LoadAsync(read);
        Assert.Equal("Büro-PC", loaded.Name);
        var steps = BundleService.PlanSteps(read, loaded);
        Assert.Equal(3 + catalog.Scripts.Count + 1, steps.Count);
        Assert.Equal("ThixInstall installieren (Profil „Büro“)", steps[^1].Title);
    }

    [Theory]
    [InlineData("ftp://install.example.com", "Token1234")]
    [InlineData("https://install.example.com", "short")]
    [InlineData("https://install.example.com", "with/slash1234")]
    public void Odd_tickets_are_refused(string url, string token) => Assert.False(BundleTicket.IsValid(new BundleTicket(url, token)));

    [Fact]
    public void Installing_strips_the_ticket_from_the_copied_program()
    {
        using var data = new TestData();
        var source = Path.Combine(data.Folder, "bundle.exe");
        var target = Path.Combine(data.Folder, "installed.exe");
        File.WriteAllBytes(source, [.. new byte[3000], .. new BundleTicket("https://install.example.com", "Token1234ABCD").ToTrailer()]);
        if (OperatingSystem.IsWindows())
        {
            InstallService.CopyProgram(source, target);
            Assert.Equal(3000, new FileInfo(target).Length);
            Assert.Null(BundleTicket.ReadTrailer(target));
        }
    }

    [Fact]
    public void Apps_are_recognised_by_name_prefix_pattern_product_code_and_bundle()
    {
        var firefox = new InstalledEntry("Mozilla Firefox (x64 de)", "133.0", "Mozilla", "registry", "Mozilla Firefox 133.0 (x64 de)");
        var msi = new InstalledEntry("Something else", "1.0", null, "registry", "{12345678-1234-1234-1234-123456789ABC}");
        var app = new InstalledEntry("Firefox", "133.0", null, "app", "/Applications/Firefox.app");
        var brew = new InstalledEntry("git", "2.47.1", null, "brew", "git");

        Assert.True(InventoryService.Matches(new DetectionRule { DisplayName = "Mozilla Firefox" }, firefox));
        Assert.True(InventoryService.Matches(new DetectionRule { DisplayName = "^Mozilla Firefox \\(x64" }, firefox));
        Assert.False(InventoryService.Matches(new DetectionRule { DisplayName = "Firefox Nightly" }, firefox));
        Assert.True(InventoryService.Matches(new DetectionRule { ProductCode = "{12345678-1234-1234-1234-123456789abc}" }, msi));
        Assert.True(InventoryService.Matches(new DetectionRule { AppBundleName = "Firefox.app" }, app));
        Assert.True(InventoryService.Matches(new DetectionRule { BrewName = "git" }, brew));
        Assert.False(InventoryService.Matches(new DetectionRule { DisplayName = "[" + "unclosed" }, firefox));

        // whole words, and the rule of the catalog for Git
        InstalledEntry Named(string name) => new(name, "2.0", null, "registry", name);
        Assert.False(InventoryService.Matches(new DetectionRule { DisplayName = "Git" }, Named("GitHub CLI")));
        Assert.True(InventoryService.Matches(new DetectionRule { DisplayName = "Notepad++" }, Named("Notepad++ (64-bit x64)")));
        Assert.True(InventoryService.Matches(new DetectionRule { DisplayName = "Audacity" }, Named("Audacity4")));
        var git = new DetectionRule { DisplayName = "^Git( version .*)?$" };
        Assert.True(InventoryService.Matches(git, Named("Git")));
        Assert.True(InventoryService.Matches(git, Named("Git version 2.33.0")));
        Assert.False(InventoryService.Matches(git, Named("Git LFS version 3.7.0")));
        Assert.False(InventoryService.Matches(git, Named("GitHub CLI")));
    }

    [Fact]
    public void Store_apps_are_recognised_by_their_package_family_and_reported_only_from_the_catalog()
    {
        var terminal = InstalledApps.StorePackage("Microsoft.WindowsTerminal_1.25.3131.0_x64__8wekyb3d8bbwe");
        Assert.NotNull(terminal);
        Assert.Equal(("Microsoft.WindowsTerminal_8wekyb3d8bbwe", "1.25.3131.0", "appx"), (terminal.Key, terminal.Version, terminal.Source));
        Assert.Null(InstalledApps.StorePackage("NotAPackageName"));
        Assert.True(InventoryService.Matches(new DetectionRule { PackageFamilyName = "microsoft.windowsterminal_8wekyb3d8bbwe" }, terminal));
        // a provisioned app counts only while no user has it: its version is the one of the bundle
        var packages = InstalledApps.StorePackages(["Microsoft.WindowsTerminal_1.25.3131.0_x64__8wekyb3d8bbwe"],
            ["Microsoft.WindowsTerminal_3001.25.3131.0_neutral_~_8wekyb3d8bbwe", "MSTeams_26334.1.2.3_neutral_~_8wekyb3d8bbwe"]);
        Assert.Equal(["Microsoft.WindowsTerminal 1.25.3131.0", "MSTeams 26334.1.2.3"], packages.Select(entry => $"{entry.Name} {entry.Version}"));
        if (OperatingSystem.IsWindows())
        {
            Assert.Empty(ThixInstall.Core.Platform.Windows.PackageFamily.InstalledPackages("com.example.nothing_8wekyb3d8bbwe"));
        }

        Assert.False(InventoryService.Matches(new DetectionRule { DisplayName = "Microsoft.WindowsTerminal" }, terminal));

        using var data = new TestData();
        data.Install("Microsoft.WindowsTerminal", "1.25.3131.0", "Microsoft.WindowsTerminal_8wekyb3d8bbwe", "appx");
        data.Install("Microsoft.BingNews", "4.7.6002.0", "Microsoft.BingNews_8wekyb3d8bbwe", "appx");
        var store = new PackageDto
        {
            Id = 77, Key = "terminal", Name = "Windows Terminal", Category = "Werkzeuge",
            Install = new InstallPlan { Method = InstallMethod.MicrosoftStore, PackageId = "9N0DX20HK701" },
            Detection = new DetectionRule { PackageFamilyName = "Microsoft.WindowsTerminal_8wekyb3d8bbwe" },
        };
        var report = InventoryService.BuildReport([store]);
        Assert.Equal(["Microsoft.WindowsTerminal"], report.Apps.Select(app => app.Name));
        Assert.Equal(77, report.Apps[0].PackageId);
    }

    [Fact]
    public void Store_apps_and_user_scripts_run_as_the_user_everything_else_in_the_agent()
    {
        var store = new PackageDto
        {
            Id = 1, Key = "whatsapp", Name = "WhatsApp", Category = "Kommunikation",
            Install = new InstallPlan { Method = InstallMethod.MicrosoftStore, PackageId = "9NKSQGP7F2NH" },
        };
        var winget = store with { Install = new InstallPlan { Method = InstallMethod.Winget, PackageId = "Mozilla.Firefox" } };
        Assert.True(JobService.NewJob(ActionKind.Install, ActionOrigin.Device, package: store).RunsAsUser);
        Assert.True(JobService.NewJob(ActionKind.Uninstall, ActionOrigin.Push, package: store).RunsAsUser);
        Assert.False(JobService.NewJob(ActionKind.Install, ActionOrigin.Device, package: winget).RunsAsUser);
        var catalog = SampleCatalog.Create();
        Assert.False(JobService.NewJob(ActionKind.RunScript, ActionOrigin.Device, script: catalog.Scripts.First(script => script.Context == ScriptContext.System)).RunsAsUser);
    }

    [Fact]
    public void Cache_and_package_managers_are_tried_in_the_order_of_the_plan()
    {
        var cached = new InstallPlan
        {
            Method = InstallMethod.Winget, PackageId = "Mozilla.Firefox", WingetId = "Mozilla.Firefox", ChocoId = "firefox",
            DownloadUrl = "/api/v1/downloads/7", InstallerKind = InstallerKind.Exe,
        };
        Assert.Equal([InstallRouteStep.Cache, InstallRouteStep.Winget, InstallRouteStep.Chocolatey], InstallRoutes.ForWindows(cached, hasWinget: true));
        Assert.Equal([InstallRouteStep.Winget, InstallRouteStep.Chocolatey, InstallRouteStep.Cache],
            InstallRoutes.ForWindows(cached with { Route = InstallRoute.PackageManager }, hasWinget: true));
        Assert.Equal([InstallRouteStep.Cache, InstallRouteStep.Chocolatey], InstallRoutes.ForWindows(cached, hasWinget: false));

        // Chocolatey as the source: choco first, winget as its fallback; no download yet: only the package managers
        var choco = new InstallPlan { Method = InstallMethod.Chocolatey, PackageId = "7zip", WingetId = "7zip.7zip" };
        Assert.Equal([InstallRouteStep.Chocolatey, InstallRouteStep.Winget], InstallRoutes.ForWindows(choco, hasWinget: true));
        Assert.Equal("7zip", InstallRoutes.ChocoIdOf(choco));

        // an older cloud sends neither the ids nor the order: the plan's own manager and the cache first, as before
        var old = new InstallPlan { Method = InstallMethod.Winget, PackageId = "Git.Git", DownloadUrl = "/api/v1/downloads/9", InstallerKind = InstallerKind.Exe };
        Assert.Equal([InstallRouteStep.Cache, InstallRouteStep.Winget], InstallRoutes.ForWindows(old, hasWinget: true));

        var cask = new InstallPlan
        {
            Method = InstallMethod.HomebrewCask, PackageId = "firefox", DownloadUrl = "/api/v1/downloads/8", InstallerKind = InstallerKind.Dmg,
            Route = InstallRoute.PackageManager,
        };
        Assert.Equal([InstallRouteStep.Homebrew, InstallRouteStep.Cache], InstallRoutes.ForMac(cask, hasBrew: true));
        Assert.Equal([InstallRouteStep.Cache], InstallRoutes.ForMac(cask, hasBrew: false));
    }

    [Fact]
    public async Task A_failing_way_hands_over_to_the_next_one()
    {
        var context = new JobContext(null, null, (_, _) => { }, CancellationToken.None);
        var tried = new List<InstallRouteStep>();
        var outcome = await InstallRoutes.RunAsync([InstallRouteStep.Cache, InstallRouteStep.Winget, InstallRouteStep.Chocolatey], route =>
        {
            tried.Add(route);
            return route == InstallRouteStep.Cache
                ? throw new HttpRequestException("Die Cloud antwortet nicht.")
                : Task.FromResult(route == InstallRouteStep.Winget ? JobOutcome.Fail(context, "Fehlercode 1.") : new JobOutcome(true, 0, context.Combine("ok")));
        }, context);

        Assert.True(outcome.Succeeded);
        Assert.Equal([InstallRouteStep.Cache, InstallRouteStep.Winget, InstallRouteStep.Chocolatey], tried);
        Assert.Contains("Der Installer aus der Cloud hat nicht geklappt (Die Cloud antwortet nicht.) – versuche winget", outcome.Output);
        Assert.Contains("winget hat nicht geklappt (Fehlercode 1.) – versuche Chocolatey", outcome.Output);
    }

    [Theory]
    [InlineData(true, "Der Download ist abgebrochen.")]
    [InlineData(false, "Der Download-Server antwortet nicht.")]
    public async Task A_download_that_breaks_says_so_in_a_sentence_and_keeps_the_details_in_the_output(bool begins, string expected)
    {
        using var data = new TestData();
        CloudClient.HandlerForTests = () => new BrokenDownload(begins);
        var context = new JobContext("https://unreachable.invalid", null, (_, _) => { }, CancellationToken.None);
        var plan = new InstallPlan { Method = InstallMethod.Winget, DownloadUrl = "/api/v1/downloads/7", InstallerKind = InstallerKind.Exe };
        var exception = await Assert.ThrowsAsync<BusinessException>(() => Downloads.FetchAsync(plan, context));
        Assert.Equal(expected, exception.Message);
        Assert.Contains("the wire is cut", context.Combine(null));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, null, "Diesen Installer gibt es nicht (mehr).")]
    [InlineData(HttpStatusCode.BadGateway, null, "Diesen Installer gibt es nicht (mehr).")]
    [InlineData(HttpStatusCode.OK, "00", "Die heruntergeladene Datei ist beschädigt (Prüfsumme stimmt nicht).")]
    public async Task A_download_the_cloud_refuses_or_damages_hands_over_to_the_next_way(HttpStatusCode status, string? sha256, string reason)
    {
        using var data = new TestData();
        CloudClient.HandlerForTests = () => new Answer(status);
        var context = new JobContext("https://unreachable.invalid", null, (_, _) => { }, CancellationToken.None);
        var plan = new InstallPlan { Method = InstallMethod.Winget, DownloadUrl = "/api/v1/downloads/7", InstallerKind = InstallerKind.Exe, Sha256 = sha256 };
        var tried = new List<InstallRouteStep>();
        async Task<JobOutcome> Run(InstallRouteStep route)
        {
            tried.Add(route);
            return route == InstallRouteStep.Cache
                ? new JobOutcome(true, 0, await Downloads.FetchAsync(plan, context))
                : new JobOutcome(true, 0, context.Combine("ok"));
        }

        var outcome = await InstallRoutes.RunAsync([InstallRouteStep.Cache, InstallRouteStep.Winget], Run, context);
        Assert.True(outcome.Succeeded);
        Assert.Equal([InstallRouteStep.Cache, InstallRouteStep.Winget], tried);
        Assert.Contains($"Der Installer aus der Cloud hat nicht geklappt ({reason}) – versuche winget", outcome.Output);

        // the only way (a Mat app): the job fails with the reason
        var alone = await InstallRoutes.RunAsync([InstallRouteStep.Cache], Run, context);
        Assert.Equal((false, reason), (alone.Succeeded, alone.Message));
    }

    /// <summary>A Mat app came out again after the plan was made: the checksum the own cloud names for the file counts, for every other app only the plan.</summary>
    [Theory]
    [InlineData(InstallMethod.ThixApp, "/api/v1/downloads/7", true, true)]
    [InlineData(InstallMethod.ThixApp, "/api/v1/downloads/7", false, false)]
    [InlineData(InstallMethod.Winget, "/api/v1/downloads/7", true, false)]
    [InlineData(InstallMethod.ThixApp, "https://elsewhere.invalid/app.exe", true, false)]
    public async Task Only_a_mat_app_of_the_own_cloud_may_be_newer_than_its_plan(InstallMethod method, string url, bool isNamedRightly, bool isTaken)
    {
        using var data = new TestData();
        CloudClient.HandlerForTests = () => new NewerRelease(isNamedRightly);
        var context = new JobContext("https://unreachable.invalid", null, (_, _) => { }, CancellationToken.None);
        var plan = new InstallPlan { Method = method, DownloadUrl = url, InstallerKind = InstallerKind.Exe, Sha256 = "00" };
        if (!isTaken)
        {
            await Assert.ThrowsAsync<CloudException>(() => Downloads.FetchAsync(plan, context));
            return;
        }

        var file = await Downloads.FetchAsync(plan, context);
        Assert.Equal("newer", await File.ReadAllTextAsync(file));
        Downloads.Remove(file);
    }

    private sealed class NewerRelease(bool isNamedRightly) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage { RequestMessage = request, Content = new StringContent("newer") };
            response.Headers.Add(ApiContract.ContentSha256Header, isNamedRightly ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("newer"u8)) : "11");
            return Task.FromResult(response);
        }
    }

    private sealed class Answer(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent("""{"message":"Diesen Installer gibt es nicht (mehr)."}""", System.Text.Encoding.UTF8, "application/json"),
        });
    }

    private sealed class BrokenDownload(bool begins) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => begins
            ? Task.FromResult(new HttpResponseMessage { Content = new StreamContent(new CutStream()) })
            : throw new HttpRequestException("the wire is cut");
    }

    private sealed class CutStream : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new HttpIOException(HttpRequestError.ResponseEnded, "the wire is cut");
    }

    [Fact]
    public void The_catalog_view_shows_installed_apps_and_updates()
    {
        using var data = new TestData();
        CatalogService.Store(SampleCatalog.Create());
        if (OperatingSystem.IsMacOS())
        {
            data.Install("Firefox", "132.0", "/Applications/Firefox.app", "app");
            data.Install("7-Zip", "24.09", "/Applications/7-Zip.app", "app");
        }
        else
        {
            data.Install("Firefox (x64 de)", "132.0");
            data.Install("7-Zip 24.09 (x64)", "24.09");
        }

        var snapshot = CatalogService.Snapshot(new HashSet<long>());
        var firefox = snapshot.Apps.Single(app => app.Package.Key == "firefox");
        var sevenZip = snapshot.Apps.Single(app => app.Package.Key == "7zip");
        Assert.True(firefox is { IsInstalled: true, IsUpdateAvailable: true, InstalledVersion: "132.0" });
        Assert.True(sevenZip is { IsInstalled: true, IsUpdateAvailable: false });
        Assert.False(snapshot.Apps.Single(app => app.Package.Key == "git").IsInstalled);
        Assert.Equal(["firefox"], CatalogService.AppsWithUpdates().Select(package => package.Key));
        Assert.Equal(2, snapshot.Scripts.Count);
    }

    [Fact]
    public void Our_own_apps_come_first_in_the_order_of_the_cloud()
    {
        using var data = new TestData();
        var catalog = SampleCatalog.Create();
        CatalogService.Store(catalog with
        {
            Packages = [.. catalog.Packages, SampleCatalog.MatApp(90, "matlauncher", "MatLauncher"), SampleCatalog.MatApp(91, "thixfred", "ThixFred"), SampleCatalog.MatApp(92, "matdo", "MatDo"),
                // an administrator moved one of them: "Browser" is still an ordinary category
                SampleCatalog.MatApp(93, "thixtunnel", "ThixTunnel") with { Category = "Browser" },
                // and put another app beside ours
                SampleCatalog.Package(94, "putty", "PuTTY", "Mat-Apps", "0.81")],
        });
        var snapshot = CatalogService.Snapshot(new HashSet<long>());
        Assert.Equal(["Mat-Apps", "Browser", "Entwicklung", "Medien", "Sicherheit", "Werkzeuge"], snapshot.Categories());
        Assert.Equal(["matlauncher", "thixfred", "matdo", "putty", "thixtunnel", "firefox", "chrome", "vscode"], snapshot.ByCategory().Take(8).Select(app => app.Package.Key));
    }

    [Theory]
    [InlineData("Firefox Setup 133.0.exe", InstallerKind.Exe, "FirefoxSetup133.0.exe")]
    [InlineData("../../evil", InstallerKind.Msi, "evil.msi")]
    [InlineData(null, InstallerKind.Dmg, "installer.dmg")]
    [InlineData("app.msixbundle", InstallerKind.Msix, "app.msixbundle")]
    public void Download_names_are_safe(string? name, InstallerKind kind, string expected) =>
        Assert.Equal(expected, Downloads.SafeFileName(name, kind));

    [Fact]
    public void Server_addresses_get_https_and_lose_the_slash()
    {
        Assert.Equal("https://install.example.com", CloudService.ValidateUrl("install.example.com/"));
        Assert.Equal("http://localhost:4955", CloudService.ValidateUrl("http://localhost:4955"));
        Assert.Throws<BusinessException>(() => CloudService.ValidateUrl(""));
        Assert.Throws<BusinessException>(() => CloudService.ValidateUrl("ftp://x"));
    }

    [Fact]
    public async Task The_process_runner_keeps_the_output_and_the_exit_code()
    {
        var (program, arguments) = OperatingSystem.IsWindows()
            ? ("cmd.exe", new[] { "/c", "echo hallo & exit 3" })
            : ("/bin/sh", new[] { "-c", "echo hallo; exit 3" });
        var result = await ProcessRunner.RunAsync(program, arguments, TimeSpan.FromSeconds(30), CancellationToken.None);
        Assert.Equal(3, result.ExitCode);
        Assert.Contains("hallo", result.Output);

        var (sleep, sleepArguments) = OperatingSystem.IsWindows()
            ? ("powershell.exe", new[] { "-NoProfile", "-Command", "Start-Sleep -Seconds 30" })
            : ("/bin/sh", new[] { "-c", "sleep 30" });
        var stopped = await ProcessRunner.RunAsync(sleep, sleepArguments, TimeSpan.FromSeconds(1), CancellationToken.None);
        Assert.True(stopped.TimedOut);
        Assert.Null(stopped.ExitCode);
    }

    /// <summary>A setup that starts its app at the end: the app inherits the output and keeps it open, the setup is finished all the same.</summary>
    [Fact]
    public async Task The_process_runner_does_not_wait_for_an_app_the_program_started()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = OperatingSystem.IsWindows()
            ? await ProcessRunner.RunAsync("cmd.exe", null, TimeSpan.FromSeconds(60), CancellationToken.None, rawArguments: "/d /c \"echo hallo & start /b ping -n 25 127.0.0.1 & exit 3\"")
            : await ProcessRunner.RunAsync("/bin/sh", ["-c", "echo hallo; sleep 25 & exit 3"], TimeSpan.FromSeconds(60), CancellationToken.None);
        Assert.Equal(3, result.ExitCode);
        Assert.Contains("hallo", result.Output);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 15);
    }
}
