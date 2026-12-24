using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using ThixInstall.Bundle;
using ThixInstall.Controls;
using ThixInstall.Core.Business;
using ThixInstall.Core.Infrastructure;
using ThixInstall.Core.Models;
using ThixInstall.Shared;

namespace ThixInstall.Tests;

/// <summary>
/// The bundle runner: trying a failed step again (with a real script, and with the order of the open steps), and its window in every state, driven by
/// <see cref="StepPlayer"/> instead of real installers. With THIXINSTALL_SCREENSHOTS the states are kept as pictures in light and dark.
/// </summary>
public sealed class BundleTests
{
    [Fact]
    public async Task A_failed_script_runs_again_and_succeeds()
    {
        using var data = new TestData();
        // the first run leaves a mark and fails, the second one finds it
        var mark = Path.Combine(data.Folder, "mark");
        var script = SampleCatalog.Script(1, "Zweimal", ScriptContext.User, OperatingSystem.IsWindows()
            ? $"if (Test-Path '{mark}') {{ exit 0 }}\nNew-Item '{mark}' -ItemType File | Out-Null\nexit 3"
            : $"[ -f '{mark}' ] && exit 0\ntouch '{mark}'\nexit 3");
        var run = BundleService.Prepare(Ticket(), Bundle([], [script, SampleCatalog.Script(2, "Gut", ScriptContext.User, "exit 0")]));

        await BundleService.RunAsync(run, (_, _) => { }, CancellationToken.None);
        Assert.Equal([ActionState.Failed, ActionState.Succeeded], run.Steps.Select(step => step.State));
        Assert.Contains("Code 3", run.Steps[0].Status);
        Assert.False(run.HasOpenSteps);

        Assert.False(BundleService.Retry(run, 1), "a step that succeeded does not run again");
        Assert.True(BundleService.Retry(run, 0));
        Assert.True(run.HasOpenSteps);
        Assert.Equal((ActionState.Pending, null), (run.Steps[0].State, run.Steps[0].Status));
        var changes = new ConcurrentQueue<int>();
        await BundleService.RunAsync(run, (index, _) => changes.Enqueue(index), CancellationToken.None);
        Assert.Equal([ActionState.Succeeded, ActionState.Succeeded], run.Steps.Select(step => step.State));
        Assert.All(changes, index => Assert.Equal(0, index));
    }

    [Fact]
    public async Task A_step_tried_again_during_the_run_goes_behind_the_open_ones_and_before_thixinstall()
    {
        using var data = new TestData();
        using var player = new StepPlayer();
        var catalog = SampleCatalog.Create();
        var run = BundleService.Prepare(Ticket(), Bundle(catalog.Packages.Take(3), [], withAgent: true));
        var order = new ConcurrentQueue<int>();
        using var cancel = new CancellationTokenSource();
        var running = BundleService.RunAsync(run, (index, step) =>
        {
            if (step is { State: ActionState.Running, Status: null })
            {
                order.Enqueue(index);
            }
        }, cancel.Token);

        (await player.NextAsync("Firefox")).Fail("Der Download ist abgebrochen.");
        var chrome = await player.NextAsync("Google Chrome");
        Assert.True(BundleService.Retry(run, 0));
        Assert.False(BundleService.Retry(run, 0), "it waits already");
        Assert.False(BundleService.Retry(run, 1), "it runs");
        chrome.Succeed();
        (await player.NextAsync("7-Zip")).Succeed();
        var again = await player.NextAsync("Firefox");
        // the cancel leaves ThixInstall itself out: the test never installs it
        cancel.Cancel();
        again.Succeed();
        await running;
        Assert.Equal([0, 1, 2, 0], order);
        Assert.Equal([ActionState.Succeeded, ActionState.Succeeded, ActionState.Succeeded, ActionState.Cancelled], run.Steps.Select(step => step.State));
        Assert.False(run.IsAgentInstalled);
    }

    [Fact]
    public async Task ThixInstall_itself_was_installed_not_already_there_and_the_log_stays_in_one_place()
    {
        using var data = new TestData();
        using var player = new StepPlayer();
        var logs = AppPaths.LogDirectory;
        BundleService.UseAgentInstallerForTests(() =>
        {
            // what the real installation does on Windows: from here on this process works on the machine's data
            AppPaths.IsMachineAgent = true;
            return Task.FromResult("Installiert und verbunden mit Anna");
        });
        try
        {
            var script = SampleCatalog.Script(1, "Schlecht", ScriptContext.User, "");
            var run = BundleService.Prepare(Ticket(), Bundle(Apps("vlc", "zoom"), [script], withAgent: true));
            var running = BundleService.RunAsync(run, (_, _) => { }, CancellationToken.None);
            (await player.NextAsync("VLC media player")).Fail("Fehlercode 1603 (0x00000643).", 1603, "msiexec /i vlc.msi /qn\nEin schwerer Fehler.");
            (await player.NextAsync("Zoom")).Succeed();
            (await player.NextAsync("Schlecht")).Fail("Das Skript endete mit Code 1.", 1, "Zeile aus dem Skript");
            await running;

            Assert.True(run.IsAgentInstalled);
            Assert.NotNull(run.Steps[^1].StartedAt);
            Assert.Equal("", new BundleStepViewModel(3, run.Steps[^1]).StateText);

            Assert.Equal(logs, AppPaths.LogDirectory);
            Assert.StartsWith(logs, Log.Location);
            var log = File.ReadAllText(Log.Location);
            Assert.Contains("VLC media player", log);
            Assert.Contains("Failed (1603) – Fehlercode 1603", log);
            Assert.Contains("Ein schwerer Fehler.", log);
            Assert.Contains("Failed (1) – Das Skript endete mit Code 1.", log);
            Assert.DoesNotContain("Zeile aus dem Skript", log);
        }
        finally
        {
            BundleService.UseAgentInstallerForTests(null);
            AppPaths.IsMachineAgent = false;
        }
    }

    [Fact]
    public async Task A_step_that_throws_or_reports_late_does_not_stop_the_run()
    {
        using var data = new TestData();
        Action<JobRecord>? late = null;
        JobRecord? running = null;
        BundleService.UseStepRunnerForTests((step, report, _) =>
        {
            if (step.Package!.Key == "firefox")
            {
                throw new InvalidOperationException("Kaputt.");
            }

            late = report;
            running = step with { State = ActionState.Running, Progress = 0.9 };
            return Task.FromResult(step with { State = ActionState.Succeeded });
        });
        try
        {
            var run = BundleService.Prepare(Ticket(), Bundle(SampleCatalog.Create().Packages.Take(2), []));
            await BundleService.RunAsync(run, (_, _) => { }, CancellationToken.None);
            late!(running!);
            Assert.Equal([ActionState.Failed, ActionState.Succeeded], run.Steps.Select(step => step.State));
            Assert.Equal("Kaputt.", run.Steps[0].Status);
        }
        finally
        {
            BundleService.UseStepRunnerForTests(null);
        }
    }

    [AvaloniaTheory]
    [InlineData("light")]
    [InlineData("dark")]
    public void The_window_shows_the_run_and_tries_a_failed_step_again(string theme)
    {
        using var data = new TestData();
        using var player = new StepPlayer();
        using var look = new Look(theme);
        data.Install("Firefox (x64 de)", "133.0", OperatingSystem.IsMacOS() ? "/Applications/Firefox.app" : "", OperatingSystem.IsMacOS() ? "app" : "registry");
        var agentInstalled = (bool?)null;
        var window = Open(Bundle(Apps("firefox", "vlc", "zoom", "matlauncher", "7zip", "libreoffice", "matphoto"), [SampleCatalog.Script(1, "Dateiendungen anzeigen", ScriptContext.User, "") with { Key = "win-show-extensions" }]),
            result => agentInstalled = result);

        // Firefox is there and current: no installer runs for it
        var vlc = player.Next(window, "VLC media player");
        var row = Row(window, "VLC media player");
        Assert.Equal("Deine Apps werden installiert", window.Headline.Text);
        Assert.StartsWith("1 von 8 fertig.", window.Subline.Text);
        Assert.Equal((true, true, "wird installiert", 1d), (row.IsRunning, row.IsUnknown, row.StateText, Filled(row)));
        Assert.Equal("war schon da", Row(window, "Firefox").StateText);
        vlc.Report("Lade herunter …", 0.43);
        UiTests.WaitUntil(window, () => row.StateText == "43 % geladen");
        Assert.Equal((false, 0.43), (row.IsUnknown, Filled(row)));
        UiTests.Save(window, $"runner-download-{theme}");
        vlc.Report("Installiere VLC media player …", null);
        UiTests.WaitUntil(window, () => row.IsUnknown);
        Assert.Equal(("wird installiert", 1d), (row.StateText, Filled(row)));
        vlc.Succeed();
        player.Next(window, "Zoom").Fail("Der Download ist abgebrochen.");
        player.Next(window, "MatLauncher").Succeed();
        player.Next(window, "7-Zip").Succeed();
        var libreOffice = player.Next(window, "LibreOffice");
        Assert.StartsWith("4 von 8 fertig.", window.Subline.Text);
        Assert.Equal(["Zoom", "LibreOffice", "MatPhoto", "Dateiendungen anzeigen", "Firefox", "VLC media player", "MatLauncher", "7-Zip"], Names(window));
        UiTests.Settle(window, 40);
        UiTests.Save(window, $"runner-running-{theme}");

        // "Erneut versuchen" puts the step behind the waiting ones.
        Retry(window, "Zoom");
        Assert.Equal(["LibreOffice", "MatPhoto", "Dateiendungen anzeigen", "Zoom", "Firefox"], Names(window).Take(5));
        libreOffice.Succeed();
        player.Next(window, "MatPhoto").Succeed();
        player.Next(window, "Dateiendungen anzeigen").Fail("Das Skript endete mit Code 1.");
        player.Next(window, "Zoom").Fail("Der Server antwortet nicht.");
        UiTests.WaitUntil(window, () => window.DoneButton.IsVisible);
        Assert.Equal("6 von 8 installiert", window.Headline.Text);
        Assert.Equal("2 fehlen noch.", window.Subline.Text);
        Assert.True(window.LogButton.IsVisible);
        Assert.False(window.CancelButton.IsVisible);
        UiTests.Settle(window, 40);
        UiTests.Save(window, $"runner-failed-{theme}");

        // the run is over: a retry starts it again, one after the other
        Retry(window, "Zoom");
        Retry(window, "Dateiendungen anzeigen");
        var zoom = player.Next(window, "Zoom");
        Assert.False(window.DoneButton.IsVisible);
        Assert.True(window.CancelButton is { IsVisible: true, IsEnabled: true });
        zoom.Succeed();
        player.Next(window, "Dateiendungen anzeigen").Succeed();
        UiTests.WaitUntil(window, () => window.DoneButton.IsVisible);
        Assert.Equal("Alles drauf.", window.Headline.Text);
        Assert.DoesNotContain(Rows(window), step => step.IsRunning);
        Assert.False(window.LogButton.IsVisible);
        UiTests.Settle(window, 40);
        UiTests.Save(window, $"runner-done-{theme}");
        window.DoneButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(agentInstalled);
        Assert.Equal(["VLC media player", "Zoom", "MatLauncher", "7-Zip", "LibreOffice", "MatPhoto", "Dateiendungen anzeigen", "Zoom", "Zoom", "Dateiendungen anzeigen"], player.Started);
    }

    [AvaloniaTheory]
    [InlineData("light")]
    [InlineData("dark")]
    public void The_window_asks_to_quit_an_app_that_must_not_be_ended(string theme)
    {
        using var data = new TestData();
        using var look = new Look(theme);
        var isRunning = true;
        RunningApps.UseReaderForTests((_, _) => isRunning);
        foreach (var name in new[] { "ThixShred", "MatLauncher" })
        {
            data.Install(name, name == "ThixShred" ? "0.1.1" : "0.1.42-20261119", OperatingSystem.IsMacOS() ? $"/Applications/{name}.app" : "", OperatingSystem.IsMacOS() ? "app" : "registry");
        }

        // no player: the real job refuses before anything is loaded
        var window = Open(Bundle([.. Apps("matlauncher"), SampleCatalog.MatApp(9, "thixshred", "ThixShred") with { LeaveAloneWhileRunning = true }], []), _ => { });
        UiTests.WaitUntil(window, () => window.DoneButton.IsVisible);
        Assert.Equal("ThixShred läuft gerade. Beende es zuerst.", Row(window, "ThixShred").Reason);
        Assert.Equal("1 von 2 installiert", window.Headline.Text);
        UiTests.Settle(window, 40);
        UiTests.Save(window, $"runner-app-runs-{theme}");

        isRunning = false;
        using var player = new StepPlayer();
        Retry(window, "ThixShred");
        player.Next(window, "ThixShred").Succeed();
        UiTests.WaitUntil(window, () => window.DoneButton.IsVisible);
        Assert.Equal("Alles drauf.", window.Headline.Text);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Closing_during_the_run_cancels_it_and_the_running_row_stays_in_sight(string theme)
    {
        using var data = new TestData();
        using var player = new StepPlayer();
        using var look = new Look(theme);
        var closed = 0;
        var many = AppNames.Take(7).Concat(MatApps).Concat(AppNames.Skip(7)).Take(24).ToDictionary();
        var window = Open(Bundle(Apps([.. many.Keys]), []), _ => closed++);
        // the failed ones stand above: more than fit
        foreach (var name in many.Values.Take(12))
        {
            player.Next(window, name).Fail("Der Download ist abgebrochen.");
        }

        var current = player.Next(window, many.Values.ElementAt(12));
        UiTests.Settle(window, 40);
        var running = window.Steps.ContainerFromIndex(12)!;
        Assert.True(((BundleStepViewModel)running.DataContext!).IsRunning);
        Assert.InRange(running.TranslatePoint(default, window.Scroller)!.Value.Y, 1, window.Scroller.Bounds.Height - running.Bounds.Height);
        UiTests.Save(window, $"runner-many-{theme}");

        // the X does not close a running installation, it cancels; the running step still ends
        window.Close();
        UiTests.Settle(window);
        Assert.Equal(0, closed);
        Assert.False(window.CancelButton.IsEnabled);
        Assert.StartsWith("Wird abgebrochen.", window.Subline.Text);
        UiTests.Save(window, $"runner-cancelling-{theme}");
        current.Succeed();
        UiTests.WaitUntil(window, () => window.DoneButton.IsVisible);
        Assert.Equal("Abgebrochen", window.Headline.Text);
        Assert.Equal("1 von 24 installiert.", window.Subline.Text);
        Assert.Equal(13, player.Started.Count);
        Assert.Equal(0, window.Scroller.Offset.Y);
        UiTests.Settle(window, 40);
        UiTests.Save(window, $"runner-cancelled-{theme}");
        window.Close();
        Assert.Equal(1, closed);
    }

    [AvaloniaTheory]
    [InlineData("light")]
    [InlineData("dark")]
    public void A_large_package_scrolls_and_one_app_gets_a_small_window(string theme)
    {
        using var data = new TestData();
        using var player = new StepPlayer();
        using var look = new Look(theme);
        var many = AppNames.Take(8).Concat(MatApps).Concat(AppNames.Skip(8)).Take(25).ToDictionary();
        var window = Open(Bundle(Apps([.. many.Keys]), []), _ => { });
        Assert.Equal(740, window.Height);
        foreach (var name in many.Values.Take(9))
        {
            player.Next(window, name).Succeed();
        }

        var current = player.Next(window, many.Values.ElementAt(9));
        current.Report("Lade herunter …", 0.7);
        UiTests.WaitUntil(window, () => Rows(window).First().StateText == "70 % geladen");
        Assert.True(window.Scroller.Extent.Height > window.Scroller.Viewport.Height);
        UiTests.Save(window, $"runner-25-{theme}");

        // somebody looks at the finished ones: the next step does not pull the list away
        window.Scroller.Offset = new Vector(0, 200);
        UiTests.Settle(window);
        current.Succeed();
        current = player.Next(window, many.Values.ElementAt(10));
        UiTests.Settle(window, 40);
        Assert.InRange(window.Scroller.Offset.Y, 150, 250);
        window.CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        current.Succeed();
        UiTests.WaitUntil(window, () => window.DoneButton.IsVisible);
        window.Close();

        var small = Open(Bundle(Apps("firefox"), []), _ => { });
        var firefox = player.Next(small, "Firefox");
        Assert.Equal("Deine App wird installiert", small.Headline.Text);
        Assert.InRange(small.Height, small.MinHeight, 420);
        Assert.InRange(small.Scroller.Extent.Height, 40, small.Scroller.Viewport.Height);
        UiTests.Save(small, $"runner-one-{theme}");
        firefox.Succeed();
        UiTests.WaitUntil(small, () => small.DoneButton.IsVisible);
        small.Close();
    }

    [AvaloniaFact]
    public void A_failed_step_keeps_its_reason_while_the_run_is_cancelled_and_runs_again_after_it()
    {
        using var data = new TestData();
        using var player = new StepPlayer();
        var window = Open(Bundle(Apps("vlc", "zoom", "7zip"), []), _ => { });
        player.Next(window, "VLC media player").Fail("Der Download ist abgebrochen.");
        var zoom = player.Next(window, "Zoom");
        var vlc = Row(window, "VLC media player");
        Assert.True(vlc.CanRetry);
        window.CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Retry(window, "VLC media player");
        Assert.False(vlc.CanRetry);
        Assert.Equal((ActionState.Failed, "Der Download ist abgebrochen."), (vlc.State, vlc.Reason));

        zoom.Succeed();
        UiTests.WaitUntil(window, () => window.DoneButton.IsVisible);
        Assert.Equal(ActionState.Cancelled, Row(window, "7-Zip").State);
        Assert.True(vlc.CanRetry);
        Retry(window, "VLC media player");
        player.Next(window, "VLC media player").Succeed();
        UiTests.WaitUntil(window, () => window.DoneButton.IsVisible);
        Assert.True(vlc.IsSucceeded);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("light")]
    [InlineData("dark")]
    public void A_window_without_steps_says_why(string theme)
    {
        using var data = new TestData();
        using var look = new Look(theme);
        var empty = Open(Bundle([], []), _ => { });
        UiTests.WaitUntil(empty, () => empty.DoneButton.IsVisible);
        Assert.Equal(("Nichts zu tun", "Dieses Paket ist leer."), (empty.Headline.Text, empty.Message.Text));
        UiTests.Save(empty, $"runner-empty-{theme}");
        empty.Close();

        var other = Bundle([], []) with { Os = AppInfo.Os == TargetOs.MacOS ? TargetOs.Windows : TargetOs.MacOS };
        var refused = Open(other, _ => { });
        UiTests.WaitUntil(refused, () => refused.DoneButton.IsVisible);
        Assert.Equal("Paket nicht verfügbar", refused.Headline.Text);
        Assert.StartsWith("Dieses Paket ist für", refused.Message.Text);
        UiTests.Save(refused, $"runner-unavailable-{theme}");
        refused.Close();

        var asked = 0;
        var declined = BundleWindow.ElevationDeclined(() => asked++);
        declined.Show();
        UiTests.Settle(declined);
        Assert.Equal("Keine Administratorrechte", declined.Headline.Text);
        UiTests.Save(declined, $"runner-no-rights-{theme}");
        declined.DoneButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1, asked);
    }

    [AvaloniaFact]
    public void A_small_window_keeps_everything_reachable_and_the_title_bar_works()
    {
        using var data = new TestData();
        using var player = new StepPlayer();
        var window = Open(Bundle(Apps(AppNames.Keys.Take(9).ToArray()), []), _ => { });
        player.Next(window, AppNames.Values.First()).Fail("Der Download ist abgebrochen.");
        var second = player.Next(window, AppNames.Values.ElementAt(1));
        window.Width = 440;
        window.Height = 480;
        UiTests.Settle(window, 40);
        UiTests.Save(window, "runner-small");
        var retry = window.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && button.Content as string == "Erneut versuchen");
        Assert.InRange(retry.TranslatePoint(new Point(retry.Bounds.Width, 0), window)!.Value.X, 0, 440);

        // the failed step and the one that runs are there as a whole, also with a long reason
        AssertInSight(2);
        Row(window, AppNames.Values.First()).Update(Row(window, AppNames.Values.First()).Step with { Status = string.Join(' ', Enumerable.Repeat("Der Server hat die Verbindung geschlossen.", 6)) });
        UiTests.Settle(window);
        AssertInSight(1);

        void AssertInSight(int count)
        {
            foreach (var row in window.Steps.GetRealizedContainers().Take(count))
            {
                Assert.InRange(row.TranslatePoint(new Point(0, row.Bounds.Height), window.Scroller)!.Value.Y, 0, window.Scroller.Bounds.Height);
            }
        }

        if (!OperatingSystem.IsMacOS())
        {
            var buttons = window.CaptionButtons.Children.OfType<Button>().ToList();
            Assert.Equal(3, buttons.Count);
            Click(window, buttons[1]);
            Assert.Equal(WindowState.Maximized, window.WindowState);
            Click(window, buttons[1]);
            Assert.Equal(WindowState.Normal, window.WindowState);
            Click(window, buttons[0]);
            Assert.Equal(WindowState.Minimized, window.WindowState);
            window.WindowState = WindowState.Normal;
            Click(window, buttons[2]);
            Assert.False(window.CancelButton.IsEnabled, "the X cancels first");
        }
        else
        {
            window.Close();
        }

        second.Succeed();
        UiTests.WaitUntil(window, () => window.DoneButton.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void ThixInstall_itself_waits_as_the_last_step_with_its_own_icon()
    {
        using var data = new TestData();
        var bundle = Bundle(Apps("vivaldi", "matlauncher", "powertoys"), [], withAgent: true);
        var window = new BundleWindow();
        window.Show();
        window.ShowSteps(BundleService.Prepare(Ticket(bundle), bundle));
        foreach (var step in Rows(window))
        {
            step.Icon ??= UiTests.SampleIcon(step.Key);
        }

        UiTests.Settle(window, 40);
        Assert.Equal(["Vivaldi", "MatLauncher", "PowerToys", "ThixInstall"], Names(window));
        Assert.NotNull(PackageIcons.TileOf(Row(window, "ThixInstall").Icon!));
        UiTests.Save(window, "runner-agent");
        window.Close();
    }

    internal static readonly IReadOnlyDictionary<string, string> AppNames = new Dictionary<string, string>
    {
        ["firefox"] = "Firefox", ["chrome"] = "Google Chrome", ["brave"] = "Brave", ["vivaldi"] = "Vivaldi", ["zoom"] = "Zoom", ["teams"] = "Microsoft Teams",
        ["slack"] = "Slack", ["discord"] = "Discord", ["thunderbird"] = "Thunderbird", ["signal"] = "Signal", ["vlc"] = "VLC media player", ["spotify"] = "Spotify",
        ["audacity"] = "Audacity", ["handbrake"] = "HandBrake", ["obs"] = "OBS Studio", ["gimp"] = "GIMP", ["inkscape"] = "Inkscape", ["paintdotnet"] = "Paint.NET",
        ["libreoffice"] = "LibreOffice", ["acrobat-reader"] = "Adobe Acrobat Reader", ["sumatrapdf"] = "SumatraPDF", ["notion"] = "Notion", ["7zip"] = "7-Zip",
        ["everything"] = "Everything", ["powertoys"] = "PowerToys", ["winscp"] = "WinSCP", ["keepassxc"] = "KeePassXC", ["bitwarden"] = "Bitwarden",
        ["vscode"] = "Visual Studio Code", ["notepadplusplus"] = "Notepad++", ["git"] = "Git", ["nodejs"] = "Node.js LTS", ["python"] = "Python 3.13", ["docker"] = "Docker Desktop",
        ["putty"] = "PuTTY",
    };

    /// <summary>Some of our own apps, in the order of the cloud.</summary>
    internal static readonly IReadOnlyDictionary<string, string> MatApps = new Dictionary<string, string>
    {
        ["matlauncher"] = "MatLauncher", ["matbill"] = "MatBill", ["matdo"] = "MatDo", ["matdrive"] = "MatDrive", ["matnote"] = "MatNote", ["matphoto"] = "MatPhoto",
        ["thixcalc"] = "ThixCalc", ["thixclip"] = "ThixClip", ["thixfred"] = "ThixFred", ["thixmail"] = "ThixMail", ["thixpdf"] = "ThixPdf", ["thixshot"] = "ThixShot",
        ["thixwrite"] = "ThixWrite",
    };

    internal static BundleTicket Ticket(BundleDto? bundle = null) => new("https://unreachable.invalid", "Token1234ABCD", bundle);

    internal static BundleDto Bundle(IEnumerable<PackageDto> packages, IReadOnlyList<ScriptDto> scripts, bool withAgent = false) =>
        new("Token1234ABCD", "Büro-PC", AppInfo.Os, withAgent, withAgent, null, packages.ToList(), scripts, DateTimeOffset.Now);

    internal static PackageDto[] Apps(params string[] keys) =>
        keys.Select((key, index) => MatApps.TryGetValue(key, out var name)
            ? SampleCatalog.MatApp(index + 1, key, name)
            : SampleCatalog.Package(index + 1, key, AppNames[key], "Apps", key == "firefox" ? "133.0" : "1.0")).ToArray();

    private static BundleWindow Open(BundleDto bundle, Action<bool> done)
    {
        var window = new BundleWindow { Height = 740 };
        window.Closed += (_, _) => done(false);
        window.Show();
        _ = window.StartAsync(Ticket(bundle));
        UiTests.Settle(window);
        foreach (var step in Rows(window))
        {
            step.Icon ??= UiTests.SampleIcon(step.Key);
        }

        return window;
    }

    private static IEnumerable<BundleStepViewModel> Rows(BundleWindow window) => window.Steps.Items.OfType<BundleStepViewModel>();

    /// <summary>The filled part of a running row.</summary>
    private static double Filled(BundleStepViewModel row) => row.Fill.Value.M11;

    private static BundleStepViewModel Row(BundleWindow window, string name) => Rows(window).Single(row => row.Name == name);

    private static List<string> Names(BundleWindow window) => Rows(window).Select(row => row.Name).ToList();

    private static void Retry(BundleWindow window, string name)
    {
        UiTests.Settle(window);
        var button = window.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && button.Content as string == "Erneut versuchen" && button.DataContext is BundleStepViewModel row && row.Name == name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UiTests.Settle(window);
    }

    private static void Click(Window window, Control control)
    {
        UiTests.Settle(window);
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        UiTests.Settle(window);
    }

    private sealed class Look : IDisposable
    {
        public Look(string theme) => Application.Current!.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;

        public void Dispose() => Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
    }
}

/// <summary>Plays the installers of a bundle: every step waits until the test ends it.</summary>
internal sealed class StepPlayer : IDisposable
{
    private readonly ConcurrentQueue<PlayedStep> _running = new();

    public StepPlayer() => BundleService.UseStepRunnerForTests(async (step, report, _) =>
    {
        var played = new PlayedStep(step with { State = ActionState.Running, StartedAt = DateTimeOffset.Now }, report);
        report(played.Step);
        Started.Enqueue(played.Name);
        _running.Enqueue(played);
        return await played.Result;
    });

    /// <summary>The names of the steps that ran, in their order.</summary>
    public ConcurrentQueue<string> Started { get; } = new();

    public void Dispose() => BundleService.UseStepRunnerForTests(null);

    /// <summary>The step that runs now, which must be this one.</summary>
    public async Task<PlayedStep> NextAsync(string name)
    {
        for (var round = 0; round < 500; round++)
        {
            if (_running.TryDequeue(out var step))
            {
                Assert.Equal(name, step.Name);
                return step;
            }

            await Task.Delay(10);
        }

        throw new TimeoutException($"{name} did not start.");
    }

    public PlayedStep Next(Window window, string name)
    {
        PlayedStep? step = null;
        UiTests.WaitUntil(window, () => _running.TryDequeue(out step));
        Assert.Equal(name, step?.Name);
        UiTests.Settle(window);
        return step!;
    }
}

internal sealed class PlayedStep(JobRecord step, Action<JobRecord> report)
{
    private readonly TaskCompletionSource<JobRecord> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public JobRecord Step => step;

    public string Name => step.Package?.Name ?? step.Script!.Name;

    public Task<JobRecord> Result => _result.Task;

    public void Report(string status, double? progress) => report(step with { Status = status, Progress = progress });

    public void Succeed() => _result.SetResult(step with { State = ActionState.Succeeded, FinishedAt = DateTimeOffset.Now });

    public void Fail(string reason, int? exitCode = null, string? output = null) =>
        _result.SetResult(step with { State = ActionState.Failed, Status = reason, ExitCode = exitCode, Output = output, FinishedAt = DateTimeOffset.Now });
}
