using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using ThixInstall.Controls;
using ThixInstall.Core.Business;
using ThixInstall.Core.Infrastructure;

namespace ThixInstall.Dialogs;

/// <summary>
/// Shown at start when ThixInstall crashed or hung last time (<see cref="ProblemReports"/>): what happened, the whole report
/// to read and copy, the log folder. Several reports: the newest one, the others are named.
/// </summary>
public sealed class ProblemReportDialog : ThemedWindow
{
    private ProblemReportDialog(IReadOnlyList<ProblemReport> reports)
    {
        var report = reports[^1];
        Title = report.IsHang ? T("ThixInstall hat nicht reagiert", "ThixInstall stopped responding") : T("ThixInstall wurde unerwartet beendet", "ThixInstall quit unexpectedly");
        Width = 640;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        this[!BackgroundProperty] = this.GetResourceObservable("CardBrush").ToBinding();

        var heading = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 10,
            Margin = new Thickness(0, 0, 0, 8),
            Children =
            {
                new IconView { Data = Ui.Icon("Icon.Warning"), Width = 22, Height = 22, Foreground = Ui.Brush(report.IsHang ? "WarningBrush" : "DangerBrush") },
                new TextBlock { Text = Title, FontSize = 17, FontWeight = FontWeight.SemiBold, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center },
            },
        };

        var others = reports.Count - 1;
        var intro = new TextBlock
        {
            Text = F("Am {0:dd.MM.yyyy} um {0:HH:mm} Uhr. Der Bericht unten hilft, die Ursache zu finden – kopiere ihn oder öffne den Protokollordner.", "On {0:d} at {0:t}. The report below helps to find the cause – copy it or open the log folder.", report.Time) +
                   (others > 0 ? F(" Dazu {0} seit dem letzten Start.", " Also {0} since the last start.", others == 1 ? T("ein weiterer Bericht", "one more report") : F("{0} weitere Berichte", "{0} more reports", others)) : ""),
            TextWrapping = TextWrapping.Wrap,
            Foreground = Ui.Brush("TextMutedBrush"),
            Margin = new Thickness(0, 0, 0, 12),
        };

        var details = new TextBox
        {
            Text = report.Text,
            IsReadOnly = true,
            TextWrapping = TextWrapping.NoWrap,
            AcceptsReturn = true,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace"),
            FontSize = 12,
            Height = 280,
            Margin = new Thickness(0, 0, 0, 18),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(details, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        AutomationProperties.SetName(details, T("Bericht", "Report"));

        var copy = new Button { Content = new IconLabel { Icon = Ui.Icon("Icon.Copy"), Text = T("Bericht kopieren", "Copy report") }, Theme = Ui.Theme("PrimaryButton") };
        copy.Click += async (_, _) =>
        {
            if (Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(report.Text);
            }

            ((IconLabel)copy.Content!).Text = T("Kopiert", "Copied");
        };

        var folder = new Button { Content = new IconLabel { Icon = Ui.Icon("Icon.External"), Text = T("Protokollordner öffnen", "Open log folder") } };
        folder.Click += (_, _) => Ui.OpenExternal(AppPaths.LogDirectory);

        var close = new Button { Content = new IconLabel { Icon = Ui.Icon("Icon.Close"), Text = T("Schließen", "Close") }, IsCancel = true, IsDefault = true };
        close.Click += (_, _) => Close();

        Content = new StackPanel
        {
            Margin = new Thickness(24, 22),
            Children = { heading, intro, details, new ActionBar { Children = { copy, folder, close } } },
        };
    }

    /// <summary>Shows the reports of the last run, if there are any (start-up); returns the dialog (null: nothing to say).</summary>
    public static ProblemReportDialog? ShowUnseen()
    {
        var reports = ProblemReports.TakeUnseen();
        if (reports.Count == 0)
        {
            return null;
        }

        var dialog = new ProblemReportDialog(reports);
        dialog.Show();
        return dialog;
    }
}
