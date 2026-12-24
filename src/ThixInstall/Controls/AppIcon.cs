using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using ThixInstall.Shared;

namespace ThixInstall.Controls;

/// <summary>
/// The icon of an app: its picture on a stage with round corners (white in both themes), filling it when the app's icon is a
/// tile of its own, or - without a picture - its first letter on a coloured tile (the colour follows the app's key, so it
/// stays the same everywhere). With a <see cref="Glyph"/> it is the slip of a script. One code base for tiles, rows and the
/// bundle window.
/// </summary>
public sealed class AppIcon : Border
{
    public static readonly StyledProperty<string> NameTextProperty = AvaloniaProperty.Register<AppIcon, string>(nameof(NameText), "");

    public static readonly StyledProperty<string> KeyProperty = AvaloniaProperty.Register<AppIcon, string>(nameof(Key), "");

    /// <summary>Who makes the app: the icons of our own apps are tiles (<see cref="IconStyle"/>).</summary>
    public static readonly StyledProperty<string?> PublisherProperty = AvaloniaProperty.Register<AppIcon, string?>(nameof(Publisher));

    public static readonly StyledProperty<Bitmap?> ImageProperty = AvaloniaProperty.Register<AppIcon, Bitmap?>(nameof(Image));

    /// <summary>A line icon instead of a picture: a script.</summary>
    public static readonly StyledProperty<Geometry?> GlyphProperty = AvaloniaProperty.Register<AppIcon, Geometry?>(nameof(Glyph));

    public static readonly StyledProperty<double> SizeProperty = AvaloniaProperty.Register<AppIcon, double>(nameof(Size), 44);

    /// <summary>In a list on a plain ground: as large as the icons that are tiles, without the line around the stage.</summary>
    public static readonly StyledProperty<bool> IsPlainProperty = AvaloniaProperty.Register<AppIcon, bool>(nameof(IsPlain));

    /// <summary>Beside a plain icon, part of its size: on the row that runs it stands on its white stage.</summary>
    private const double PlainMargin = 0.11;

    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly IconView _glyph = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _letter = new() { Foreground = Brushes.White, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

    static AppIcon()
    {
        NameTextProperty.Changed.AddClassHandler<AppIcon>((icon, _) => icon.Refresh());
        KeyProperty.Changed.AddClassHandler<AppIcon>((icon, _) => icon.Refresh());
        PublisherProperty.Changed.AddClassHandler<AppIcon>((icon, _) => icon.Refresh());
        ImageProperty.Changed.AddClassHandler<AppIcon>((icon, _) => icon.Refresh());
        GlyphProperty.Changed.AddClassHandler<AppIcon>((icon, _) => icon.Refresh());
        SizeProperty.Changed.AddClassHandler<AppIcon>((icon, _) => icon.Refresh());
        IsPlainProperty.Changed.AddClassHandler<AppIcon>((icon, _) => icon.Refresh());
    }

    public AppIcon()
    {
        RenderOptions.SetBitmapInterpolationMode(_image, BitmapInterpolationMode.HighQuality);
        ClipToBounds = true;
        Child = new Panel { Children = { _letter, _image, _glyph } };
        ActualThemeVariantChanged += (_, _) => Refresh();
        Refresh();
    }

    public string NameText
    {
        get => GetValue(NameTextProperty);
        set => SetValue(NameTextProperty, value);
    }

    public string Key
    {
        get => GetValue(KeyProperty);
        set => SetValue(KeyProperty, value);
    }

    public string? Publisher
    {
        get => GetValue(PublisherProperty);
        set => SetValue(PublisherProperty, value);
    }

    public Bitmap? Image
    {
        get => GetValue(ImageProperty);
        set => SetValue(ImageProperty, value);
    }

    public Geometry? Glyph
    {
        get => GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    public double Size
    {
        get => GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    public bool IsPlain
    {
        get => GetValue(IsPlainProperty);
        set => SetValue(IsPlainProperty, value);
    }

    private void Refresh()
    {
        Width = Height = Size;
        CornerRadius = new CornerRadius(Size * 0.24);
        if (Application.Current is null)
        {
            return;
        }

        var hasGlyph = Glyph is not null;
        var hasImage = Image is not null && !hasGlyph;
        var fit = IconStyle.FitOf(Key, Publisher);
        var tile = hasImage ? PackageIcons.TileOf(fit, Image!) : null;
        _glyph.IsVisible = hasGlyph;
        _glyph.Data = Glyph;
        _glyph.Width = _glyph.Height = Size * 0.5;
        _glyph.Foreground = Ui.Brush("SlipInkBrush");
        _image.Source = tile is null ? Image : new CroppedBitmap(Image!, tile.Box);
        _image.IsVisible = hasImage;
        _image.Margin = new Thickness(tile is not null ? 0 : Size * (IsPlain ? PlainMargin : PackageIcons.MarginOf(fit)));
        _letter.IsVisible = !hasImage && !hasGlyph;
        _letter.Text = PackageIcons.Letter(NameText);
        _letter.FontSize = Size * 0.46;
        Background = hasGlyph ? Ui.Brush("SlipBrush")
            : tile is not null ? new SolidColorBrush(tile.Color)
            : hasImage ? Ui.Brush("StageBrush")
            : PackageIcons.LetterBrush(Key.Length > 0 ? Key : NameText);
        BorderBrush = hasImage && tile is null && !IsPlain ? Ui.Brush("StageLineBrush") : null;
        BorderThickness = new Thickness(BorderBrush is null ? 0 : 1);
    }
}
