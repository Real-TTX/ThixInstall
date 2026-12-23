using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;

namespace ThixInstall.Bundle;

/// <summary>
/// The progress of a bundle without invented numbers: every finished step fills its share of the bar. The share of the
/// running step lies behind it as a pale piece: it fills with the download, whose size is known, and breathes while an
/// installer works that says nothing.
/// </summary>
public sealed class StepsBar : Panel
{
    /// <summary>The finished steps, 0..1 of the whole bar.</summary>
    public static readonly StyledProperty<double> DoneProperty = AvaloniaProperty.Register<StepsBar, double>(nameof(Done));

    /// <summary>The known part of the running step, 0..1 of the whole bar.</summary>
    public static readonly StyledProperty<double> KnownProperty = AvaloniaProperty.Register<StepsBar, double>(nameof(Known));

    /// <summary>The share of the running step, 0..1 of the whole bar; 0 = none runs.</summary>
    public static readonly StyledProperty<double> RunningProperty = AvaloniaProperty.Register<StepsBar, double>(nameof(Running));

    private readonly Border _running = new() { Opacity = 0.35, Classes = { "running" } };
    private readonly Border _fill = new();

    static StepsBar()
    {
        AffectsArrange<StepsBar>(DoneProperty, KnownProperty, RunningProperty);
    }

    public StepsBar()
    {
        Height = 10;
        ClipToBounds = true;
        Children.Add(_running);
        Children.Add(_fill);
        this[!BackgroundProperty] = this.GetResourceObservable("BoxTrackBrush").ToBinding();
        _fill[!Border.BackgroundProperty] = this.GetResourceObservable("BoxFillBrush").ToBinding();
        _running[!Border.BackgroundProperty] = this.GetResourceObservable("BoxFillBrush").ToBinding();
        Transitions = [new DoubleTransition { Property = DoneProperty, Duration = TimeSpan.FromMilliseconds(450), Easing = new CubicEaseOut() }];
    }

    public double Done
    {
        get => GetValue(DoneProperty);
        set => SetValue(DoneProperty, value);
    }

    public double Known
    {
        get => GetValue(KnownProperty);
        set => SetValue(KnownProperty, value);
    }

    public double Running
    {
        get => GetValue(RunningProperty);
        set => SetValue(RunningProperty, value);
    }

    /// <summary>Shows the finished steps, whether one runs, and how much of it is known (null = nothing).</summary>
    public void Show(int finished, int total, bool isRunning, double? known)
    {
        var share = total == 0 ? 0 : 1.0 / total;
        Done = finished * share;
        Running = isRunning ? share : 0;
        Known = isRunning ? share * Math.Clamp(known ?? 0, 0, 1) : 0;
        _running.Classes.Set("unknown", isRunning && known is null);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var radius = new CornerRadius(finalSize.Height / 2);
        Clip = new RectangleGeometry(new Rect(finalSize), finalSize.Height / 2, finalSize.Height / 2);
        _fill.CornerRadius = _running.CornerRadius = radius;

        // the pieces reach under each other, so that the round ends meet without a gap
        var filled = finalSize.Width * Math.Min(1, Done + Known);
        _fill.Arrange(new Rect(0, 0, filled, finalSize.Height));
        _running.IsVisible = Running > 0;
        _running.Arrange(new Rect(0, 0, finalSize.Width * Math.Min(1, Done + Running), finalSize.Height));
        return finalSize;
    }
}
