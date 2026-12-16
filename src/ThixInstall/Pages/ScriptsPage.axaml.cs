using Avalonia.Controls;
using Avalonia.Interactivity;
using ThixInstall.Controls;
using ThixInstall.Core.Agent;
using ThixInstall.Core.Models;
using ThixInstall.Dialogs;
using ThixInstall.Shared;
using ThixInstall.ViewModels;

namespace ThixInstall.Pages;

/// <summary>Scripts of the catalog: run one on this device (it becomes a job).</summary>
public partial class ScriptsPage : UserControl, ISearchablePage
{
    private static string AllCategories => T("Alle Kategorien", "All categories");

    private List<ScriptRowViewModel> _all = [];
    private string _search = "";
    private string? _message;

    public ScriptsPage()
    {
        InitializeComponent();
        CategoryChoice.ItemsSource = new[] { AllCategories };
        CategoryChoice.SelectedIndex = 0;
        CategoryChoice.SelectionChanged += (_, _) => Apply();
        ContextChoice.SelectionChanged += (_, _) => Apply();
        AgentMonitor.CatalogChanged += (_, _) => _ = LoadAsync();
        AttachedToVisualTree += (_, _) => _ = LoadAsync();
    }

    public string SearchHint => T("Skripte suchen", "Search scripts");

    public void SetSearch(string text)
    {
        _search = text.Trim();
        Apply();
    }

    private async Task LoadAsync()
    {
        try
        {
            var snapshot = await AgentClient.GetCatalogAsync();
            _message = snapshot.Message;
            _all = snapshot.Scripts.Select(script => new ScriptRowViewModel(script)).OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            var categories = _all.Select(row => row.Category).Distinct().OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToList();
            var current = CategoryChoice.SelectedItem as string ?? AllCategories;
            CategoryChoice.ItemsSource = new[] { AllCategories }.Concat(categories).ToList();
            CategoryChoice.SelectedItem = categories.Contains(current) ? current : AllCategories;
            Apply();
        }
        catch (BusinessException exception)
        {
            Message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private void Apply()
    {
        IEnumerable<ScriptRowViewModel> rows = _all;
        if (CategoryChoice.SelectedItem is string category && category != AllCategories)
        {
            rows = rows.Where(row => row.Category == category);
        }

        rows = ContextChoice.SelectedIndex switch
        {
            1 => rows.Where(row => row.Script.Context == ScriptContext.User),
            2 => rows.Where(row => row.Script.Context == ScriptContext.System),
            _ => rows,
        };
        if (_search.Length > 0)
        {
            rows = rows.Where(row => row.Name.Contains(_search, StringComparison.CurrentCultureIgnoreCase) ||
                                     (row.Description?.Contains(_search, StringComparison.CurrentCultureIgnoreCase) ?? false));
        }

        var list = rows.ToList();
        Rows.ItemsSource = list;
        Summary.Text = _all.Count == 0 ? T("Skripte und Makros aus dem Katalog deiner Cloud.", "Scripts and macros from the catalog of your Cloud.") : F("{0} Skripte für {1}", "{0} scripts for {1}", _all.Count, Core.Infrastructure.AppInfo.PlatformName);
        EmptyState.IsVisible = list.Count == 0;
        Scroller.IsVisible = list.Count > 0;
        ToolbarRow.IsVisible = _all.Count > 0;
        EmptyText.Text = _all.Count == 0 ? _message ?? T("Der Katalog hat keine Skripte für dieses System.", "The catalog has no scripts for this system.") : T("Kein Skript passt zu Suche und Filter.", "No script matches the search and filter.");
    }

    private async void OnRunClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not ScriptRowViewModel row)
        {
            return;
        }

        var rights = row.Script.Context == ScriptContext.System ? T("mit Administratorrechten", "with administrator rights") : T("als angemeldeter Benutzer", "as the signed-in user");
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), F("„{0}“ ausführen?", "Run “{0}”?", row.Name),
                F("Das Skript läuft auf diesem Gerät {0} ({1}).", "The script runs on this device {0} ({1}).", rights, row.ShellText) + (row.HasDescription ? "\n\n" + row.Description : ""), T("Ausführen", "Run")))
        {
            return;
        }

        try
        {
            var job = await AgentClient.EnqueueAsync(new JobRequest(ActionKind.RunScript, ScriptId: row.Id));
            Message.Show(F("„{0}“ ist eingeplant.", "“{0}” is scheduled.", row.Name), InfoSeverity.Success);
            await AgentMonitor.RefreshNowAsync();
            App.Instance.MainWindow?.ShowJobs(job.Id);
        }
        catch (BusinessException exception)
        {
            Message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private void OnJobsClick(object? sender, RoutedEventArgs e) => App.Instance.MainWindow?.ShowJobs();
}
