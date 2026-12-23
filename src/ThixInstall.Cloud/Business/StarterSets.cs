using ThixInstall.Shared;

namespace ThixInstall.Cloud.Business;

/// <summary>A ready-packed box of the start page: its name and the apps in it that the visitor may see.</summary>
public sealed record StarterSet(string Key, string Name, IReadOnlyList<PickerItem> Apps);

/// <summary>
/// The starter sets of the start page ("Fertig gepackt"): a few apps that belong together, named by the keys of the catalog, per system. A set only
/// ever holds what the caller passes in (what the visitor sees), so an app that is gone or not public just drops out of it. The Mat apps have sets of
/// their own: the collections of MatLauncher (<see cref="ForMatApps"/>).
/// </summary>
public static class StarterSets
{
    /// <summary>A set with fewer apps than this is no help and is not shown.</summary>
    public const int MinApps = 2;

    // the first four are the ones that look out of the box: they differ from set to set
    private static readonly IReadOnlyList<(string Key, string Name, string[] Windows, string[] Mac)> Sets =
    [
        ("essentials", "Das Nötigste",
            ["firefox", "vlc", "7zip", "libreoffice", "keepassxc"],
            ["firefox", "vlc", "the-unarchiver", "libreoffice", "keepassxc"]),
        ("office", "Büro",
            ["thunderbird", "acrobat-reader", "teams", "libreoffice", "chrome", "7zip"],
            ["thunderbird", "acrobat-reader", "teams", "libreoffice", "chrome", "the-unarchiver"]),
        ("family", "Familie",
            ["spotify", "zoom", "signal", "bitwarden", "firefox", "vlc"],
            ["spotify", "zoom", "signal", "bitwarden", "firefox", "vlc"]),
        ("creative", "Kreativ",
            ["gimp", "inkscape", "audacity", "handbrake", "obs", "vlc"],
            ["gimp", "inkscape", "audacity", "handbrake", "obs", "vlc"]),
        ("development", "Entwicklung",
            ["vscode", "git", "nodejs", "python", "docker", "notepadplusplus"],
            ["vscode", "git", "nodejs", "python", "docker"]),
    ];

    /// <summary>The keys every set names for a system (the tests hold them against the seeded catalog).</summary>
    public static IEnumerable<string> KeysFor(TargetOs os) => Sets.SelectMany(s => os == TargetOs.MacOS ? s.Mac : s.Windows).Distinct();

    /// <summary>The sets for a system, made of the apps the visitor sees (<paramref name="visible"/>: the picker of <see cref="CatalogService.PickerAsync"/>).</summary>
    public static IReadOnlyList<StarterSet> For(TargetOs os, IEnumerable<PickerItem> visible)
    {
        var byKey = visible.Where(p => !p.IsScript).ToDictionary(p => p.Key, StringComparer.Ordinal);
        return Sets
            .Select(s => new StarterSet(s.Key, s.Name, (os == TargetOs.MacOS ? s.Mac : s.Windows).Select(key => byKey.GetValueOrDefault(key)).OfType<PickerItem>().ToList()))
            .Where(s => s.Apps.Count >= MinApps)
            .ToList();
    }

    /// <summary>The collections of MatLauncher as sets, made of the Mat apps the visitor sees.</summary>
    public static IReadOnlyList<StarterSet> ForMatApps(IEnumerable<MatCollection> collections, IEnumerable<PickerItem> visible)
    {
        var byKey = visible.Where(p => p.IsMatApp).ToDictionary(p => p.Key, StringComparer.Ordinal);
        return collections
            .Select(c => new StarterSet(c.Id, c.Name, c.Keys.Select(key => byKey.GetValueOrDefault(key)).OfType<PickerItem>().ToList()))
            .Where(s => s.Apps.Count >= MinApps)
            .ToList();
    }
}
