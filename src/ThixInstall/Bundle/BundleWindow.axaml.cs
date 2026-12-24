using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using ThixInstall.Core.Business;
using ThixInstall.Core.Infrastructure;
using ThixInstall.Core.Models;
using ThixInstall.Shared;

namespace ThixInstall.Bundle;

/// <summary>
/// The bundle runner's window: loads the bundle of the ticket, shows its steps and starts at once (like Ninite). A failed
/// step can be tried again, during the run and after it. The callback gets true when ThixInstall itself was installed (the
/// starter then opens it).
/// </summary>
public partial class BundleWindow : ThemedWindow
{
    /// <summary>The height of a window that only has a message.</summary>
    private const double MessageHeight = 380;

    /// <summary>Free below the steps of a small bundle: a row that fails gets higher.</summary>
    private const double SpareHeight = 40;

    private readonly ObservableCollection<BundleStepViewModel> _list = [];
    private IReadOnlyList<BundleStepViewModel> _steps = [];
    private CancellationTokenSource _cancel = new();
    private BundleRun? _run;
    private BundleTicket? _ticket;
    private Action<bool>? _done;
    private bool _running;
    private bool _agentInstalled;
    private BundleStepViewModel? _shown;
    private double _followed;

    public BundleWindow()
    {
        InitializeComponent();
        Steps.ItemsSource = _list;
        Height = Math.Min(Height, Math.Max(MinHeight, WorkArea().Height - 24));
        if (OperatingSystem.IsMacOS())
        {
            // The traffic lights stay where macOS draws them; the logo moves right of them.
            ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.PreferSystemChrome;
            ExtendClientAreaTitleBarHeightHint = 40;
            CaptionButtons.IsVisible = false;
            TitleGrid.Margin = new Thickness(80, 0, 14, 0);
        }
        else
        {
            ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.NoChrome;
            ExtendClientAreaTitleBarHeightHint = 0;
        }

        // maximized, Windows lets the edge of the window hang over the screen: the caption buttons lie right there
        this[!PaddingProperty] = this[!OffScreenMarginProperty];
        Resized += (_, _) => MaximizeIcon.Data = Ui.Icon(WindowState == WindowState.Maximized ? "Icon.Restore" : "Icon.Maximize");
        Closing += (_, e) =>
        {
            if (_running)
            {
                e.Cancel = true;
                OnCancelClick(this, new RoutedEventArgs());
            }
        };
        Closed += (_, _) => _done?.Invoke(_agentInstalled);
    }

    public static void Run(BundleTicket ticket, Action<bool> done)
    {
        var window = new BundleWindow { _ticket = ticket, _done = done };
        window.Show();
        _ = window.StartAsync();
    }

    /// <summary>Windows: the user said no to the administrator prompt.</summary>
    public static void ShowElevationDeclined(Action done) => ElevationDeclined(done).Show();

    internal static BundleWindow ElevationDeclined(Action done)
    {
        var window = new BundleWindow { _done = _ => done() };
        window.ShowMessage(T("Keine Administratorrechte", "No administrator rights"),
            T("Starte das Paket noch einmal und bestätige die Abfrage.", "Start the bundle again and confirm the prompt."));
        return window;
    }

    /// <summary>Loads the bundle of a ticket and runs it.</summary>
    internal async Task StartAsync(BundleTicket ticket)
    {
        _ticket = ticket;
        await StartAsync();
    }

    private async Task StartAsync()
    {
        if (_ticket is null)
        {
            return;
        }

        BundleDto bundle;
        try
        {
            bundle = await BundleService.LoadAsync(_ticket, _cancel.Token);
        }
        catch (BusinessException exception)
        {
            ShowMessage(T("Paket nicht verfügbar", "Bundle not available"), exception.Message);
            return;
        }

        BundleName.Text = bundle.Name == Title ? "" : bundle.Name;
        var run = BundleService.Prepare(_ticket, bundle);
        if (run.Steps.Count == 0)
        {
            ShowMessage(T("Nichts zu tun", "Nothing to do"), T("Dieses Paket ist leer.", "This bundle is empty."));
            return;
        }

        ShowSteps(run);
        await RunAsync();
    }

    /// <summary>Fills the window with the steps of a run (the self test looks at them without running them).</summary>
    internal void ShowSteps(BundleRun run)
    {
        _run = run;
        _steps = run.Steps.Select((step, index) => new BundleStepViewModel(index, step)).ToList();
        LoadIcons(run.Ticket.CloudUrl);
        Refresh();
        UpdateLayout();
        Shrink(Height - Math.Max(0, Scroller.Bounds.Height - Steps.DesiredSize.Height - SpareHeight));
    }

    /// <summary>Runs until no step is open, also none that was tried again meanwhile.</summary>
    private async Task RunAsync()
    {
        if (_run is not { } run)
        {
            return;
        }

        _running = true;
        if (_cancel.IsCancellationRequested)
        {
            _cancel = new CancellationTokenSource();
        }

        CancelButton.IsEnabled = true;
        Refresh();
        while (run.HasOpenSteps)
        {
            await BundleService.RunAsync(run, (index, update) => Ui.Post(() =>
            {
                _steps[index].Update(update);
                Refresh();
            }), _cancel.Token);
        }

        _running = false;
        _agentInstalled = run.IsAgentInstalled;
        for (var index = 0; index < _steps.Count; index++)
        {
            _steps[index].Update(run.Steps[index]);
        }

        Refresh();
    }

    /// <summary>The whole window from the state of the steps.</summary>
    private void Refresh()
    {
        var isCancelled = _cancel.IsCancellationRequested;
        foreach (var step in _steps)
        {
            step.CanRetry = !(_running && isCancelled);
        }

        Sort();
        var total = _steps.Count;
        var succeeded = _steps.Count(step => step.IsSucceeded);
        var running = _steps.FirstOrDefault(step => step.IsRunning);
        var isScripts = _steps.All(step => step.Step.Script is not null);
        var count = isScripts
            ? F("{0} von {1} erledigt", "{0} of {1} done", succeeded, total)
            : F("{0} von {1} installiert", "{0} of {1} installed", succeeded, total);

        var missing = _steps.Where(step => !step.IsSucceeded).ToList();
        Headline.Text = _running && isCancelled ? count
            : _running ? isScripts ? T("Dein Paket läuft", "Your bundle is running")
                : total == 1 ? T("Deine App wird installiert", "Installing your app")
                : T("Deine Apps werden installiert", "Installing your apps")
            : missing.Count == 0 ? T("Alles drauf.", "All set.")
            : isCancelled ? T("Abgebrochen", "Canceled")
            : count;
        Subline.Text = _running && isCancelled
                ? running is null ? T("Wird abgebrochen.", "Canceling.") : F("Wird abgebrochen. {0} endet noch.", "Canceling. {0} still finishes.", running.Name)
            : _running ? F("{0} von {1} fertig. Du kannst nebenbei weiterarbeiten.", "{0} of {1} done. You can keep working.", succeeded, total)
            : isCancelled && missing.Count > 0 ? $"{count}."
            : missing.Count == 1 ? F("{0} fehlt noch.", "{0} is still missing.", missing[0].Name)
            : missing.Count > 1 ? F("{0} fehlen noch.", "{0} are still missing.", missing.Count)
            : _agentInstalled ? T("ThixInstall hält deine Apps ab jetzt aktuell.", "ThixInstall keeps your apps up to date from now on.")
            : T("Du kannst das Fenster schließen.", "You can close the window.");

        CancelButton.IsVisible = _running;
        DoneButton.IsVisible = !_running;
        LogButton.IsVisible = !_running && _steps.Any(step => step.IsFailed);
        Follow(running);
    }

    /// <summary>
    /// Behind many failed steps the running one would be out of sight; at the end the failed ones count. Somebody who scrolled the list
    /// keeps the place: it only follows while it stands where the window itself put it.
    /// </summary>
    private void Follow(BundleStepViewModel? running)
    {
        if (running is not null && running != _shown)
        {
            _shown = running;
            UpdateLayout();
            if (Math.Abs(Scroller.Offset.Y - _followed) < 1)
            {
                Steps.ContainerFromItem(running)?.BringIntoView();
                _followed = Scroller.Offset.Y;
            }
        }
        else if (!_running && _shown is not null)
        {
            _shown = null;
            _followed = 0;
            Scroller.Offset = default;
        }
    }

    /// <summary>A small bundle gets a small window, still in the middle of where it was.</summary>
    private void Shrink(double height)
    {
        var target = Math.Max(MinHeight, height);
        if (WindowState != WindowState.Normal || target >= Height)
        {
            return;
        }

        Position = Position.WithY(Position.Y + (int)((Height - target) / 2 * DesktopScaling));
        Height = target;
    }

    /// <summary>Failed ones first, then what runs, what waits and what is finished; the rows keep their controls.</summary>
    private void Sort()
    {
        var target = _steps.OrderBy(step => step.Rank).ToList();
        for (var index = 0; index < target.Count; index++)
        {
            var current = _list.IndexOf(target[index]);
            if (current < 0)
            {
                _list.Insert(index, target[index]);
            }
            else if (current != index)
            {
                _list.Move(current, index);
            }
        }
    }

    /// <summary>The window has nothing to run: why, in a sentence.</summary>
    private void ShowMessage(string headline, string message)
    {
        Headline.Text = headline;
        Subline.IsVisible = false;
        Message.Text = message;
        Message.IsVisible = true;
        Scroller.IsVisible = false;
        CancelButton.IsVisible = false;
        DoneButton.IsVisible = true;
        DoneLabel.Icon = Ui.Icon("Icon.Close");
        DoneLabel.Text = T("Schließen", "Close");
        Shrink(MessageHeight);
    }

    private void LoadIcons(string cloudUrl)
    {
        foreach (var step in _steps)
        {
            if (step.IsAgent)
            {
                using var logo = AssetLoader.Open(new Uri("avares://ThixInstall/Assets/logo-256.png"));
                step.Icon = new Bitmap(logo);
            }
            else if (step.Step.Package is { HasIcon: true } package)
            {
                _ = LoadIconAsync(step, cloudUrl, package.Id);
            }
        }
    }

    private static async Task LoadIconAsync(BundleStepViewModel step, string cloudUrl, long packageId)
    {
        var icon = await PackageIcons.LoadAsync(cloudUrl, packageId);
        Ui.Post(() => step.Icon = icon ?? step.Icon);
    }

    /// <summary>The failed step runs again: behind the waiting ones, or at once when the run is over.</summary>
    private void OnRetryClick(object? sender, RoutedEventArgs e)
    {
        if (_run is not { } run || (sender as Control)?.DataContext is not BundleStepViewModel { CanRetry: true } step || !BundleService.Retry(run, step.Index))
        {
            return;
        }

        step.Order = step.IsAgent ? int.MaxValue : _steps.Where(other => !other.IsAgent).Max(other => other.Order) + 1;
        step.Update(run.Steps[step.Index]);
        if (_running)
        {
            Refresh();
        }
        else
        {
            _ = RunAsync();
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        if (!_running)
        {
            Close();
            return;
        }

        _cancel.Cancel();
        CancelButton.IsEnabled = false;
        Refresh();
    }

    private void OnDoneClick(object? sender, RoutedEventArgs e) => Close();

    private void OnLogClick(object? sender, RoutedEventArgs e) => Ui.OpenExternal(Log.Location);

    // ---- Title bar ----------------------------------------------------------------------------------------------------

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.ClickCount == 1)
        {
            BeginMoveDrag(e);
        }
    }

    private void OnTitleBarDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is null)
        {
            OnMaximizeClick(sender, e);
        }
    }

    private void OnMinimizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
