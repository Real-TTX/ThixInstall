using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using ThixInstall.Controls;
using ThixInstall.Shared;

namespace ThixInstall.Bundle;

/// <summary>
/// The icons above the box, one for every step: a waiting one only looks out, the running one is half way, a finished one
/// stands above the edge. They get smaller while that is enough for all of them, and in a low strip; more than that slide along, so that the
/// running one is always in sight.
/// </summary>
public sealed class RisingIcons : Panel
{
    /// <summary>From the edge of the box up to the bottom of a finished icon, and how much of a waiting one looks out.</summary>
    private const double RisenGap = 14;
    private const double WaitingPart = 18;
    private const double SideMargin = 32;
    private const double FadeWidth = 28;

    private static readonly double[] Sizes = [60, 52, 44];

    private double _size = Sizes[0];
    private double _slide;
    private int _focus;

    private double Step => _size * 1.2;

    public void SetSteps(IEnumerable<BundleStepViewModel> steps)
    {
        Children.Clear();
        Children.AddRange(steps.Select(step => new RisingIcon(step)));
        _focus = 0;
    }

    /// <summary>The state of the steps has changed: raise the icons and keep the running one in sight.</summary>
    public void Refresh()
    {
        var icons = Children.OfType<RisingIcon>().ToList();
        var running = icons.FindIndex(icon => icon.Step.IsRunning);
        if (running >= 0)
        {
            _focus = running;
        }

        icons.ForEach(icon => icon.Refresh());
        InvalidateArrange();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = availableSize.Width - 2 * SideMargin;
        _size = Sizes.FirstOrDefault(size => Children.Count * size * 1.2 - size * 0.2 <= width && size + RisenGap <= availableSize.Height, Sizes[^1]);
        foreach (var icon in Children.OfType<RisingIcon>())
        {
            icon.IconSize = _size;
            icon.Measure(new Size(_size, _size));
        }

        return new Size(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width, 0);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var width = finalSize.Width - 2 * SideMargin;
        var needed = Children.Count * Step - _size * 0.2;
        var isTooWide = needed > width;
        _slide = isTooWide ? Math.Clamp(_focus * Step + _size / 2 - width / 2, 0, needed - width) : 0;
        var left = isTooWide ? SideMargin : (finalSize.Width - needed) / 2;
        var top = finalSize.Height - RisenGap - _size;
        for (var index = 0; index < Children.Count; index++)
        {
            Children[index].Arrange(new Rect(left + index * Step, top, _size, _size));
            ((RisingIcon)Children[index]).MoveTo(-_slide, _size + RisenGap - WaitingPart);
        }

        OpacityMask = isTooWide ? Fade(finalSize.Width, _slide > 0.5, _slide < needed - width - 0.5) : null;
        return finalSize;
    }

    /// <summary>Icons that go on beyond an edge fade out there.</summary>
    private static LinearGradientBrush Fade(double width, bool atLeft, bool atRight)
    {
        var inner = (SideMargin - 8) / width;
        var fade = FadeWidth / width;
        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(atLeft ? Colors.Transparent : Colors.Black, inner),
                new GradientStop(Colors.Black, inner + fade),
                new GradientStop(Colors.Black, 1 - inner - fade),
                new GradientStop(atRight ? Colors.Transparent : Colors.Black, 1 - inner),
            },
        };
    }

    /// <summary>One icon with its mark (done, failed).</summary>
    private sealed class RisingIcon : Panel
    {
        private readonly Border _stage = new();
        private readonly AppIcon _icon = new();
        private readonly Border _mark = new() { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, BorderThickness = new Thickness(2), IsVisible = false };
        private readonly IconView _sign = new() { HorizontalAlignment = HorizontalAlignment.Center, StrokeWidth = 3.6 };
        private double _risen;
        private (double X, double Depth) _target;

        public RisingIcon(BundleStepViewModel step)
        {
            Step = step;
            _icon.NameText = step.Name;
            _icon.Key = step.Key;
            _icon.Publisher = step.Publisher;
            _icon.Glyph = step.Glyph;
            _icon.Image = step.Icon;
            step.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(BundleStepViewModel.Icon))
                {
                    _icon.Image = step.Icon;
                }
            };
            _stage.Child = _icon;
            _stage[!Border.BoxShadowProperty] = this.GetResourceObservable("BoxIconShadow").ToBinding();
            _mark.Child = _sign;
            _mark[!Border.BorderBrushProperty] = this.GetResourceObservable("BoxFieldLineBrush").ToBinding();
            Children.Add(_stage);
            Children.Add(_mark);
            Refresh();
        }

        public BundleStepViewModel Step { get; }

        public double IconSize
        {
            get => _icon.Size;
            set
            {
                if (_icon.Size == value && _mark.Width > 0)
                {
                    return;
                }

                _icon.Size = value;
                _stage.CornerRadius = new CornerRadius(value * 0.24);
                _mark.Width = _mark.Height = value * 0.4;
                _mark.CornerRadius = new CornerRadius(value * 0.2);
                _mark.Margin = new Thickness(0, -value * 0.1, -value * 0.1, 0);
                _sign.Width = _sign.Height = value * 0.2;
            }
        }

        public void Refresh()
        {
            _risen = Step.State switch
            {
                ActionState.Succeeded => 1,
                ActionState.Running or ActionState.Failed => 0.5,
                _ => 0,
            };
            _mark.IsVisible = Step.IsSucceeded || Step.IsFailed;
            _sign.Data = Ui.Icon(Step.IsFailed ? "Icon.Close" : "Icon.Check");
            _mark[!Border.BackgroundProperty] = this.GetResourceObservable(Step.IsFailed ? "BoxMarkBadBrush" : "BoxMarkBrush").ToBinding();
            _sign[!IconView.ForegroundProperty] = this.GetResourceObservable(Step.IsFailed ? "OnFieldBrush" : "BoxMarkInkBrush").ToBinding();
        }

        /// <summary>Moves the icon, softly once it has a place.</summary>
        public void MoveTo(double x, double depth)
        {
            _target = (x, depth);
            var transform = TransformOperations.Parse(string.Create(CultureInfo.InvariantCulture, $"translate({_target.X:0.##}px, {(1 - _risen) * _target.Depth:0.##}px)"));
            RenderTransform = transform;
            Transitions ??= [new TransformOperationsTransition { Property = RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(450), Easing = new CubicEaseOut() }];
        }
    }
}
