using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Controls.Primitives;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ThixInstall.Core.Business;
using ThixInstall.Core.Infrastructure;
using ThixInstall.Core.Models;
using ThixInstall.Pages;
using ThixInstall.Shared;
using ThixInstall.ViewModels;

[assembly: AvaloniaTestApplication(typeof(ThixInstall.Tests.UiTestApp))]

namespace ThixInstall.Tests;

/// <summary>The real app (App.axaml, themes, pages) rendered headless with Skia: real pixels, no screen needed.</summary>
public static class UiTestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>
/// The main window with a sample catalog, driven like a user would, and screenshots of every page in light and dark
/// (set THIXINSTALL_SCREENSHOTS to a folder to keep them; docs/images has the ones of the README).
/// </summary>
public sealed class UiTests
{
    private static readonly string? ShotFolder = Environment.GetEnvironmentVariable("THIXINSTALL_SCREENSHOTS");
    private static readonly string? IconFolder = Environment.GetEnvironmentVariable("THIXINSTALL_ICONS");

    [AvaloniaFact]
    public void Choosing_tiles_offers_the_right_actions_and_queues_jobs()
    {
        using var data = Sample();
        var window = Open();
        var catalog = (CatalogPage)window.PageHost.Content!;
        WaitUntil(window, () => catalog.FindControl<ItemsControl>("Groups")!.ItemsSource is IEnumerable<CatalogGroup> groups && groups.Any());

        var groups = ((IEnumerable<CatalogGroup>)catalog.FindControl<ItemsControl>("Groups")!.ItemsSource!).ToList();
        Assert.Contains(groups, group => group.Name == "Browser");
        var tiles = groups.SelectMany(group => group.Items).ToList();
        var firefox = tiles.Single(tile => tile.Key == "firefox");
        var git = tiles.Single(tile => tile.Key == "git");
        Assert.True(firefox.IsUpdateAvailable);
        Assert.StartsWith("Update auf", firefox.StateText);

        var install = catalog.FindControl<Button>("InstallButton")!;
        var uninstall = catalog.FindControl<Button>("UninstallButton")!;
        Assert.False(install.IsEnabled);
        git.IsSelected = true;
        Settle(window);
        Assert.True(install.IsEnabled);
        Assert.False(uninstall.IsVisible);
        firefox.IsSelected = true;
        Settle(window);
        Assert.True(uninstall.IsVisible, "an installed app can be removed");
        Assert.True(catalog.FindControl<Button>("UpdateButton")!.IsVisible);
        Assert.Equal(("1 App installieren", "1 App aktualisieren"), (catalog.InstallLabel.Text, catalog.UpdateLabel.Text));

        // The header's search filters the catalog in memory.
        window.SearchBox.Text = "visual";
        Settle(window);
        var found = ((IEnumerable<CatalogGroup>)catalog.FindControl<ItemsControl>("Groups")!.ItemsSource!).SelectMany(group => group.Items).ToList();
        Assert.Equal(["vscode"], found.Select(tile => tile.Key));
        window.SearchBox.Text = "";
        Settle(window);

        install.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        // The job exists before the page's continuation clears the choice on the UI thread: wait for both.
        WaitUntil(window, () => JobService.All().Any(job => job.Package?.Key == "git") && !git.IsSelected);
        Assert.Contains(JobService.All(), job => job is { Kind: ActionKind.Install, Origin: ActionOrigin.Device } && job.Package!.Key == "git");
        Assert.False(git.IsSelected, "a queued app is no longer chosen");
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public void Installing_a_mat_app_adds_nothing_else()
    {
        using var data = Sample();
        CatalogService.Store(SampleCatalog.Create() with { Packages = BundleTests.Apps("matlauncher", "matphoto", "matnote") });
        var window = Open();
        var catalog = (CatalogPage)window.PageHost.Content!;
        WaitUntil(window, () => catalog.Groups.ItemsSource is IEnumerable<CatalogGroup> groups && groups.Any());
        var tiles = ((IEnumerable<CatalogGroup>)catalog.Groups.ItemsSource!).SelectMany(group => group.Items).ToList();
        var photo = tiles.Single(tile => tile.Key == "matphoto");
        photo.IsSelected = true;
        Settle(window);
        Assert.Equal(["matphoto"], tiles.Where(tile => tile.IsSelected).Select(tile => tile.Key));
        catalog.InstallButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        WaitUntil(window, () => JobService.All().Count > 0 && !photo.IsSelected);
        Assert.Equal(["matphoto"], JobService.All().Select(job => job.Package!.Key));
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public void Screenshots_of_every_page_in_light_and_dark()
    {
        using var data = Sample();
        JobService.Enqueue(JobService.NewJob(ActionKind.Install, ActionOrigin.Push, package: CatalogService.FindPackage(4), requestedBy: "Anna Albers"));
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = theme;
            var window = Open();
            var suffix = theme == ThemeVariant.Dark ? "dark" : "light";
            WaitUntil(window, () => ((CatalogPage)window.PageHost.Content!).FindControl<ItemsControl>("Groups")!.ItemsSource is IEnumerable<CatalogGroup> groups && groups.Any());
            Save(window, $"desktop-catalog-{suffix}");
            window.ShowUpdates();
            Settle(window);
            Save(window, $"desktop-updates-{suffix}");
            window.ShowScripts();
            Settle(window);
            Save(window, $"desktop-scripts-{suffix}");
            window.ShowJobs();
            Settle(window);
            Save(window, $"desktop-jobs-{suffix}");
            window.ShowSettings(SettingsPage.CloudTab);
            Settle(window);
            Save(window, $"desktop-settings-cloud-{suffix}");
            window.ShowAbout();
            Settle(window);
            Save(window, $"desktop-about-{suffix}");
            window.IsExiting = true;
            window.Close();
        }

        Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
    }

    [AvaloniaFact]
    public void The_list_view_and_a_narrow_window_keep_everything_reachable()
    {
        using var data = Sample();
        var window = Open(800, 640);
        var catalog = (CatalogPage)window.PageHost.Content!;
        WaitUntil(window, () => catalog.FindControl<ItemsControl>("Rows")!.ItemsSource is IEnumerable<AppTileViewModel> rows && rows.Any());
        catalog.FindControl<Button>("ViewToggle")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.True(catalog.FindControl<ItemsControl>("Rows")!.IsVisible);
        Assert.False(SettingsService.Get().CatalogAsTiles);
        Save(window, "desktop-catalog-list-narrow");

        window.ToggleSidebar();
        Settle(window);
        Assert.True(window.IsSidebarCollapsed);
        Save(window, "desktop-menu-folded");
        window.ToggleSidebar();
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaFact]
    public void Ctrl_or_cmd_numbers_switch_the_sections()
    {
        using var data = Sample();
        var window = Open();
        window.KeyPressQwerty(PhysicalKey.Digit2, CommandModifier);
        Settle(window);
        Assert.IsType<UpdatesPage>(window.PageHost.Content);
        window.KeyPressQwerty(PhysicalKey.Digit4, CommandModifier);
        Settle(window);
        Assert.IsType<JobsPage>(window.PageHost.Content);
        window.KeyPressQwerty(PhysicalKey.Comma, CommandModifier);
        Settle(window);
        Assert.IsType<SettingsPage>(window.PageHost.Content);
        Assert.False(window.SearchField.IsVisible, "nothing to search in the settings");
        window.KeyPressQwerty(PhysicalKey.Digit1, CommandModifier);
        Settle(window);
        Assert.IsType<CatalogPage>(window.PageHost.Content);
        Assert.True(window.SearchField.IsVisible);
        window.IsExiting = true;
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("light")]
    [InlineData("dark")]
    public void The_wall_of_apps_works_with_mouse_and_keyboard(string theme)
    {
        using var data = new TestData();
        Application.Current!.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        string[] categories = ["Browser", "Browser", "Browser", "Browser", "Kommunikation", "Kommunikation", "Kommunikation", "Kommunikation", "Kommunikation", "Kommunikation",
            "Medien", "Medien", "Medien", "Medien", "Medien", "Bilder", "Bilder", "Bilder", "Office", "Office", "Office", "Office", "Werkzeuge", "Werkzeuge", "Werkzeuge", "Werkzeuge",
            "Sicherheit", "Sicherheit", "Entwicklung", "Entwicklung", "Entwicklung", "Entwicklung", "Entwicklung", "Entwicklung", "Entwicklung"];
        CatalogService.Store(SampleCatalog.Create() with
        {
            Packages = BundleTests.AppNames.Zip(categories).Select((app, index) => SampleCatalog.Package(index + 1, app.First.Key, app.First.Value, app.Second, "2.0"))
                .Concat(BundleTests.MatApps.Select((app, index) => SampleCatalog.MatApp(index + 101, app.Key, app.Value, "2.0"))).ToList(),
        });
        foreach (var (name, version) in new[] { ("Firefox", "1.0"), ("Zoom", "2.0"), ("7-Zip", "2.0"), ("Git", "1.4"), ("MatNote", "2.0"), ("ThixClip", "1.0") })
        {
            data.Install(name, version, OperatingSystem.IsMacOS() ? $"/Applications/{name}.app" : "", OperatingSystem.IsMacOS() ? "app" : "registry");
        }

        var window = Open();
        var catalog = (CatalogPage)window.PageHost.Content!;
        WaitUntil(window, () => catalog.Groups.ItemsSource is IEnumerable<CatalogGroup> groups && groups.Any());
        var tiles = ((IEnumerable<CatalogGroup>)catalog.Groups.ItemsSource!).SelectMany(group => group.Items).ToList();
        foreach (var tile in tiles)
        {
            tile.Icon = SampleIcon(tile.Key);
        }

        Settle(window);
        var buttons = catalog.Groups.GetVisualDescendants().OfType<ToggleButton>().ToList();
        Assert.Equal(tiles.Count, buttons.Count);
        ToggleButton Button(string key) => buttons.Single(button => ((AppTileViewModel)button.DataContext!).Key == key);

        // our own apps stand first, in the order of the cloud
        Assert.Equal("Mat-Apps", ((IEnumerable<CatalogGroup>)catalog.Groups.ItemsSource!).First().Name);
        Assert.Equal("Mat-Apps", catalog.CategoryChoice.Items[1]);
        Assert.Equal(BundleTests.MatApps.Keys, tiles.Take(BundleTests.MatApps.Count).Select(tile => tile.Key));

        // the columns run through all categories
        Assert.All(buttons, button => Assert.Equal(0, button.TranslatePoint(default, catalog.Groups)!.Value.X % 124, 3));
        // the headings and the icons below them start at the edge of the page, like the choice fields, which are as high as the button beside them
        var edge = catalog.CategoryChoice.TranslatePoint(default, window)!.Value.X;
        var heading = catalog.Groups.GetVisualDescendants().OfType<TextBlock>().First(block => block.Text == "Bilder");
        var icon = catalog.Groups.GetVisualDescendants().OfType<Controls.AppIcon>().First();
        Assert.Equal((edge, edge), (heading.TranslatePoint(default, window)!.Value.X, icon.TranslatePoint(default, window)!.Value.X));
        Assert.Equal(catalog.CategoryChoice.Bounds.Height, catalog.ViewToggle.Bounds.Height);
        Assert.Equal("Update", tiles.Single(tile => tile.Key == "firefox").ShortState);
        Assert.Equal("Installiert", tiles.Single(tile => tile.Key == "zoom").ShortState);
        Assert.Equal("", tiles.Single(tile => tile.Key == "brave").ShortState);

        var chrome = Button("chrome");
        var point = chrome.TranslatePoint(new Point(chrome.Bounds.Width / 2, 40), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Settle(window);
        Assert.True(tiles.Single(tile => tile.Key == "chrome").IsSelected);
        window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        Settle(window);
        var focused = Assert.IsType<ToggleButton>(window.FocusManager!.GetFocusedElement());
        Assert.NotSame(chrome, focused);
        window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        Settle(window);
        Assert.True(((AppTileViewModel)focused.DataContext!).IsSelected);
        Assert.Equal("2 Apps installieren", catalog.InstallLabel.Text);

        tiles.Single(tile => tile.Key == "firefox").IsSelected = true;
        tiles.Single(tile => tile.Key == "thunderbird").IsSelected = true;
        window.MouseMove(new Point(5, 5));
        Settle(window);
        Save(window, $"desktop-wall-{theme}");
        catalog.SortChoice.SelectedIndex = 1;
        Settle(window);
        Save(window, $"desktop-wall-by-name-{theme}");
        Assert.Equal(("3 Apps installieren", "1 App aktualisieren"), (catalog.InstallLabel.Text, catalog.UpdateLabel.Text));
        catalog.ViewToggle.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Settle(window);
        Save(window, $"desktop-list-{theme}");
        window.IsExiting = true;
        window.Close();
        Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
    }

    [AvaloniaFact]
    public void A_picture_that_is_a_tile_fills_the_stage()
    {
        var tile = PackageIcons.TileOf(Draw(context => context.DrawRectangle(Brushes.Red, null, new Rect(12, 12, 168, 168), 38, 38)));
        Assert.Equal(new IconTile(Colors.Red, new PixelRect(12, 12, 168, 168)), tile);
        // only the apps whose icon is one, as on the start page: a red square with a line around it (Acrobat) stands on white
        var picture = Draw(context => context.DrawRectangle(Brushes.Red, null, new Rect(12, 12, 168, 168), 38, 38));
        Assert.Equal(tile, PackageIcons.TileOf(IconStyle.FitOf("vivaldi", null), picture));
        Assert.Null(PackageIcons.TileOf(IconStyle.FitOf("acrobat-reader", "Adobe"), picture));
        Assert.Null(PackageIcons.TileOf(Draw(_ => { })));

        // our own apps, also one this build does not know; the publisher may come after the picture
        var icon = new Controls.AppIcon { Size = 100, NameText = "MatNeu", Key = "matneu", Image = picture };
        var shown = ((Panel)icon.Child!).Children.OfType<Image>().Single();
        Assert.Equal((19, false), (shown.Margin.Left, shown.Source is CroppedBitmap));
        icon.Publisher = IconStyle.OwnPublisher;
        Assert.Equal((0, true), (shown.Margin.Left, shown.Source is CroppedBitmap));
        Assert.Null(PackageIcons.TileOf(Draw(context => context.DrawEllipse(Brushes.Red, null, new Rect(0, 0, 192, 192)))));
        Assert.Null(PackageIcons.TileOf(Draw(context => context.DrawRectangle(Brushes.Red, null, new Rect(0, 50, 192, 92)))));
        Assert.Null(PackageIcons.TileOf(Draw(context => context.DrawRectangle(null, new Pen(Brushes.Red, 12), new Rect(16, 6, 160, 180)))));

        static Bitmap Draw(Action<DrawingContext> draw)
        {
            var picture = new RenderTargetBitmap(new PixelSize(192, 192));
            using (var context = picture.CreateDrawingContext())
            {
                draw(context);
            }

            // as an app gets it: decoded from a PNG
            using var stream = new MemoryStream();
            picture.Save(stream);
            stream.Position = 0;
            return Bitmap.DecodeToWidth(stream, 192);
        }
    }

    private static RawInputModifiers CommandModifier => OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    /// <summary>A device with a catalog, two installed apps (one with an update) and a few jobs.</summary>
    private static TestData Sample()
    {
        var data = new TestData();
        CatalogService.Store(SampleCatalog.Create());
        if (OperatingSystem.IsMacOS())
        {
            data.Install("Firefox", "132.0", "/Applications/Firefox.app", "app");
            data.Install("Visual Studio Code", "1.95.3", "/Applications/Visual Studio Code.app", "app");
        }
        else
        {
            data.Install("Firefox (x64 de)", "132.0");
            data.Install("Visual Studio Code", "1.95.3");
        }

        Core.Agent.AgentClient.UseInProcess();
        return data;
    }

    private static MainWindow Open(double width = 1360, double height = 860)
    {
        SettingsService.Remember(settings => settings with { WindowWidth = width, WindowHeight = height });
        var window = new MainWindow { Width = width, Height = height };
        window.Show();
        window.Width = width;
        window.Height = height;
        _ = AgentMonitor.RefreshNowAsync();
        Settle(window);
        return window;
    }

    /// <summary>Runs the dispatcher until the condition holds (the agent answers on the thread pool), at most five seconds.</summary>
    internal static void WaitUntil(Window window, Func<bool> condition)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && watch.Elapsed < TimeSpan.FromSeconds(5))
        {
            Settle(window);
        }
    }

    internal static void Settle(Window window, int rounds = 10)
    {
        for (var round = 0; round < rounds; round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(20);
        }

        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    /// <summary>The picture of an app for the screenshots (THIXINSTALL_ICONS = a folder with &lt;key&gt;.png); null = its letter.</summary>
    internal static Bitmap? SampleIcon(string key)
    {
        var file = IconFolder is null ? null : Path.Combine(IconFolder, key + ".png");
        if (!File.Exists(file))
        {
            return null;
        }

        using var stream = File.OpenRead(file);
        return Bitmap.DecodeToWidth(stream, 192, BitmapInterpolationMode.HighQuality);
    }

    internal static void Save(Window window, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (ShotFolder is null)
        {
            return;
        }

        Directory.CreateDirectory(ShotFolder);
        frame.Save(Path.Combine(ShotFolder, $"{name}.png"));
    }
}
