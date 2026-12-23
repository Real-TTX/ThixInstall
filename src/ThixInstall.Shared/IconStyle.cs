namespace ThixInstall.Shared;

/// <summary>How the icon of an app stands on its white tile, the same on the start page and in the desktop app.</summary>
public enum IconFit
{
    /// <summary>A symbol with room around it.</summary>
    Normal,

    /// <summary>A wide or thin symbol that needs less room around it to look as large as the others.</summary>
    Wide,

    /// <summary>The icon is a tile of its own: it fills the tile to its edges.</summary>
    Full,
}

/// <summary>The one list of icons that do not stand on their tile like the others.</summary>
public static class IconStyle
{
    /// <summary>The publisher of our own apps (Mat and Thix): their logos are tiles, also those of apps this build does not know yet.</summary>
    public const string OwnPublisher = "Matthias Schmoldt";

    /// <summary>The key of ThixInstall itself, the last step of a bundle.</summary>
    public const string AgentKey = "thixinstall";

    /// <summary>The icons that are tiles themselves: on a white tile they would look like a stamp.</summary>
    private static readonly HashSet<string> FullTiles = new(StringComparer.Ordinal) { AgentKey, "vivaldi", "bitwarden", "rectangle" };

    private static readonly HashSet<string> WideSymbols = new(StringComparer.Ordinal)
    {
        "7zip", "sumatrapdf", "docker", "nextcloud", "notepadplusplus", "gimp", "acrobat-reader", "the-unarchiver",
    };

    /// <summary>How the icon of an app fills its tile.</summary>
    public static IconFit FitOf(string key, string? publisher) =>
        publisher == OwnPublisher || FullTiles.Contains(key) ? IconFit.Full : WideSymbols.Contains(key) ? IconFit.Wide : IconFit.Normal;
}
