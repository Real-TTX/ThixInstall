using System.Text.RegularExpressions;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MatDesktop;
using ThixInstall.Controls;
using ThixInstall.Core.Business;
using ThixInstall.Core.Infrastructure;
using ThixInstall.Core.Models;
using ThixInstall.Pages;
using ThixInstall.Shared;
using ThixInstall.ViewModels;

namespace ThixInstall.Tests;

/// <summary>
/// ThixInstall in English (MatDesign docs/LANGUAGES.md, section 6): every page and tab of the main window (the catalog as tiles and as a list, Updates, Skripte, Aufträge with a job
/// chosen, every tab of the settings, About), not connected and connected to the cloud, the question before uninstalling, the problem report, the bundle runner and the setup window show
/// no German text: no ä, ö, ü or ß and none of the German words of <see cref="GermanWord"/>. The texts read are what a person reads or hears: the text of a text block, the content and
/// header of a control, a watermark, a tooltip, the name for a screen reader, the title and description of the setting rows and the label of the form fields. The catalog of the cloud
/// (names, publishers, categories, descriptions of apps and scripts), who asked for a job, the profile and the device name are data and stay as they are: <see cref="IsData"/>.
/// </summary>
public sealed partial class LanguageTests : IDisposable
{
    /// <summary>Texts that are German on purpose: the name of a language in itself.</summary>
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal) { "Deutsch" };

    private readonly TestData _data;

    public LanguageTests()
    {
        // English before the test data, so what the fresh data folder makes is made in the language of the program
        App.ApplyLanguage("en");
        _data = new TestData();
    }

    public void Dispose()
    {
        App.ApplyLanguage("de");
        _data.Dispose();
    }

    [GeneratedRegex(@"[äöüÄÖÜß]|\b(?:und|oder|nicht|kein|keine|keinen|mit|ohne|für|bei|auf|von|vom|zum|zur|der|die|das|den|dem|des|ist|sind|wird|werden|alle|Alle|Installieren|Deinstallieren|Aktualisieren|Öffnen|Starten|installiert|Installiert|Einstellungen|Allgemein|Erweitert|Speichern|Zurück|Abbrechen|Schließen|Suchen|Suche|Ordner|Datei|Dateien|Neu|Kanal|Katalog|Skript|Skripte|Auftrag|Aufträge|Gerät|Geräte|Dienst|Profil|Kacheln|Liste|Quelle|Strg|Uhr|Heute|Gestern|Anmelden|Abmelden|Trennen|Verbinden|Verbindung|Konto|Passwort|Benutzername|Adresse|Mitteilungen|Erscheinungsbild|Fertig|Fehlgeschlagen|Wartet|Läuft|Jetzt|Weiter|Ja|Nein)\b")]
    private static partial Regex GermanWord();

    [AvaloniaFact]
    public async Task Every_page_and_dialog_speak_english()
    {
        Assert.False(MatLanguage.IsGerman);
        Assert.False(CoreLanguage.IsGerman);
        CatalogService.Store(SampleCatalog.Create());
        if (OperatingSystem.IsMacOS())
        {
            _data.Install("Firefox", "132.0", "/Applications/Firefox.app", "app");
        }
        else
        {
            _data.Install("Firefox (x64 de)", "132.0");
        }

        Core.Agent.AgentClient.UseInProcess();
        var job = JobService.NewJob(ActionKind.Install, ActionOrigin.Push, package: CatalogService.FindPackage(4), requestedBy: "Anna Albers");
        JobService.Enqueue(job);

        var found = new SortedSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var window = new MainWindow { Width = 1360, Height = 860 };
        window.Show();
        _ = AgentMonitor.RefreshNowAsync();

        async Task Look(Window on, string where)
        {
            await SettleAsync(on);
            if (on is Bundle.BundleWindow)
            {
                UiTests.Save(on, $"en-{where.Replace(", ", "-").Replace(' ', '-').ToLowerInvariant()}");
            }

            var data = DataTexts();
            foreach (var text in TextsOf(on))
            {
                seen.Add(text);
                if (!Allowed.Contains(text) && !IsData(text, data) && GermanWord().IsMatch(text))
                {
                    found.Add($"{where}: {text}");
                }
            }
        }

        async Task Pages(string cloud)
        {
            window.ShowCatalog();
            var catalog = Assert.IsType<CatalogPage>(window.PageHost.Content);
            await WaitUntilAsync(window, () => catalog.FindControl<ItemsControl>("Groups")!.ItemsSource is IEnumerable<CatalogGroup> groups && groups.Any());
            await Look(window, $"Catalog, tiles, {cloud}");
            foreach (var group in (IEnumerable<CatalogGroup>)catalog.FindControl<ItemsControl>("Groups")!.ItemsSource!)
            {
                foreach (var tile in group.Items.Where(tile => tile.IsInstalled))
                {
                    tile.IsSelected = true;
                }
            }

            await Look(window, $"Catalog, an installed app chosen, {cloud}");
            catalog.FindControl<Button>("ViewToggle")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Look(window, $"Catalog, list, {cloud}");
            catalog.FindControl<Button>("ViewToggle")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

            window.ShowUpdates();
            await Look(window, $"Updates, {cloud}");
            window.ShowScripts();
            await Look(window, $"Scripts, {cloud}");
            window.ShowJobs(job.Id);
            await Look(window, $"Jobs, {cloud}");

            window.ShowSettings();
            var settings = Assert.IsType<SettingsPage>(window.PageHost.Content);
            var tabs = settings.FindControl<TabControl>("Tabs")!;
            foreach (var tab in tabs.Items.OfType<TabItem>().ToList())
            {
                tabs.SelectedItem = tab;
                await Look(window, $"Settings, {tab.Name}, {cloud}");
                if (settings.FindControl<TabControl>("ConnectModeTabs") is { IsEffectivelyVisible: true } modes)
                {
                    foreach (var mode in modes.Items.OfType<TabItem>().ToList())
                    {
                        modes.SelectedItem = mode;
                        await Look(window, $"Settings, {tab.Name}, {mode.Header}, {cloud}");
                    }
                }
            }

            window.ShowAbout();
            await Look(window, $"About, {cloud}");
        }

        await Pages("not connected");

        // the question before uninstalling the chosen app
        window.ShowCatalog();
        var page = Assert.IsType<CatalogPage>(window.PageHost.Content);
        page.FindControl<Button>("UninstallButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var confirm = await DialogAsync<Dialogs.ConfirmDialog>(window);
        await Look(confirm, "Uninstall");
        confirm.Close();

        // a problem report of a hang
        ProblemReports.WriteHang(TimeSpan.FromSeconds(9), withDump: false);
        if (Dialogs.ProblemReportDialog.ShowUnseen() is { } report)
        {
            await Look(report, "Problem report");
            report.Close();
        }

        // connected: the device in the cloud tab, the catalog of the cloud
        var cloud = new FakeCloud { ProfileName = "Büro" };
        CloudClient.HandlerForTests = () => cloud;
        await CloudService.ConnectAsync(new ConnectRequest(FakeCloud.Url, "anna", "geheim", null, "ANNA-PC"));
        await AgentMonitor.RefreshNowAsync();
        await Pages("connected");
        window.IsExiting = true;
        window.Close();

        var bundle = new Bundle.BundleWindow();
        bundle.Show();
        await Look(bundle, "Bundle, loading");
        bundle.Close();
        await Runner();

        if (OperatingSystem.IsWindows())
        {
            var setup = new Setup.SetupWindow();
            setup.Show();
            await Look(setup, "Setup");
            setup.Close();
        }

        // the bundle runner in every state: waiting, loading, failed, tried again, cancelled, done, and the windows that only have a message
        async Task Runner()
        {
            using var player = new StepPlayer();
            async Task<PlayedStep> Next(Window on, string name)
            {
                var step = player.NextAsync(name);
                while (!step.IsCompleted)
                {
                    await SettleAsync(on);
                }

                return await step;
            }

            Bundle.BundleWindow Open(BundleDto dto)
            {
                var runner = new Bundle.BundleWindow();
                runner.Show();
                _ = runner.StartAsync(BundleTests.Ticket(dto));
                return runner;
            }

            var apps = SampleCatalog.Create().Packages.Skip(1).Take(3).ToList();
            var steps = Open(BundleTests.Bundle(apps, []));
            var step = await Next(steps, "Google Chrome");
            step.Report("Downloading …", 0.4);
            await Look(steps, "Bundle, downloading");
            step.Fail("The download was interrupted.");
            step = await Next(steps, "7-Zip");
            await Look(steps, "Bundle, a failed step");
            steps.Close();
            await Look(steps, "Bundle, canceling");
            step.Succeed();
            await WaitUntilAsync(steps, () => steps.DoneButton.IsVisible);
            await Look(steps, "Bundle, canceled");
            steps.Close();

            steps = Open(BundleTests.Bundle(apps.Take(1), []));
            (await Next(steps, "Google Chrome")).Fail("The download was interrupted.");
            await WaitUntilAsync(steps, () => steps.DoneButton.IsVisible);
            await Look(steps, "Bundle, finished with a failed step");
            Assert.True(steps.LogButton.IsVisible);
            steps.Close();

            steps = Open(BundleTests.Bundle(apps.Take(1), []));
            (await Next(steps, "Google Chrome")).Succeed();
            await WaitUntilAsync(steps, () => steps.DoneButton.IsVisible);
            await Look(steps, "Bundle, done");
            Assert.Equal("All set.", steps.Headline.Text);
            steps.Close();

            foreach (var message in new[] { Open(BundleTests.Bundle([], [])), Open(BundleTests.Bundle([], []) with { Os = AppInfo.Os == TargetOs.MacOS ? TargetOs.Windows : TargetOs.MacOS }), Bundle.BundleWindow.ElevationDeclined(() => { }) })
            {
                message.Show();
                await WaitUntilAsync(message, () => message.DoneButton.IsVisible);
                await Look(message, "Bundle, a message");
                message.Close();
            }
        }

        // the check read the windows in English (a sample of the words it must have seen)
        Assert.Superset(new HashSet<string>(["Catalog", "Updates", "Scripts", "Jobs", "Settings", "General", "Advanced", "Uninstall", "Cancel", "Installed", "Try again", "Canceled", "Nothing to do", "Bundle not available", "No administrator rights"]), seen);
        Assert.True(found.Count == 0, "German texts in the English program:\n" + string.Join("\n", found));
    }

    [AvaloniaFact]
    public void The_setting_row_offers_the_system_deutsch_and_english_in_english()
    {
        var page = new SettingsPage();
        var row = page.FindControl<LanguageRow>("LanguageRow")!;
        Assert.Equal(["Deutsch", "English"], row.Choice.Items.OfType<MatLanguageChoice>().Skip(1).Select(choice => choice.Label));
        Assert.StartsWith("Like the system", row.Choice.Items.OfType<MatLanguageChoice>().First().Label, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_service_answers_a_request_in_the_language_of_the_app()
    {
        // the service runs in the language of the system; a request of the app carries the app's language (AgentRequest.Language)
        var languages = new List<bool>();
        var worker = new Thread(() =>
        {
            CoreLanguage.UseForRequest("de");
            languages.Add(CoreLanguage.IsGerman);
            CoreLanguage.UseForRequest("en");
            languages.Add(CoreLanguage.IsGerman);
            CoreLanguage.UseForRequest("xx");
            languages.Add(CoreLanguage.IsGerman);
        });
        worker.Start();
        worker.Join();
        // on another thread (a job, the cloud loop) the service speaks the language the app sent last
        var later = await Task.Run(() => CoreLanguage.IsGerman);
        CoreLanguage.ResetForTests();
        // "xx" is no language of the program: the one the app sent last stays
        Assert.Equal([true, false, false], languages);
        Assert.False(later);
    }

    private static async Task<T> DialogAsync<T>(Window owner) where T : Window
    {
        for (var round = 0; round < 300 && !owner.OwnedWindows.OfType<T>().Any(); round++)
        {
            await SettleAsync(owner);
            await Task.Delay(10);
        }

        return owner.OwnedWindows.OfType<T>().Single();
    }

    private static async Task WaitUntilAsync(Window window, Func<bool> condition)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && watch.Elapsed < TimeSpan.FromSeconds(5))
        {
            await SettleAsync(window);
        }
    }

    private static async Task SettleAsync(Window window)
    {
        for (var round = 0; round < 6; round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            await Task.Delay(5);
        }

        window.UpdateLayout();
    }

    /// <summary>
    /// The catalog of the cloud (names, publishers, categories, descriptions of apps and scripts), who asked for the job, the profile and the device: not texts of the program.
    /// Whole texts only – a description is data, its words alone are not.
    /// </summary>
    private static HashSet<string> DataTexts()
    {
        var texts = new HashSet<string>(StringComparer.Ordinal);
        void Add(string? text)
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                texts.Add(text.Trim());
            }
        }

        var catalog = SampleCatalog.Create();
        foreach (var package in catalog.Packages)
        {
            Add(package.Name);
            Add(package.Publisher);
            Add(package.Category);
            Add(package.Description);
        }

        foreach (var script in catalog.Scripts)
        {
            Add(script.Name);
            Add(script.Category);
            Add(script.Description);
        }

        Add("Anna Albers");
        Add("Büro");
        Add("ANNA-PC");
        return texts;
    }

    /// <summary>A text is data when every German word in it lies in a data text it contains (or in the start of one it shows cut off with "…").</summary>
    private static bool IsData(string text, HashSet<string> data)
    {
        if (data.Contains(text))
        {
            return true;
        }

        var cut = text.TrimEnd('…', ' ');
        return GermanWord().Matches(text).All(match => data.Any(word => word.Contains(match.Value, StringComparison.Ordinal)
            && (text.Contains(word, StringComparison.Ordinal) || (text.EndsWith('…') && word.StartsWith(cut, StringComparison.Ordinal)))));
    }

    /// <summary>What a person reads or hears in a window, as it is drawn now.</summary>
    private static IEnumerable<string> TextsOf(Window window)
    {
        var controls = window.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible)
            .Concat(window.GetLogicalDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible))
            .Distinct();
        foreach (var control in controls)
        {
            foreach (var text in TextsOf(control))
            {
                if (!string.IsNullOrWhiteSpace(text))
                {
                    yield return text.Trim();
                }
            }
        }
    }

    private static IEnumerable<string?> TextsOf(Control control)
    {
        yield return AutomationProperties.GetName(control);
        yield return AutomationProperties.GetHelpText(control);
        yield return ToolTip.GetTip(control) as string;
        switch (control)
        {
            case TextBlock block:
                yield return block.Text;
                break;
            case TextBox box:
                yield return box.Watermark;
                break;
            case SettingRow row:
                yield return row.Title;
                yield return row.Description;
                break;
            case FormField field:
                yield return field.Label;
                yield return field.Hint;
                break;
            case Avalonia.Controls.Primitives.HeaderedContentControl headered:
                yield return headered.Header as string;
                yield return headered.Content as string;
                break;
            case ContentControl content:
                yield return content.Content as string;
                break;
        }
    }
}
