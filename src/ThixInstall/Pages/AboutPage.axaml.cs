using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ThixInstall.Core.Business;
using ThixInstall.Core.Infrastructure;

namespace ThixInstall.Pages;

/// <summary>Version, channel, build and where the data lives.</summary>
public partial class AboutPage : UserControl
{
    public AboutPage()
    {
        InitializeComponent();
        VersionText.Text = $"Version {AppInfo.Version}";
        ChannelText.Text = AppInfo.Channel switch
        {
            "release" => "Release",
            "nightly" => "Nightly",
            _ => T("Lokaler Build", "Local build"),
        };
        BuildText.Text = AppInfo.BuildNumber > 0 ? $"#{AppInfo.BuildNumber}" : "–";
        SystemText.Text = $"{RuntimeInformation.OSDescription} ({AppInfo.PlatformKey}), .NET {Environment.Version}";
        DataText.Text = AppPaths.DataDirectory;
        AttachedToVisualTree += (_, _) => RefreshUpdate();
        AgentMonitor.StatusChanged += (_, _) => RefreshUpdate();
    }

    /// <summary>What the last update check found; the button leads to Einstellungen › Updates (install or check there).</summary>
    private void RefreshUpdate()
    {
        var status = AgentMonitor.Status;
        var update = status?.AvailableUpdate;
        var available = update is not null;
        UpdateTitle.Text = available ? F("Version {0} ist verfügbar", "Version {0} is available", update) : AppInfo.IsLocalBuild ? T("Lokaler Build", "Local build") : "Updates";
        UpdateText.Text = available
            ? T("Installieren dauert nur einen Moment, Verbindung und Aufträge bleiben erhalten.", "Installing takes only a moment; the connection and jobs are kept.")
            : AppInfo.IsLocalBuild
                ? T("Ein lokaler Build bekommt keine Updates.", "A local build gets no updates.")
                : status?.UpdateMessage is { } message
                    ? F("{0} Zuletzt geprüft: {1}.", "{0} Last checked: {1}.", message, status.LastUpdateCheck is { } last ? Ui.FormatDateTime(last) : "–")
                    : T("Noch nicht geprüft.", "Not checked yet.");
        UpdateLabel.Text = available ? T("Update installieren …", "Install update …") : T("Nach Updates suchen …", "Check for updates …");
        UpdateButton.Theme = available ? Ui.Theme("PrimaryButton") : null;
        UpdateIcon.Foreground = Ui.Brush(available ? "AccentBrush" : "TextMutedBrush");
        AgentText.Text = status is null ? "–" : status.IsService ? F("Windows-Dienst · {0}", "Windows service · {0}", status.AgentVersion) : F("Im Programm · {0}", "In the app · {0}", status.AgentVersion);
    }

    private void OnUpdateClick(object? sender, RoutedEventArgs e)
    {
        if (Ui.WindowOf(this) is MainWindow window)
        {
            window.ShowSettings(SettingsPage.UpdatesTab);
        }
    }

    private void OnGitHubClick(object? sender, RoutedEventArgs e) => Ui.OpenExternal($"https://github.com/{AppInfo.Repository}");

    private void OnBackClick(object? sender, RoutedEventArgs e)
    {
        if (Ui.WindowOf(this) is MainWindow window)
        {
            window.ShowCatalog();
        }
    }
}
