using Avalonia.Controls;
using Avalonia.Interactivity;
using ThixInstall.Controls;
using ThixInstall.Core.Agent;
using ThixInstall.Core.Business;
using ThixInstall.Core.Infrastructure;
using ThixInstall.Core.Models;
using ThixInstall.Dialogs;

namespace ThixInstall.Pages;

/// <summary>
/// The settings: the app's own (look, notifications) through <see cref="SettingsService"/>, the agent's (cloud, sync,
/// updates, autostart) through the agent. A switch applies at once; the business layer says no with a message.
/// </summary>
public partial class SettingsPage : UserControl
{
    public const string GeneralTab = "general";
    public const string CloudTab = "cloud";
    public const string UpdatesTab = "updates";

    private bool _loading;

    public SettingsPage()
    {
        InitializeComponent();
        LoadAppSettings();
        DeviceNameBox.Text = AppInfo.MachineName;

        ThemeChoice.SelectionChanged += (_, _) => Save(settings => settings with { Theme = (Core.Models.ThemeChoice)Math.Max(0, ThemeChoice.SelectedIndex) });
        LanguageRow.LanguageChanged += (_, language) => Save(settings => settings with { Language = language });
        LanguageRow.RestartRequested += (_, _) => App.Instance.Restart();
        NotificationsSwitch.IsCheckedChanged += (_, _) => Save(settings => settings with { ShowNotifications = NotificationsSwitch.IsChecked == true });
        AutostartSwitch.IsCheckedChanged += async (_, _) => await ChangeAgentAsync(new AgentSettingsChange(Autostart: AutostartSwitch.IsChecked == true));
        SyncSwitch.IsCheckedChanged += async (_, _) => await ChangeAgentAsync(new AgentSettingsChange(SyncEnabled: SyncSwitch.IsChecked == true));
        CheckUpdatesSwitch.IsCheckedChanged += async (_, _) => await ChangeAgentAsync(new AgentSettingsChange(CheckForUpdates: CheckUpdatesSwitch.IsChecked == true));
        AutoInstallSwitch.IsCheckedChanged += async (_, _) => await ChangeAgentAsync(new AgentSettingsChange(InstallUpdatesAutomatically: AutoInstallSwitch.IsChecked == true));
        AutoAppsSwitch.IsCheckedChanged += async (_, _) => await ChangeAgentAsync(new AgentSettingsChange(AutoUpdateApps: AutoAppsSwitch.IsChecked == true));
        AgentMonitor.StatusChanged += (_, status) => ApplyStatus(status);
        if (AgentMonitor.Status is { } status)
        {
            ApplyStatus(status);
        }
    }

    public void SelectTab(string tab) => Tabs.SelectedItem = tab switch
    {
        CloudTab => CloudTabItem,
        UpdatesTab => UpdatesTabItem,
        _ => GeneralTabItem,
    };

    private void LoadAppSettings()
    {
        _loading = true;
        var settings = SettingsService.Get();
        ThemeChoice.SelectedIndex = (int)settings.Theme;
        NotificationsSwitch.IsChecked = settings.ShowNotifications;
        LanguageRow.Show(settings.Language);
        _loading = false;
    }

    private void ApplyStatus(AgentStatus status)
    {
        _loading = true;
        try
        {
            var locked = status.IsConfigurationLocked;
            PolicyNote.IsVisible = locked || status.IsCloudDisabled || status.AreUpdatesDisabled;
            AutostartSwitch.IsChecked = status.AutostartEnabled;
            AutostartSwitch.IsEnabled = !locked;
            ThemeChoice.IsEnabled = NotificationsSwitch.IsEnabled = LanguageRow.Choice.IsEnabled = !locked;

            var connected = status.ServerUrl is not null;
            ConnectedPanel.IsVisible = connected;
            ConnectPanel.IsVisible = !connected;
            ConnectButton.IsEnabled = !locked && !status.IsCloudDisabled;
            if (connected)
            {
                ServerText.Text = status.ServerUrl;
                AccountText.Text = status.UserName;
                DeviceText.Text = status.DeviceName;
                ProfileText.Text = status.ProfileName ?? "–";
                StateText.Text = status.CloudMessage + (status.LastSync is { } last ? F(" · zuletzt {0}", " · last {0}", Ui.FormatTime(last)) : "");
                SyncSwitch.IsChecked = status.SyncEnabled;
                SyncSwitch.IsEnabled = !locked;
                DisconnectButton.IsEnabled = !locked;
            }

            SelfUpdateTitle.Text = status.AvailableUpdate is { } update ? F("Version {0} ist verfügbar", "Version {0} is available", update) : $"ThixInstall {status.AgentVersion}";
            SelfUpdateText.Text = status.AreUpdatesDisabled ? T("Updates wurden von einem Administrator deaktiviert.", "Updates were turned off by an administrator.")
                : status.UpdateMessage is { } message ? message + (status.LastUpdateCheck is { } checkedAt ? $" ({Ui.FormatTime(checkedAt)})" : "")
                : T("Noch nicht geprüft.", "Not checked yet.");
            InstallUpdateButton.IsVisible = status.AvailableUpdate is not null && !status.AreUpdatesDisabled;
            CheckUpdateButton.IsEnabled = !status.AreUpdatesDisabled;
            CheckUpdatesSwitch.IsChecked = status.CheckForUpdates;
            AutoInstallSwitch.IsChecked = status.InstallUpdatesAutomatically;
            AutoAppsSwitch.IsChecked = status.AutoUpdateApps;
            CheckUpdatesSwitch.IsEnabled = AutoInstallSwitch.IsEnabled = !locked && !status.AreUpdatesDisabled;
            AutoAppsSwitch.IsEnabled = !locked;

            AgentText.Text = status.IsService
                ? F("Windows-Dienst „ThixInstall Agent“ · {0}", "Windows service “ThixInstall Agent” · {0}", status.AgentVersion)
                : F("Im Programm · {0}", "In the app · {0}", status.AgentVersion);
            RightsText.Text = status.IsElevated
                ? T("Administrator – Apps werden für alle Benutzer installiert.", "Administrator – apps are installed for all users.")
                : T("Benutzer – Installationen für den ganzen Computer fragen nach einem Administrator.", "User – installs for the whole computer ask for an administrator.");
            ManagersText.Text = PackageManagerText();
            var policies = new List<string>();
            if (status.IsConfigurationLocked)
            {
                policies.Add(T("Einstellungen gesperrt", "Settings locked"));
            }

            if (status.IsCloudDisabled)
            {
                policies.Add(T("Cloud deaktiviert", "Cloud turned off"));
            }

            if (status.AreUpdatesDisabled)
            {
                policies.Add(T("Updates deaktiviert", "Updates turned off"));
            }

            PoliciesText.Text = policies.Count == 0 ? T("Keine", "None") : string.Join(" · ", policies);
        }
        finally
        {
            _loading = false;
        }
    }

    private static string PackageManagerText()
    {
        if (OperatingSystem.IsMacOS())
        {
            return Core.Platform.PackageManagers.Brew is { } brew ? $"Homebrew ({brew})" : T("Homebrew nicht installiert – Casks kommen aus dem Cloud-Cache.", "Homebrew not installed – casks come from the Cloud cache.");
        }

        var parts = new List<string>
        {
            Core.Platform.PackageManagers.Winget is not null ? "winget" : T("winget fehlt", "winget missing"),
            Core.Platform.PackageManagers.Chocolatey is not null ? "Chocolatey" : T("Chocolatey nicht installiert", "Chocolatey not installed"),
        };
        return string.Join(" · ", parts);
    }

    private void Save(Func<AppSettings, AppSettings> change)
    {
        if (_loading)
        {
            return;
        }

        try
        {
            SettingsService.Update(change);
            PageMessage.Hide();
        }
        catch (BusinessException exception)
        {
            PageMessage.Show(exception.Message, InfoSeverity.Error);
            LoadAppSettings();
        }
    }

    private async Task ChangeAgentAsync(AgentSettingsChange change)
    {
        if (_loading)
        {
            return;
        }

        try
        {
            await AgentClient.ChangeSettingsAsync(change);
            PageMessage.Hide();
        }
        catch (BusinessException exception)
        {
            PageMessage.Show(exception.Message, InfoSeverity.Error);
        }

        await AgentMonitor.RefreshNowAsync();
    }

    private async void OnConnectClick(object? sender, RoutedEventArgs e)
    {
        var byKey = ConnectModeTabs.SelectedIndex == 1;
        var request = byKey
            ? new ConnectRequest(KeyServerBox.Text ?? "", null, null, KeyBox.Text, DeviceNameBox.Text, ConnectSyncSwitch.IsChecked == true)
            : new ConnectRequest(ServerBox.Text ?? "", UserBox.Text, PasswordBox.Text, null, DeviceNameBox.Text, ConnectSyncSwitch.IsChecked == true);
        ConnectButton.IsEnabled = false;
        ConnectLabel.Text = T("Verbinde …", "Connecting …");
        try
        {
            FormField.ShowError(this, null, "");
            var info = await AgentClient.ConnectAsync(request);
            PasswordBox.Text = "";
            PageMessage.Show(F("Verbunden mit {0} als „{1}“.", "Connected to {0} as “{1}”.", info.UserDisplayName, info.Name), InfoSeverity.Success);
            await AgentMonitor.RefreshNowAsync();
        }
        catch (BusinessException exception)
        {
            if (!FormField.ShowError(this, exception.Field, exception.Message))
            {
                PageMessage.Show(exception.Message, InfoSeverity.Error);
            }
        }
        finally
        {
            ConnectButton.IsEnabled = true;
            ConnectLabel.Text = T("Verbinden", "Connect");
        }
    }

    private async void OnDisconnectClick(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Von der Cloud trennen?", "Disconnect from the Cloud?"),
                T("Das Gerät verlässt die Cloud: der Katalog verschwindet hier, die Cloud kann keine Aufträge mehr senden. Installierte Apps bleiben.",
                    "The device leaves the Cloud: the catalog disappears here and the Cloud can no longer send jobs. Installed apps stay."),
                T("Trennen", "Disconnect"), isDestructive: true))
        {
            return;
        }

        try
        {
            await AgentClient.DisconnectAsync();
            PageMessage.Show(T("Die Verbindung zur Cloud ist getrennt.", "Disconnected from the Cloud."), InfoSeverity.Info);
        }
        catch (BusinessException exception)
        {
            PageMessage.Show(exception.Message, InfoSeverity.Error);
        }

        await AgentMonitor.RefreshNowAsync();
    }

    private void OnOpenCloudClick(object? sender, RoutedEventArgs e)
    {
        if (AgentMonitor.Status?.ServerUrl is { } url)
        {
            Ui.OpenExternal(url);
        }
    }

    private async void OnCheckUpdateClick(object? sender, RoutedEventArgs e)
    {
        CheckUpdateButton.IsEnabled = false;
        try
        {
            var result = await AgentClient.CheckForUpdateAsync();
            PageMessage.Show(result.Message, result.IsUpdateAvailable ? InfoSeverity.Success : InfoSeverity.Info);
        }
        catch (BusinessException exception)
        {
            PageMessage.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
        }

        await AgentMonitor.RefreshNowAsync();
    }

    private async void OnInstallUpdateClick(object? sender, RoutedEventArgs e)
    {
        InstallUpdateButton.IsEnabled = false;
        try
        {
            PageMessage.Show(T("Das Update wird geladen – ThixInstall startet danach neu.", "Downloading the update – ThixInstall restarts afterwards."), InfoSeverity.Info);
            // Asked for in the window: the window comes back after the update (before the agent starts it: on Windows it ends this app).
            UpdateService.ShowWindowAfterUpdate();
            await AgentClient.InstallUpdateAsync();
            if (!AgentClient.UsesService)
            {
                App.Instance.ExitApplication();
            }
        }
        catch (BusinessException exception)
        {
            UpdateService.TakeShowWindowAfterUpdate(); // no update: the next start stays as it is
            PageMessage.Show(exception.Message, InfoSeverity.Error);
            InstallUpdateButton.IsEnabled = true;
        }
    }

    private void OnLogsClick(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.LogDirectory);
        Ui.OpenExternal(AppPaths.LogDirectory);
    }

    private void OnDataClick(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.DataDirectory);
        Ui.OpenExternal(AppPaths.DataDirectory);
    }
}
