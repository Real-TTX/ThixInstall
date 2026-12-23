using Avalonia.Media;
using Avalonia.Media.Imaging;
using ThixInstall.Core.Models;
using ThixInstall.Shared;
using ThixInstall.ViewModels;

namespace ThixInstall.Bundle;

/// <summary>One step of a bundle: a row of the list and an icon above the box.</summary>
public sealed class BundleStepViewModel : ObservableObject
{
    private JobRecord _step;
    private Bitmap? _icon;
    private bool _canRetry = true;

    public BundleStepViewModel(int index, JobRecord step)
    {
        Index = index;
        _step = step;
        Order = IsAgent ? int.MaxValue : index;
    }

    /// <summary>The place of the step in the run.</summary>
    public int Index { get; }

    /// <summary>The order in which the waiting steps run; a step that is tried again goes behind them, ThixInstall itself stays last.</summary>
    public int Order { get; set; }

    public JobRecord Step => _step;

    public ActionState State => _step.State;

    public bool IsAgent => _step.Package is null && _step.Script is null;

    public string Name => _step.Package?.Name ?? _step.Script?.Name ?? "ThixInstall";

    public string Key => _step.Package?.Key ?? (IsAgent ? IconStyle.AgentKey : "");

    public string? Publisher => _step.Package?.Publisher;

    /// <summary>The sign of a script; null for an app, which has a picture or a letter.</summary>
    public Geometry? Glyph => _step.Script is { } script ? Ui.ScriptIcon(script.Key) : null;

    /// <summary>What happens now, above the bar.</summary>
    public string RunningText => _step switch
    {
        { Script: not null } => Name,
        { Progress: not null } => F("{0} wird geladen", "Downloading {0}", Name),
        { Kind: ActionKind.Update } => F("{0} wird aktualisiert", "Updating {0}", Name),
        _ => F("{0} wird installiert", "Installing {0}", Name),
    };

    /// <summary>Why it failed; empty for every other state.</summary>
    public string Reason => IsFailed ? _step.Status ?? T("Fehlgeschlagen", "Failed") : "";

    public string StateText => _step switch
    {
        { State: ActionState.Pending } => T("wartet", "waiting"),
        { State: ActionState.Running } => T("läuft", "running"),
        { State: ActionState.Cancelled } => T("abgebrochen", "canceled"),
        // it never started: the app was there and current
        { State: ActionState.Succeeded, StartedAt: null } => T("war schon da", "already there"),
        _ => "",
    };

    /// <summary>What a screen reader says for the row.</summary>
    public string SpokenText => State switch
    {
        ActionState.Succeeded => F("{0}, installiert", "{0}, installed", Name),
        ActionState.Failed => F("{0}, fehlgeschlagen. {1}", "{0}, failed. {1}", Name, Reason),
        _ => $"{Name}, {StateText}",
    };

    public bool IsRunning => State == ActionState.Running;

    public bool IsSucceeded => State == ActionState.Succeeded;

    public bool IsFailed => State == ActionState.Failed;

    /// <summary>"Erneut versuchen" works; not while the run is being cancelled: the step would end as cancelled and lose its reason.</summary>
    public bool CanRetry
    {
        get => _canRetry;
        set => SetField(ref _canRetry, value);
    }

    public bool IsQuiet => State is ActionState.Pending or ActionState.Cancelled;

    public FontWeight Weight => IsRunning ? FontWeight.SemiBold : FontWeight.Normal;

    /// <summary>The place in the list: failed ones first, then what runs, what waits and what is finished.</summary>
    public (int Group, int Order) Rank => State switch
    {
        ActionState.Failed => (0, Index),
        ActionState.Running => (1, 0),
        ActionState.Pending => (2, Order),
        ActionState.Cancelled => (2, Order),
        _ => (3, Index),
    };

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
