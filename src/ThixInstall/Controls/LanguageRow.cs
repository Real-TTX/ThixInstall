using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Styling;
using MatDesktop;

namespace ThixInstall.Controls;

/// <summary>
/// The setting "Sprache" / "Language" (DESK-08) in ThixInstall's look: a <see cref="SettingRow"/> with the choices of <see cref="MatLanguage.Choices"/> (the system, Deutsch, English), the one in
/// force chosen. A change goes to the page to keep (<see cref="LanguageChanged"/>: "de", "en" or null) and takes effect at the next start: while the choice differs from the language the program
/// started with, the row says so and offers "Jetzt neu starten" (<see cref="RestartRequested"/>). The same behaviour and texts as MatDesktop's MatLanguageRow, whose look needs MatDesktop's theme.
/// </summary>
public sealed class LanguageRow : Decorator
{
    private readonly SettingRow _row;
    private readonly ComboBox _choice;
    private readonly StackPanel _restart;
    private readonly string? _started = MatLanguage.Setting;
    private bool _filling;

    public LanguageRow()
    {
        _choice = new ComboBox { MinWidth = 170, HorizontalAlignment = HorizontalAlignment.Right };
        Avalonia.Automation.AutomationProperties.SetName(_choice, MatText.Get("language.title"));
        var restartButton = new Button { Content = MatText.Get("language.restartNow") };
        restartButton.Click += (_, _) => RestartRequested?.Invoke(this, EventArgs.Empty);
        var note = new TextBlock { Text = MatText.Get("language.restart"), VerticalAlignment = VerticalAlignment.Center };
        if (Application.Current?.TryFindResource("MutedText", out var muted) == true && muted is ControlTheme theme)
        {
            note.Theme = theme;
        }

        _restart = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Right,
            IsVisible = false,
            Children = { note, restartButton },
        };
        _row = new SettingRow
        {
            Title = MatText.Get("language.title"),
            Description = MatText.Get("language.description"),
            Content = new StackPanel { Spacing = 8, Children = { _choice, _restart } },
        };
        Child = _row;

        _filling = true;
        foreach (var choice in MatLanguage.Choices)
        {
            _choice.Items.Add(choice);
        }

        _choice.SelectedIndex = IndexOf(_started);
        _filling = false;
        _choice.SelectionChanged += (_, _) =>
        {
            if (_filling || _choice.SelectedItem is not MatLanguageChoice chosen)
            {
                return;
            }

            _restart.IsVisible = chosen.Value != _started;
            LanguageChanged?.Invoke(this, chosen.Value);
        };
    }

    /// <summary>The choice changed: "de", "en" or null (the system); the page keeps it in the settings.</summary>
    public event EventHandler<string?>? LanguageChanged;

    /// <summary>"Jetzt neu starten" was pressed.</summary>
    public event EventHandler? RestartRequested;

    /// <summary>The choices (for a test, and to turn the setting off in a locked configuration).</summary>
    public ComboBox Choice => _choice;

    /// <summary>The value chosen now: "de", "en" or null.</summary>
    public string? Value => (_choice.SelectedItem as MatLanguageChoice)?.Value;

    /// <summary>The line under the row (the last row of a tab has none).</summary>
    public Thickness RowBorderThickness
    {
        get => _row.BorderThickness;
        set => _row.BorderThickness = value;
    }

    /// <summary>Shows a value without raising <see cref="LanguageChanged"/> (the page fills itself again).</summary>
    public void Show(string? value)
    {
        _filling = true;
        _choice.SelectedIndex = IndexOf(MatLanguage.Normalize(value));
        _restart.IsVisible = MatLanguage.Normalize(value) != _started;
        _filling = false;
    }

    private static int IndexOf(string? value) => value switch
    {
        MatLanguage.German => 1,
        MatLanguage.English => 2,
        _ => 0,
    };
}
