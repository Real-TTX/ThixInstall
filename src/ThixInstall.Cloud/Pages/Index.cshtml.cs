using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using ThixInstall.Cloud.Business;
using ThixInstall.Cloud.Controls;
using ThixInstall.Cloud.Web;
using ThixInstall.Shared;

namespace ThixInstall.Cloud.Pages;

/// <summary>
/// The start page: the apps as icons to pick, the package beside them as an open box ("Die Kiste"). Anybody may put a bundle together from the public
/// apps and scripts (while the setting allows it); signed in, every item counts and ThixInstall itself and a profile can be added. The page script posts
/// the form and gets the answer as JSON (<see cref="PackedAnswer"/>); without a script the same post leads to the page of the bundle.
/// /?apps=firefox,vlc&amp;settings=win-dark-mode&amp;os=windows and /?from={token} arrive with something picked, but only what the visitor may see.
/// Our own apps stand first (<see cref="MatApps"/>); the first one picked brings MatLauncher along (<see cref="Companion"/>): visibly, on the page, never
/// in the post.
/// </summary>
[EnableRateLimiting("pack")]
public sealed class IndexModel : AppPageModel
{
    [BindProperty(SupportsGet = true, Name = "os")]
    public string? OsQuery { get; set; }

    /// <summary>Apps to arrive with, by their keys ("firefox,vlc"); an unknown one is left out.</summary>
    [BindProperty(SupportsGet = true, Name = "apps")]
    public string? AppsQuery { get; set; }

    /// <summary>Settings (scripts) to arrive with, by their keys; "win-…" and "mac-…" of the same name are one setting (<see cref="SettingName"/>).</summary>
    [BindProperty(SupportsGet = true, Name = "settings")]
    public string? SettingsQuery { get; set; }

    /// <summary>What must not come along by itself ("matlauncher"): somebody took it out, or a template did not have it.</summary>
    [BindProperty(SupportsGet = true, Name = "without")]
    public string? WithoutQuery { get; set; }

    /// <summary>The token of a bundle to start from ("Als Vorlage nehmen").</summary>
    [BindProperty(SupportsGet = true, Name = "from")]
    public string? FromQuery { get; set; }

    [BindProperty]
    public List<long> PackageIds { get; set; } = [];

    [BindProperty]
    public List<long> ScriptIds { get; set; } = [];

    [BindProperty]
    public string Name { get; set; } = string.Empty;

    [BindProperty]
    public bool IncludesAgent { get; set; }

    [BindProperty]
    public string ProfileId { get; set; } = string.Empty;

    /// <summary>The install options of the picked Thix apps, by package id ("Options[12].Autostart"); a hidden card posts nothing.</summary>
    [BindProperty]
    public Dictionary<long, InstallOptionsForm> Options { get; set; } = [];

    public TargetOs Os { get; private set; } = TargetOs.Windows;

    public bool SignedIn => Me.IsAuthenticated;

    public bool IsAdmin => Me.IsAdmin;

    /// <summary>Our own apps in the order of MatLauncher's catalog: the section before all categories.</summary>
    public IReadOnlyList<PickerItem> MatApps { get; private set; } = [];

    /// <summary>The collections of MatLauncher, as sets of that section.</summary>
    public IReadOnlyList<StarterSet> MatSets { get; private set; } = [];

    /// <summary>MatLauncher, when this visitor can pick it: it comes with the first Mat app and leaves with the last one, unless it was picked by hand.</summary>
    public PickerItem? Companion { get; private set; }

    /// <summary>The companion was ticked by the page, not by the address: it leaves with the last Mat app.</summary>
    public bool CompanionCameAlong { get; private set; }

    /// <summary>The other categories with their apps in the order of the page (<see cref="Shelve"/>).</summary>
    public IReadOnlyList<Shelf> Shelves { get; private set; } = [];

    public IReadOnlyList<StarterSet> Sets { get; private set; } = [];

    /// <summary>The address brought apps along: such an address is nothing for a search engine.</summary>
    public bool IsPrefilled => AppsQuery is not null || SettingsQuery is not null || WithoutQuery is not null || FromQuery is not null;

    public IReadOnlyList<PickerItem> Scripts { get; private set; } = [];

    public IReadOnlyList<Choice> Profiles { get; private set; } = [];

    public string? Error { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!SignedIn && !await CatalogService.IsPublicAsync(Db))
        {
            return Redirect("/Account/Login");
        }

        var template = await BundleService.TemplateAsync(Db, FromQuery, HttpContext.RequestAborted);
        Os = ApiContract.ParseOs(OsQuery) ?? template?.Os ?? GuessOs();
        await LoadAsync();
        Prefill(template);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        Os = ApiContract.ParseOs(OsQuery) ?? TargetOs.Windows;
        long? profile = long.TryParse(ProfileId, out var id) ? id : null;
        var outcome = await BundleService.CreateAsync(Db, SignedIn ? Actor : null,
            new BundleRequest(Os, PackageIds, ScriptIds, Name, SignedIn && IncludesAgent, SignedIn ? profile : null, Choices()), HttpContext.RequestAborted);
        if (WantsJson)
        {
            Response.Headers.CacheControl = "no-store";
            return outcome.Ok ? new JsonResult(await AnswerAsync(outcome.Value!)) : new JsonResult(new PackingError(outcome.Error!)) { StatusCode = StatusCodes.Status400BadRequest };
        }

        if (!outcome.Ok)
        {
            Error = outcome.Error;
            await LoadAsync();
            return Page();
        }

        return Redirect(ApiContract.BundlePage(outcome.Value!));
    }

    /// <summary>The page script asks for JSON; a browser that sends the form itself does not.</summary>
    private bool WantsJson => Request.Headers.Accept.ToString().Contains("application/json", StringComparison.OrdinalIgnoreCase);

    private async Task<PackedAnswer> AnswerAsync(string token)
    {
        var platforms = await AgentService.AvailableAsync(Db, Os, HttpContext.RequestAborted);
        return new PackedAnswer(token, AbsoluteUrl(ApiContract.BundlePage(token)),
            platforms.Select(p => new PackedDownload(p, Ui.DownloadLabel(p), ApiContract.BundleDownload(token) + "?platform=" + p)).ToList());
    }

    /// <summary>"Nur ThixInstall herunterladen": a bundle without apps that installs ThixInstall and enrolls the device (with the chosen profile).</summary>
    public async Task<IActionResult> OnPostAgentOnlyAsync()
    {
        if (!SignedIn)
        {
            return WantsJson
                ? new JsonResult(new PackingError("Bitte melde dich wieder an.")) { StatusCode = StatusCodes.Status401Unauthorized }
                : Redirect("/Account/Login");
        }

        PackageIds = [];
        ScriptIds = [];
        IncludesAgent = true;
        return await OnPostAsync();
    }

    private async Task LoadAsync()
    {
        var (packages, scripts) = await CatalogService.PickerAsync(Db, SignedIn ? Actor : null, Os, HttpContext.RequestAborted);
        MatApps = packages.Where(IsOwn).OrderBy(p => p.SortOrder).ThenBy(p => p.Name, StringComparer.CurrentCulture).ToList();
        MatSets = StarterSets.ForMatApps(await MatAppCatalog.CollectionsAsync(Db, HttpContext.RequestAborted), MatApps);
        Companion = MatApps.FirstOrDefault(p => p.IsMatApp && p.Key == MatAppCatalog.LauncherKey);
        Shelves = Shelve(packages.Where(p => !IsOwn(p)));
        Sets = StarterSets.For(Os, packages);
        Scripts = scripts;
        if (SignedIn)
        {
            Profiles = [new Choice(string.Empty, "Kein Profil"), .. (await ProfileService.ChoicesAsync(Db, HttpContext.RequestAborted)).Select(p => new Choice(p.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), p.Name))];
        }
    }

    /// <summary>Ticks what the address asked for, as far as the page shows it: a hidden app never gets into the page.</summary>
    private void Prefill(BundleTemplate? template)
    {
        var visible = MatApps.Concat(Shelves.SelectMany(s => s.Items)).ToList();
        var keys = Keys(AppsQuery).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var settings = Keys(SettingsQuery).Select(SettingName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        PackageIds = visible.Where(p => keys.Contains(p.Key) || template?.PackageIds.Contains(p.Id) == true).Select(p => p.Id).ToList();
        ScriptIds = Scripts.Where(s => settings.Contains(SettingName(s.Key)) || template?.ScriptIds.Contains(s.Id) == true).Select(s => s.Id).ToList();
        // a template shows exactly the old package; an address with a Mat app is somebody picking it
        if (template is null && Companion is { } companion && !PackageIds.Contains(companion.Id) && HasMatApp
            && !Keys(WithoutQuery).Contains(companion.Key, StringComparer.OrdinalIgnoreCase))
        {
            PackageIds.Insert(0, companion.Id);
            CompanionCameAlong = true;
        }

        foreach (var app in visible.Where(p => p.Installer is not null))
        {
            if (template?.Choices.GetValueOrDefault(app.Id) is { } picked)
            {
                Options[app.Id] = new InstallOptionsForm
                {
                    DesktopShortcut = picked.DesktopShortcut, Autostart = picked.Autostart, AutomaticUpdates = picked.AutomaticUpdates, FileTypes = picked.FileTypes?.ToList(),
                };
            }
        }
    }

    /// <summary>Whether a Mat app other than the companion is picked.</summary>
    public bool HasMatApp => MatApps.Any(p => p.IsMatApp && p.Id != Companion?.Id && PackageIds.Contains(p.Id));

    /// <summary>Our own apps, and what an administrator put into their category.</summary>
    private static bool IsOwn(PickerItem app) => app.IsMatApp || app.Category == MatAppCatalog.Category;

    private static string[] Keys(string? list) => (list ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The name of a setting without its system: "win-show-extensions" and "mac-show-extensions" are "show-extensions".</summary>
    private static string SettingName(string key)
        => key.StartsWith("win-", StringComparison.OrdinalIgnoreCase) || key.StartsWith("mac-", StringComparison.OrdinalIgnoreCase) ? key[4..] : key;

    private static readonly string[] ShelfOrder =
        ["Browser", "Kommunikation", "Office", "Medien", "Bilder", "Sicherheit", "Cloud-Speicher", "Werkzeuge", "Entwicklung"];

    /// <summary>
    /// The categories, the everyday ones first and the popular apps first in them. Categories that fit beside each other in one row of the page
    /// (<paramref name="columns"/> icons) follow each other, so that rows are full and the page stays short.
    /// </summary>
    public static IReadOnlyList<Shelf> Shelve(IEnumerable<PickerItem> packages, int columns = 9)
    {
        var rest = packages.GroupBy(p => p.Category)
            .OrderBy(g => Array.IndexOf(ShelfOrder, g.Key) is >= 0 and var at ? at : ShelfOrder.Length).ThenBy(g => g.Key, StringComparer.CurrentCulture)
            .Select(g => new Shelf(g.Key, g.OrderByDescending(p => p.IsFeatured).ThenBy(p => p.Name, StringComparer.CurrentCulture).ToList()))
            .ToList();
        var shelves = new List<Shelf>();
        while (rest.Count > 0)
        {
            var first = rest[0];
            rest.RemoveAt(0);
            shelves.Add(first);
            var room = (columns - first.Columns % columns) % columns;
            while (rest.Where(s => s.Columns <= room).MaxBy(s => s.Columns) is { } fitting)
            {
                rest.Remove(fitting);
                shelves.Add(fitting);
                room -= fitting.Columns;
            }
        }

        return shelves;
    }

    /// <summary>Whether a switch of a Thix app is on: what was posted (a page shown again after an error), else the default of the app.</summary>
    public bool IsOn(long packageId, string option, bool fallback)
    {
        if (!Options.TryGetValue(packageId, out var posted))
        {
            return fallback;
        }

        return option switch
        {
            nameof(InstallOptionsForm.DesktopShortcut) => posted.DesktopShortcut ?? fallback,
            nameof(InstallOptionsForm.Autostart) => posted.Autostart ?? fallback,
            nameof(InstallOptionsForm.AutomaticUpdates) => posted.AutomaticUpdates ?? fallback,
            _ => posted.FileTypes?.Contains(option, StringComparer.OrdinalIgnoreCase) ?? fallback,
        };
    }

    /// <summary>The posted options as choices (the business layer keeps only what each app offers).</summary>
    private Dictionary<long, InstallChoices> Choices() => Options.ToDictionary(
        option => option.Key,
        option => new InstallChoices(option.Value.DesktopShortcut, option.Value.Autostart, option.Value.AutomaticUpdates,
            option.Value.FileTypes?.Where(type => !string.IsNullOrWhiteSpace(type)).ToList()));

    /// <summary>A Mac sees the Mac apps first; everybody else the Windows apps.</summary>
    private TargetOs GuessOs()
    {
        var agent = Request.Headers.UserAgent.ToString();
        return agent.Contains("Macintosh", StringComparison.OrdinalIgnoreCase) || agent.Contains("Mac OS X", StringComparison.OrdinalIgnoreCase) ? TargetOs.MacOS : TargetOs.Windows;
    }
}

/// <summary>A category of the start page.</summary>
public sealed record Shelf(string Category, IReadOnlyList<PickerItem> Items)
{
    /// <summary>The icons it takes beside each other; one alone still needs room for the name of its category.</summary>
    public int Columns => Math.Max(Items.Count, 2);
}

/// <summary>An app on the start page (Shared/_StartApp).</summary>
public sealed record StartApp(PickerItem App, bool IsPicked, bool IsCompanion = false);

/// <summary>The install options of a Mat app on the start page (Shared/_StartSetup).</summary>
public sealed record StartSetup(PickerItem App, IndexModel Page);

/// <summary>What the page script gets for a package it made: the link to pass on and the downloads there are (none while the cloud has no program for the system).</summary>
public sealed record PackedAnswer(string Token, string Link, IReadOnlyList<PackedDownload> Downloads);

/// <summary>A download of the package: the platform, the words on its button, its address.</summary>
public sealed record PackedDownload(string Platform, string Label, string Url);

/// <summary>Why there is no package.</summary>
public sealed record PackingError(string Error);

/// <summary>The switches of one Thix app on the start page (SETUP-08). <see cref="FileTypes"/> always posts an empty value first, so "none" is "none".</summary>
public sealed class InstallOptionsForm
{
    public bool? DesktopShortcut { get; set; }

    public bool? Autostart { get; set; }

    public bool? AutomaticUpdates { get; set; }

    public List<string>? FileTypes { get; set; }
}
