using System.Collections.ObjectModel;
using System.Runtime.Versioning;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ThixInstall.Controls;
using ThixInstall.Core.Business;
using ThixInstall.Core.Infrastructure;
using ThixInstall.Core.Platform;

namespace ThixInstall.Setup;

/// <summary>
/// The Windows setup assistant. ThixInstall installs software for the whole computer, so the work needs administrator
/// rights: the assistant (as the user) starts this program once more with "runas" ("--install --quiet --log …"), shows its
/// steps from the log file and, at the end, starts the installed app as the user. Already elevated, it works itself.
/// It cannot be closed halfway through.
/// </summary>
[SupportedOSPlatform("windows")]
public partial class SetupWindow : ThemedWindow
{
    private readonly bool _isUninstall;
    private readonly bool _isUpdate;
    private readonly ObservableCollection<string> _steps = [];
    private bool _isWorking;
    private bool _isFinished;
    private bool _succeeded;

    /// <summary>For the XAML previewer only.</summary>
    public SetupWindow()
        : this(isUninstall: false)
    {
    }

    private SetupWindow(bool isUninstall)
    {
        InitializeComponent();
        var workArea = WorkArea();
        Width = Math.Min(Width, workArea.Width - 16);
        Height = Math.Min(Height, workArea.Height - 16);

        _isUninstall = isUninstall;
        _isUpdate = !isUninstall && InstallService.IsInstalled;
        StepList.ItemsSource = _steps;
        VersionText.Text = $"Version {(isUninstall ? InstallService.InstalledVersion ?? AppInfo.Version : AppInfo.Version)}";

        if (isUninstall)
        {
            ShowConfirmPage();
        }
        else
        {
            ShowWelcomePage();
        }
    }

    /// <summary>Shows the assistant; <paramref name="finished"/> is called when it was closed.</summary>
    public static void Run(bool isUninstall, Action<bool> finished)
    {
        var window = new SetupWindow(isUninstall);
        window.Closed += (_, _) => finished(window._succeeded);
        window.Show();
        window.Activate();
    }

    protected override void OnClosing(Avalonia.Controls.WindowClosingEventArgs e)
    {
        // Half an installation is worse than a slow one.
        e.Cancel = _isWorking;
        base.OnClosing(e);
    }

    private void ShowWelcomePage()
    {
        Title = _isUpdate ? T("ThixInstall aktualisieren", "Update ThixInstall") : $"ThixInstall {AppInfo.Version} Setup";
        ModeText.Text = _isUpdate ? "Update" : "Setup";
        if (_isUpdate)
        {
            // An update keeps autostart, shortcuts and the cloud connection as they are: nothing to ask.
            WelcomeTitle.Text = "Update";
            WelcomeText.Text = F("Installiert ist {0}, dieses Setup bringt {1}. " +
                               "Der Dienst wird kurz angehalten und danach wieder gestartet. Verbindung, Aufträge und installierte Apps bleiben erhalten.",
                               "Installed: {0}. This setup brings {1}. The service is stopped for a moment and started again. The connection, the jobs and the installed apps are kept.",
                               InstallService.InstalledVersion ?? T("eine ältere Version", "an older version"), AppInfo.Version);
            OptionsCard.IsVisible = false;
            CloudCard.IsVisible = false;
            PrimaryLabel.Text = T("Aktualisieren", "Update");
        }
        else
        {
            // the questions and their defaults from installer.json (SETUP-08): what MatLauncher asks before a quiet install
            var config = InstallerOptions.Config;
            AutostartRow.IsVisible = config.Autostart is not null;
            AutostartToggle.IsChecked = config.Autostart?.Default == true;
            DesktopRow.IsVisible = config.DesktopShortcut is not null;
            DesktopToggle.IsChecked = InstallService.HasDesktopShortcut || config.DesktopShortcut?.Default == true;
            AutoUpdateRow.IsVisible = config.AutomaticUpdates is not null;
            AutoUpdateToggle.IsChecked = config.AutomaticUpdates?.Default == true;
            PrimaryLabel.Text = T("Installieren", "Install");
        }

        PlaceInfo.Show(F("Wird für alle Benutzer installiert nach {0}, mit dem Dienst „{1}“. " +
                       "Windows fragt dafür einmal nach Administratorrechten.",
                       "Installs for all users to {0}, with the service “{1}”. Windows asks for administrator rights once.",
                       InstallService.ProgramFolder, InstallService.ServiceDisplayName), InfoSeverity.Info);
    }

    private void ShowConfirmPage()
    {
        Title = T("ThixInstall deinstallieren", "Uninstall ThixInstall");
        ModeText.Text = T("Deinstallation", "Uninstall");
        WelcomePage.IsVisible = false;
        ConfirmPage.IsVisible = true;
        PrimaryButton.Theme = Ui.Theme("DangerButton");
        PrimaryButton.IsDefault = false;
        PrimaryLabel.Icon = Ui.Icon("Icon.Delete");
        PrimaryLabel.Text = T("Deinstallieren", "Uninstall");
    }

    private async void OnPrimaryClick(object? sender, RoutedEventArgs e)
    {
        if (_isFinished)
        {
            if (_succeeded && !_isUninstall && StartToggle.IsChecked == true)
            {
                InstallService.StartInstalled();
            }

            Close();
            return;
        }

        await RunAsync();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();

    private async Task RunAsync()
    {
        _isWorking = true;
        WelcomePage.IsVisible = ConfirmPage.IsVisible = false;
        ProgressPage.IsVisible = true;
        ProgressTitle.Text = _isUninstall ? T("Entferne …", "Removing …") : _isUpdate ? T("Aktualisiere …", "Updating …") : T("Installiere …", "Installing …");
        PrimaryButton.IsEnabled = CancelButton.IsEnabled = false;

        var arguments = new List<string>();
        if (_isUninstall)
        {
            arguments.AddRange([InstallService.UninstallArgument, InstallService.QuietArgument]);
            if (DeleteDataToggle.IsChecked == true)
            {
                arguments.Add("--delete-data");
            }
        }
        else if (_isUpdate)
        {
            arguments.AddRange([InstallService.UpdateArgument, InstallService.QuietArgument]);
        }
        else
        {
            arguments.AddRange([InstallService.InstallArgument, InstallService.QuietArgument]);
            var config = InstallerOptions.Config;
            arguments.AddRange(InstallerOptions.ToArguments(new Shared.InstallChoices(
                config.DesktopShortcut is null ? null : DesktopToggle.IsChecked == true,
                config.Autostart is null ? null : AutostartToggle.IsChecked == true,
                config.AutomaticUpdates is null ? null : AutoUpdateToggle.IsChecked == true)));

            if (!string.IsNullOrWhiteSpace(CloudBox.Text))
            {
                arguments.AddRange(["--cloud", CloudBox.Text.Trim()]);
                if (!string.IsNullOrWhiteSpace(KeyBox.Text))
                {
                    arguments.AddRange(["--enroll-key", KeyBox.Text.Trim()]);
                }
            }
        }

        var logFile = Path.Combine(Path.GetTempPath(), $"thixinstall-setup-{Guid.NewGuid():N}.log");
        arguments.AddRange(["--log", logFile]);
        string? error = null;
        var tail = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        tail.Tick += (_, _) => ShowLog(logFile);
        tail.Start();
        try
        {
            // The program in the program folder cannot uninstall itself while it runs from there: a copy in the temp folder does.
            var program = App.ExecutablePath;
            if (_isUninstall && InstallService.IsInstalledExecutable(program))
            {
                var copy = Path.Combine(Path.GetTempPath(), $"thixinstall-uninstall-{Guid.NewGuid():N}.exe");
                InstallService.CopyProgram(program, copy);
                program = copy;
            }

            var exitCode = await Elevation.RunElevatedAsync(program, string.Join(' ', arguments.Select(Elevation.Quote)));
            ShowLog(logFile);
            error = exitCode switch
            {
                null => T("Ohne Administratorrechte kann ThixInstall nicht für diesen Computer eingerichtet werden.", "Without administrator rights ThixInstall cannot be set up for this computer."),
                0 => null,
                3 => null, // installed; the connection to the cloud failed (the finish page says so)
                _ => _steps.LastOrDefault(step => StartsWithEither(step, "Fehler", "Error")) ?? F("Das Setup endete mit Code {0}.", "The setup ended with code {0}.", exitCode),
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Log.Error(_isUninstall ? "Uninstall failed" : "Setup failed", exception);
            error = exception.Message;
        }
        finally
        {
            tail.Stop();
            TryDelete(logFile);
        }

        _isWorking = false;
        ShowFinishPage(error);
    }

    private void ShowLog(string logFile)
    {
        try
        {
            if (!File.Exists(logFile))
            {
                return;
            }

            var lines = File.ReadAllLines(logFile);
            for (var index = _steps.Count; index < lines.Length; index++)
            {
                _steps.Add(lines[index]);
            }
        }
        catch (IOException)
        {
            // written right now: next time
        }
    }

    private void ShowFinishPage(string? error)
    {
        _isFinished = true;
        _succeeded = error is null;
        ProgressPage.IsVisible = false;
        FinishPage.IsVisible = true;
        CancelButton.IsVisible = false;
        PrimaryButton.IsEnabled = true;
        PrimaryButton.IsDefault = true;
        PrimaryButton.Theme = Ui.Theme("PrimaryButton");
        PrimaryLabel.Icon = Ui.Icon("Icon.Check");
        PrimaryLabel.Text = T("Fertig", "Done");
        StartCard.IsVisible = _succeeded && !_isUninstall;

        if (error is not null)
        {
            FinishTitle.Text = _isUninstall ? T("Deinstallation fehlgeschlagen", "Uninstall failed") : T("Installation fehlgeschlagen", "Installation failed");
            ResultBar.Show(F("{0}\n\nDetails stehen im Protokoll ({1}).", "{0}\n\nThe details are in the log ({1}).", error, AppPaths.LogDirectory), InfoSeverity.Error);
            return;
        }

        FinishTitle.Text = _isUninstall ? T("ThixInstall wurde entfernt", "ThixInstall was removed") : T("ThixInstall ist bereit", "ThixInstall is ready");
        var cloudProblem = _steps.LastOrDefault(step => StartsWithEither(step, "Die Verbindung zur Cloud", "The connection to the Cloud"));
        ResultBar.Show(_isUninstall
            ? DeleteDataToggle.IsChecked == true ? T("Programm, Dienst und Cloud-Verbindung wurden entfernt.", "The program, the service and the Cloud connection were removed.") : T("Programm und Dienst wurden entfernt. Die Cloud-Verbindung bleibt für eine spätere Installation erhalten.", "The program and the service were removed. The Cloud connection is kept for a later installation.")
            : cloudProblem ?? F("ThixInstall {0} ist installiert. Es läuft im Infobereich der Taskleiste; der Dienst hält die Apps aktuell.", "ThixInstall {0} is installed. It runs in the notification area of the taskbar; the service keeps the apps up to date.", AppInfo.Version),
            cloudProblem is null ? InfoSeverity.Success : InfoSeverity.Warning);
    }

    /// <summary>
    /// A step line of the setup's log in either language: the elevated process writes it in the language of the account it runs as (that account's setting
    /// Sprache, or its system), which need not be the window's (another administrator account).
    /// </summary>
    private static bool StartsWithEither(string step, string german, string english) =>
        step.StartsWith(german, StringComparison.Ordinal) || step.StartsWith(english, StringComparison.Ordinal);

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (IOException)
        {
        }
    }
}
