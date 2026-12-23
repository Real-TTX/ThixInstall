using System.Diagnostics;
using System.Net;
using System.Text.Json;
using ThixInstall.Core.Business;
using ThixInstall.Core.Infrastructure;
using ThixInstall.Core.Models;
using ThixInstall.Core.Platform;
using ThixInstall.Shared;

namespace ThixInstall.Tests;

/// <summary>
/// An app that works for hours (ThixShred erases a disk) is never updated while it runs, whoever asks. No test reaches a setup: the cloud only counts
/// the downloads and answers with a few bytes that are no program.
/// </summary>
public sealed class RunningAppTests
{
    private const string Reason = "ThixShred läuft gerade. Beende es zuerst.";
    private static readonly PackageDto Shred = SampleCatalog.MatApp(50, "thixshred", "ThixShred") with { LeaveAloneWhileRunning = true };

    [Fact]
    public async Task Update_all_and_the_automatic_updates_leave_a_running_app_out()
    {
        using var data = new TestData();
        CatalogService.Store(SampleCatalog.Create() with { Packages = [.. SampleCatalog.Create().Packages, Shred] });
        Install(data, "Firefox", "120.0");
        Install(data, "ThixShred", "0.1.1");
        var isRunning = true;
        RunningApps.UseReaderForTests((package, _) => isRunning && package.Key is "thixshred" or "firefox");
        var queued = new List<string>();
        void Record(object? sender, JobRecord job)
        {
            if (job.Kind == ActionKind.Update)
            {
                queued.Add(job.Title);
            }
        }

        JobService.Changed += Record;
        try
        {
            // Firefox runs, too, but its setup is not asked to wait
            var all = await UpdateAllAsync();
            Assert.Equal(["Firefox aktualisieren"], queued);
            Assert.Contains("Nicht aktualisiert, weil sie gerade laufen: ThixShred", all.Output);
            Assert.Contains("1 Updates eingeplant: Firefox", all.Output);
            queued.Clear();
            AgentHost.EnqueueAutomaticUpdates();
            Assert.Equal(["Firefox aktualisieren"], queued);

            // nothing else to update: it does not say that everything is current
            CatalogService.Store(SampleCatalog.Create() with { Packages = [Shred] });
            all = await UpdateAllAsync();
            Assert.Contains("ThixShred", all.Output);
            Assert.DoesNotContain("aktuell.", all.Output);

            queued.Clear();
            isRunning = false;
            await UpdateAllAsync();
            AgentHost.EnqueueAutomaticUpdates();
            Assert.Equal(["ThixShred aktualisieren", "ThixShred aktualisieren"], queued);
        }
        finally
        {
            JobService.Changed -= Record;
        }

        static Task<JobRecord> UpdateAllAsync() => JobService.RunNowAsync(JobService.NewJob(ActionKind.UpdateAll, ActionOrigin.Device), null, CancellationToken.None);
    }

    [Fact]
    public async Task A_job_for_a_running_app_loads_nothing_and_says_what_to_do()
    {
        using var data = new TestData();
        var downloads = new Setup();
        CloudClient.HandlerForTests = () => downloads;
        CatalogService.Store(SampleCatalog.Create() with { Packages = [Shred] });
        Install(data, "ThixShred", "0.1.1");
        RunningApps.UseReaderForTests((_, _) => true);

        // the window hears it at once, an action of the cloud and a job that waited get it as their result
        var refused = Assert.Throws<BusinessException>(() => AgentHost.Enqueue(new JobRequest(ActionKind.Update, Shred.Id), new AgentCaller("anna", false)));
        Assert.Equal(Reason, refused.Message);
        var job = await RunAsync(ActionKind.Update, ActionOrigin.Push);
        Assert.Equal((ActionState.Failed, Reason), (job.State, job.Status));
        Assert.Equal(0, downloads.Count);

        // it is started while its setup is on the way
        var isRunning = false;
        RunningApps.UseReaderForTests((_, _) => isRunning);
        downloads.Sent = () => isRunning = true;
        job = await RunAsync(ActionKind.Install, ActionOrigin.Device);
        Assert.Equal((ActionState.Failed, Reason), (job.State, job.Status));
        Assert.Equal(1, downloads.Count);

        static Task<JobRecord> RunAsync(ActionKind kind, ActionOrigin origin) =>
            JobService.RunNowAsync(JobService.NewJob(kind, origin, package: Shred, cloudUrl: "https://unreachable.invalid"), null, CancellationToken.None);
    }

    [Fact]
    public async Task A_bundle_skips_a_current_app_and_does_not_end_an_older_one()
    {
        using var data = new TestData();
        RunningApps.UseReaderForTests((_, _) => true);
        Install(data, "ThixShred", "0.1.1");
        Install(data, "MatDo", "0.1.42-20261119");
        var run = BundleService.Prepare(BundleTests.Ticket(), BundleTests.Bundle([Shred, SampleCatalog.MatApp(51, "matdo", "MatDo")], []));
        await BundleService.RunAsync(run, (_, _) => { }, CancellationToken.None);
        Assert.Equal([ActionState.Failed, ActionState.Succeeded], run.Steps.Select(step => step.State));
        Assert.Equal(Reason, run.Steps[0].Status);
        Assert.StartsWith("Bereits installiert", run.Steps[1].Status);
    }

    [Theory]
    [InlineData("""{"id":1,"key":"x","name":"X","category":"Mat-Apps","install":{"method":"ThixApp"},"leaveAloneWhileRunning":true}""", true)]
    [InlineData("""{"id":1,"key":"x","name":"X","category":"Mat-Apps","install":{"method":"ThixApp"},"leaveAloneWhileRunning":false}""", false)]
    // an older cloud does not say: careful with our own apps, as before with all others
    [InlineData("""{"id":1,"key":"x","name":"X","category":"Mat-Apps","install":{"method":"ThixApp"}}""", true)]
    [InlineData("""{"id":1,"key":"x","name":"X","category":"Browser","install":{"method":"Winget"}}""", false)]
    [InlineData("""{"id":1,"key":"x","name":"X","category":"Browser","install":{"method":"Winget"},"leaveAloneWhileRunning":true}""", true)]
    public void The_cloud_says_which_app_must_not_be_ended(string json, bool expected)
    {
        using var data = new TestData();
        var package = JsonSerializer.Deserialize<PackageDto>(json, ApiContract.Json)!;
        Assert.Equal(expected, RunningApps.IsProtected(package));

        // a first installation is never refused
        RunningApps.UseReaderForTests((_, _) => true);
        Assert.False(RunningApps.IsLeftAlone(package));
        Install(data, "X", "1.0");
        Assert.Equal(expected, RunningApps.IsLeftAlone(package));
    }

    [Theory]
    [InlineData("\"C:\\Users\\Anna\\AppData\\Local\\Programs\\ThixShred\\ThixShred.exe\" --uninstall", "Platten löschen|ThixShred")]
    [InlineData("C:\\Programme\\ThixShred.exe --uninstall", "Platten löschen|ThixShred")]
    [InlineData("MsiExec.exe /X{8FDBA524-3F38-4330-A912-D86BC667611A}", "Platten löschen")]
    [InlineData(null, "Platten löschen")]
    public void The_program_of_an_installed_app_is_known_from_its_uninstaller(string? command, string expected)
    {
        var installed = new InstalledEntry("Platten löschen", "1.0", null, "registry", "ThixShred", command);
        Assert.Equal(expected.Split('|'), RunningApps.ProgramNames(Shred with { Name = "Platten löschen" }, installed).Order());
    }

    [Fact]
    public void The_system_says_what_runs()
    {
        using var data = new TestData();
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        RunningApps.UseReaderForTests(null);
        using var self = Process.GetCurrentProcess();
        data.Install(self.ProcessName, "1.0");
        data.Install("ThixShred gibt es nicht", "1.0");
        Assert.True(RunningApps.IsLeftAlone(Shred with { Name = self.ProcessName, Detection = null }));
        Assert.False(RunningApps.IsLeftAlone(Shred with { Name = "ThixShred gibt es nicht", Detection = null }));
    }

    private static void Install(TestData data, string name, string version)
    {
        var isMac = OperatingSystem.IsMacOS();
        data.Install(name, version, isMac ? $"/Applications/{name}.app" : "", isMac ? "app" : "registry");
    }

    /// <summary>Counts the downloads; what it sends is no program.</summary>
    private sealed class Setup : HttpMessageHandler
    {
        public int Count { get; private set; }

        public Action? Sent { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Count++;
            Sent?.Invoke();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) });
        }
    }
}
