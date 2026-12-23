namespace ThixInstall.Cloud.Business;

/// <summary>How the icon of an app stands on its white tile (the start page, the package page).</summary>
public enum IconFit
{
    /// <summary>A symbol with room around it.</summary>
    Normal,

    /// <summary>A wide or thin symbol that needs less room around it to look as large as the others.</summary>
    Wide,

    /// <summary>The icon is a tile of its own: it fills the tile to its edges.</summary>
    Full,
}

/// <summary>
/// Where the cloud finds a sharp icon of an app: an address of its own for the apps of the seeded catalog, for every other app the public collection
/// "Dashboard Icons" (homarr-labs, PNG with a height of 512 px) under the name of the app. Always PNG: the desktop app does not draw SVG.
/// Without a hit the icon comes from the package source or the homepage (<see cref="IconFetcher"/>), which often only has 16 or 32 pixels.
/// </summary>
public static class IconLibrary
{
    private const string Cdn = "https://cdn.jsdelivr.net/gh/";
    private const string Collection = Cdn + "homarr-labs/dashboard-icons/png/";
    private const string Chocolatey = Cdn + "chocolatey-community/chocolatey-packages@master/icons/";
    private const string OwnApps = "https://raw.githubusercontent.com/Real-TTX/MatLauncher/main/src/MatLauncher/Assets/apps/";

    /// <summary>The seeded apps whose icon has another name than the app, or lies somewhere else.</summary>
    private static readonly Dictionary<string, string> ByKey = new(StringComparer.Ordinal)
    {
        ["chrome"] = Collection + "google-chrome.png",
        ["vscode"] = Collection + "visual-studio-code.png",
        ["teams"] = Collection + "microsoft-teams.png",
        ["7zip"] = Collection + "7zip.png",
        ["nodejs"] = Collection + "nodejs.png",
        ["python"] = Collection + "python.png",
        ["docker"] = Collection + "docker.png",
        ["vlc"] = Chocolatey + "vlc.png",
        ["notepadplusplus"] = Chocolatey + "notepadplusplus.png",
        ["paintdotnet"] = Chocolatey + "paint.net.png",
        ["everything"] = Chocolatey + "everything.png",
        ["winscp"] = Chocolatey + "winscp.png",
        ["acrobat-reader"] = Cdn + "pauby/ChocoPackages@fb3fc3a/icons/adobereader.png",
        ["sumatrapdf"] = Cdn + "TheCakeIsNaOH/chocolatey-packages@97fc87d57673255d9490a64e54bea94a3db79616/Icons/sumatrapdf.png",
        ["powertoys"] = Cdn + "microsoft/PowerToys@main/doc/images/icons/PowerToys%20icon/PNG/PowerToysAppList.targetsize-256.png",
        ["obs"] = "https://obsproject.com/assets/images/new_icon_small-r.png",
        ["inkscape"] = "https://media.inkscape.org/static/images/inkscape-logo.png",
        ["rectangle"] = "https://rectangleapp.com/apple-touch-icon.png",
        ["the-unarchiver"] = "https://theunarchiver.com/images/unarchiver.png",
        ["thixfred"] = OwnApps + "thixfred.png",
        ["thixclip"] = OwnApps + "thixclip.png",
        ["thixnote"] = OwnApps + "matnote.png",
    };

    /// <summary>The icons that are tiles themselves: on a white tile they would look like a stamp.</summary>
    private static readonly HashSet<string> FullTiles = new(StringComparer.Ordinal) { "vivaldi", "bitwarden", "rectangle", "thixfred", "thixclip", "thixnote" };

    private static readonly HashSet<string> WideSymbols = new(StringComparer.Ordinal)
    {
        "7zip", "sumatrapdf", "docker", "nextcloud", "notepadplusplus", "gimp", "acrobat-reader", "the-unarchiver",
    };

    /// <summary>How the icon of an app fills its tile.</summary>
    public static IconFit FitOf(string key) => FullTiles.Contains(key) ? IconFit.Full : WideSymbols.Contains(key) ? IconFit.Wide : IconFit.Normal;

    /// <summary>The address to try for an app; null when its name gives none.</summary>
    public static string? UrlFor(string key, string name)
    {
        if (ByKey.TryGetValue(key, out var url))
        {
            return url;
        }

        var slug = Text.Slug(name);
        return slug.Length < 2 ? null : Collection + slug + ".png";
    }
}
