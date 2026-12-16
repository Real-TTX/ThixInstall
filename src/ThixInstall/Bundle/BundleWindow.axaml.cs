using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using ThixInstall.Controls;
using ThixInstall.Core.Business;
using ThixInstall.Core.Infrastructure;
using ThixInstall.Core.Models;
using ThixInstall.Shared;
using ThixInstall.ViewModels;

namespace ThixInstall.Bundle;

/// <summary>One step of a bundle in the window.</summary>
public sealed class BundleStepViewModel(JobRecord step) : ObservableObject
{
    private JobRecord _step = step;
    private Bitmap? _icon;

    public JobRecord Step => _step;

    public bool IsApp => _step.Package is not null;

    public string Name => _step.Package?.Name ?? _step.Script?.Name ?? "ThixInstall";

    public string Key => _step.Package?.Key ?? "";

    public string Title => _step.Title;

    public Avalonia.Media.Geometry GlyphData => Ui.Icon(_step.Script is not null ? "Icon.Terminal" : "Icon.Box");

    public string StatusText => _step.State switch
    {
        ActionState.Pending => _step.Package?.LatestVersion is { } version ? $"Version {version}" : T("Wartet", "Waiting"),
        _ => AgentMonitor.StateText(_step),
    };

    public string ShortState => _step.State switch
    {
        ActionState.Pending => T("Wartet", "Waiting"),
        ActionState.Running => T("Läuft", "Running"),
        ActionState.Succeeded => T("Fertig", "Done"),
        ActionState.Failed => T("Fehler", "Failed"),
        _ => T("Abgebrochen", "Canceled"),
    };

    public ChipTone StateTone => _step.State switch
    {
        ActionState.Running => ChipTone.Accent,
        ActionState.Succeeded => ChipTone.Success,
        ActionState.Failed => ChipTone.Danger,
        _ => ChipTone.Neutral,
    };

    public bool IsRunning => _step.State == ActionState.Running;

    public bool HasProgress => _step.Progress is not null;

    public double ProgressValue => (_step.Progress ?? 0) * 100;

    public Bitmap? Icon
    {
        get => _icon;
        set => SetField(ref _icon, value);
    }

    public void Update(JobRecord step)
    {
        _step = step;
        OnPropertyChanged(string.Empty);
    }
}

/// <summary>
/// The bundle runner's window: loads the bundle of the ticket, shows its steps and starts at once (like Ninite). The
/// callback gets true when ThixInstall itself was installed (the starter then opens it).
/// </summary>
public partial class BundleWindow : ThemedWindow
{
    private readonly CancellationTokenSource _cancel = new();
    private readonly List<BundleStepViewModel> _steps = [];
    private BundleTicket? _ticket;
    private Action<bool>? _done;
    private bool _running;
    private bool _agentInstalled;

    public BundleWindow()
    {
        InitializeComponent();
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
    public static void ShowElevationDeclined(Action done)
    {
        var window = new BundleWindow { _done = _ => done() };
        window.BundleName.Text = T("Keine Administratorrechte", "No administrator rights");
        window.Message.Show(T("Ohne Administratorrechte kann ThixInstall die Apps nicht für diesen Computer installieren. Starte das Paket erneut und bestätige die Abfrage.", "Without administrator rights ThixInstall cannot install the apps for this computer. Start the bundle again and confirm the prompt."), InfoSeverity.Warning);
        window.Finish(T("Nichts installiert.", "Nothing installed."));
        window.Show();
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
            BundleName.Text = T("Paket nicht verfügbar", "Bundle not available");
            Message.Show(exception.Message, InfoSeverity.Error);
            Finish(T("Nichts installiert.", "Nothing installed."));
            return;
        }

        var apps = bundle.Packages.Count == 1 ? T("1 App", "1 app") : F("{0} Apps", "{0} apps", bundle.Packages.Count);
        var scripts = bundle.Scripts.Count switch
        {
            0 => "",
            1 => T(", 1 Skript", ", 1 script"),
            _ => F(", {0} Skripte", ", {0} scripts", bundle.Scripts.Count),
        };
        BundleName.Text = $"{bundle.Name} · {apps}{scripts}";
        foreach (var step in BundleService.PlanSteps(_ticket, bundle))
        {
            var row = new BundleStepViewModel(step);
            _steps.Add(row);
            if (step.Package is { HasIcon: true } package)
            {
                _ = Task.Run(async () =>
                {
                    var icon = await PackageIcons.LoadAsync(_ticket.CloudUrl, package.Id);
                    Ui.Post(() => row.Icon = icon);
                });
            }
        }

        Steps.ItemsSource = _steps;
        if (_steps.Count == 0)
        {
            Message.Show(T("Dieses Paket ist leer.", "This bundle is empty."), InfoSeverity.Info);
            Finish(T("Nichts zu tun.", "Nothing to do."));
            return;
        }

        _running = true;
        SummaryText.Text = T("Installiere … du kannst ThixInstall einfach arbeiten lassen.", "Installing … you can just let ThixInstall work.");
        var results = await BundleService.RunAsync(_ticket, bundle, _steps.Select(row => row.Step).ToList(), (index, update) => Ui.Post(() =>
        {
            _steps[index].Update(update);
            UpdateTotal();
        }), _cancel.Token);
        _running = false;

        var succeeded = results.Count(step => step.State == ActionState.Succeeded);
        var failed = results.Count(step => step.State == ActionState.Failed);
        _agentInstalled = bundle.IncludesAgent && results.LastOrDefault() is { Package: null, Script: null, State: ActionState.Succeeded };
        if (failed > 0)
        {
            Message.Show(F("{0} von {1} Schritten sind fehlgeschlagen. Details im Protokoll ({2}).", "{0} of {1} steps failed. Details in the log ({2}).", failed, results.Count, AppPaths.LogDirectory), InfoSeverity.Warning);
        }
        else if (!_cancel.IsCancellationRequested)
        {
            Message.Show(_agentInstalled ? T("Alles installiert. ThixInstall ist jetzt mit deiner Cloud verbunden und hält die Apps aktuell.", "Everything is installed. ThixInstall is now connected to your Cloud and keeps the apps up to date.") : T("Alles installiert.", "Everything is installed."), InfoSeverity.Success);
        }

        Finish(_cancel.IsCancellationRequested ? F("Abgebrochen – {0} von {1} erledigt.", "Canceled – {0} of {1} done.", succeeded, results.Count) : F("{0} von {1} erledigt.", "{0} of {1} done.", succeeded, results.Count));
    }

    private void UpdateTotal()
    {
        var finished = _steps.Count(row => row.Step.IsFinished);
        var running = _steps.FirstOrDefault(row => row.IsRunning);
        var part = running?.Step.Progress ?? 0;
        TotalProgress.Value = _steps.Count == 0 ? 0 : (finished + part * 0.8) * 100.0 / _steps.Count;
        SummaryText.Text = running is null ? F("{0} von {1} erledigt", "{0} of {1} done", finished, _steps.Count) : F("{0} · {1} von {2}", "{0} · {1} of {2}", running.Title, finished + 1, _steps.Count);
    }

    private void Finish(string summary)
    {
        _running = false;
        TotalProgress.Value = 100;
        SummaryText.Text = summary;
        CancelButton.IsVisible = false;
        DoneButton.IsVisible = true;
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
        SummaryText.Text = T("Breche ab … der laufende Schritt endet noch.", "Canceling … the running step still finishes.");
    }

    private void OnDoneClick(object? sender, RoutedEventArgs e) => Close();
}
