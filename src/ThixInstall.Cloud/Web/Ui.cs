using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Html;
using ThixInstall.Cloud.Business;
using ThixInstall.Shared;

namespace ThixInstall.Cloud.Web;

/// <summary>Small helpers for the markup of the toolkit: icons, the logo, initials.</summary>
public static partial class Ui
{
    public const string AppId = "thixinstall";
    public const string AppName = "ThixInstall";

    /// <summary>The accent of ThixInstall (the teal of the logo). White text on it reaches 4.5:1.</summary>
    public const string Accent = "#0F7B6C";

    [GeneratedRegex("^[a-z0-9-]+$")]
    private static partial Regex NameRegex();

    /// <summary>An icon from the page's inline sprite (the toolkit's and ThixInstall's own).</summary>
    public static IHtmlContent Icon(string name, string? extraClass = null)
    {
        if (!NameRegex().IsMatch(name))
        {
            throw new ArgumentException($"'{name}' is not an icon name.", nameof(name));
        }

        var cls = string.IsNullOrEmpty(extraClass) ? "mat-icon" : $"mat-icon {extraClass}";
        return new HtmlString($"<svg class=\"{cls}\" aria-hidden=\"true\" focusable=\"false\"><use href=\"#mat-i-{name}\"></use></svg>");
    }

    /// <summary>The logo of the menu and the sign-in: the app icon of ThixInstall.</summary>
    public static IHtmlContent Logo(string size = "md")
    {
        var px = size switch { "lg" => 56, "sm" => 28, _ => 36 };
        return new HtmlString($"<img class=\"ti-logo ti-logo--{size}\" src=\"/img/logo.svg\" alt=\"{AppName}\" width=\"{px}\" height=\"{px}\" />");
    }

    /// <summary>The colours of the letter tiles of apps without an icon: the same app always gets the same one (a mark, never the colour of a text).</summary>
    private static readonly string[] TileColours = ["#2563eb", "#0f7b6c", "#d6336c", "#7c3aed", "#ea580c", "#0891b2", "#65a30d", "#c2410c", "#4f46e5", "#be185d"];

    public static string TileColour(string key)
    {
        var sum = 0;
        foreach (var c in key)
        {
            sum = (sum * 31 + c) & 0x7fffffff;
        }

        return TileColours[sum % TileColours.Length];
    }

    /// <summary>The icon of an app: its picture from the catalog, or its first letter on a tile in its colour.</summary>
    public static IHtmlContent AppIcon(long id, string key, string name, bool hasIcon, string size = "md")
    {
        if (hasIcon)
        {
            return new HtmlString($"<span class=\"ti-appicon ti-appicon--{size}\"><img src=\"/api/v1/packages/{id}/icon\" alt=\"\" loading=\"lazy\" decoding=\"async\" /></span>");
        }

        var letter = System.Net.WebUtility.HtmlEncode(name.Length == 0 ? "?" : char.ToUpperInvariant(name[0]).ToString());
        return new HtmlString($"<span class=\"ti-appicon ti-appicon--{size} ti-appicon--letter\" aria-hidden=\"true\"><svg class=\"ti-appicon__tile\" viewBox=\"0 0 40 40\" focusable=\"false\"><rect width=\"40\" height=\"40\" rx=\"10\" fill=\"{TileColour(key)}\"/></svg><span class=\"ti-appicon__letter\">{letter}</span></span>");
    }

    /// <summary>
    /// An app or a setting on its tile (start page, package page): the picture on white in the way it fits (<see cref="IconStyle.FitOf"/>), the first letter of
    /// an app without one, the sign of a setting. <paramref name="tick"/> adds the mark of a chosen one.
    /// </summary>
    public static IHtmlContent Stage(PickerItem item, bool tick = false)
    {
        var mark = tick ? $"<span class=\"ti-tick\">{Svg("check")}</span>" : string.Empty;
        if (item.IsScript)
        {
            return new HtmlString($"<span class=\"ti-stage ti-stage--slip\" aria-hidden=\"true\">{Svg(ScriptIcon(item.Key, item.Category))}{mark}</span>");
        }

        if (item.HasIcon)
        {
            var fit = IconStyle.FitOf(item.Key, item.Publisher) switch
            {
                IconFit.Full => " ti-stage--full" + (item.Publisher == IconStyle.OwnPublisher ? " ti-stage--own" : $" ti-stage--{item.Key}"),
                IconFit.Wide => " ti-stage--wide",
                _ => string.Empty,
            };
            return new HtmlString($"<span class=\"ti-stage{fit}\" aria-hidden=\"true\"><img src=\"/api/v1/packages/{item.Id}/icon\" alt=\"\" draggable=\"false\" />{mark}</span>");
        }

        // "The Unarchiver" is a U
        var name = item.Name.StartsWith("The ", StringComparison.Ordinal) ? item.Name[4..] : item.Name;
        var letter = System.Net.WebUtility.HtmlEncode(name.Length == 0 ? "?" : char.ToUpperInvariant(name[0]).ToString());
        return new HtmlString($"<span class=\"ti-stage ti-stage--letter\" aria-hidden=\"true\"><b>{letter}</b>{mark}</span>");
    }

    /// <summary>
    /// A name with soft hyphens where a long word may break, for the narrow places of the start page (also the box, js/start.js takes it from there): between the
    /// parts of "KommasKorrektus", else before the last consonant in front of a vowel ("Energiespar-plan").
    /// </summary>
    public static string Soft(string name) => LongWord().Replace(name, word =>
        WordPart().Replace(word.Value, "\u00AD") is var parts && parts != word.Value ? parts : Syllable().Replace(word.Value, "$1\u00AD"));

    [GeneratedRegex(@"\p{L}{12,}")]
    private static partial Regex LongWord();

    [GeneratedRegex(@"(?<=\p{Ll}{2})(?=\p{Lu}\p{Ll})")]
    private static partial Regex WordPart();

    [GeneratedRegex("(?<=\\p{L})([aeiouyäöü][^aeiouyäöü]*?)(?=(?:sch|sp|st|ch|ck|ph|th|[bfgkp][lr]|[dt]r|[^aeiouyäöü])[aeiouyäöü])", RegexOptions.IgnoreCase)]
    private static partial Regex Syllable();

    /// <summary>The sign of a script on the start page: the seeded ones have their own, every other one gets the one of its category.</summary>
    public static string ScriptIcon(string key, string category) => key switch
    {
        "win-show-extensions" or "mac-show-extensions" => "file-text",
        "win-dark-mode" => "moon",
        "win-high-performance" => "rocket",
        "win-clean-temp" => "broom",
        "win-update-scan" or "mac-brew-upgrade" => "refresh",
        "mac-dock-autohide" => "eye-off",
        "mac-screenshots-downloads" => "image",
        _ => category switch
        {
            "Explorer" or "Finder" => "folder",
            "Darstellung" => "palette",
            "Netzwerk" => "network",
            "Sicherheit" => "shield",
            "System" => "settings",
            _ => "sliders",
        },
    };

    private static string Svg(string icon) => $"<svg class=\"mat-icon\" aria-hidden=\"true\" focusable=\"false\"><use href=\"#mat-i-{icon}\"></use></svg>";

    /// <summary>"7 Apps, 1 Einstellung": what a package holds.</summary>
    public static string Contents(int apps, int scripts)
    {
        var parts = new List<string>();
        if (apps > 0)
        {
            parts.Add(Count(apps, "App", "Apps"));
        }

        if (scripts > 0)
        {
            parts.Add(Count(scripts, "Einstellung", "Einstellungen"));
        }

        return parts.Count == 0 ? "Nur ThixInstall" : string.Join(", ", parts);
    }

    /// <summary>
    /// What to do with the downloaded program, in three steps. The Mac program is only signed ad hoc: since macOS 15 a right click › "Öffnen" no longer gets
    /// past Gatekeeper, only "Dennoch öffnen" in the system settings does (after the first try).
    /// </summary>
    public static IReadOnlyList<string> Steps(ThixInstall.Shared.TargetOs os) => os == ThixInstall.Shared.TargetOs.MacOS
        ? ["Öffne die Zip-Datei und dann ThixInstall.", "Blockiert der Mac es: Systemeinstellungen › Datenschutz & Sicherheit › „Dennoch öffnen“.", "Der Rest läuft von allein."]
        : ["Öffne die heruntergeladene Datei.", "Erlaube die Installation.", "Der Rest läuft von allein."];

    /// <summary>The words on the download button of a platform.</summary>
    public static string DownloadLabel(string platform) => platform switch
    {
        "win-x64" => "Für Windows herunterladen",
        "osx-arm64" => "Mac mit Apple-Chip",
        "osx-x64" => "Mac mit Intel-Chip",
        _ => "Herunterladen",
    };

    /// <summary>What the setup of a Thix app offers, in words: "Desktop-Verknüpfung (aus) · Autostart (an) · Dateitypen .md (an)".</summary>
    public static string InstallerSummary(ThixInstall.Shared.InstallerConfig config)
    {
        static string State(bool on) => on ? "an" : "aus";
        var parts = new List<string>();
        if (config.DesktopShortcut is { } shortcut)
        {
            parts.Add($"Desktop-Verknüpfung ({State(shortcut.Default)})");
        }

        if (config.Autostart is { } autostart)
        {
            parts.Add($"Autostart ({State(autostart.Default)})");
        }

        if (config.AutomaticUpdates is { } updates)
        {
            parts.Add($"Automatische Updates ({State(updates.Default)})");
        }

        parts.AddRange(config.FileTypes.Select(type => $"{type.Extension} öffnen ({State(type.Default)})"));
        return parts.Count == 0 ? "Keine – die App fragt nichts." : string.Join(" · ", parts);
    }

    /// <summary>"1 App", "3 Apps".</summary>
    public static string Count(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{Number(n)} {many}";

    public static string OsName(ThixInstall.Shared.TargetOs os) => os == ThixInstall.Shared.TargetOs.MacOS ? "macOS" : "Windows";

    public static string OsIcon(ThixInstall.Shared.TargetOs os) => os == ThixInstall.Shared.TargetOs.MacOS ? "apple" : "windows";

    public static string Initials(string name)
    {
        var letters = string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(p => char.ToUpperInvariant(p[0])));
        return letters.Length == 0 ? "?" : letters;
    }

    /// <summary>A size in bytes as people read it (German: 1,4 MB).</summary>
    public static string Bytes(long? bytes)
    {
        if (bytes is null)
        {
            return "–";
        }

        var culture = System.Globalization.CultureInfo.InvariantCulture;
        string Format(double value, string unit) => value.ToString(value < 10 ? "0.0" : "0", culture).Replace('.', ',') + " " + unit;
        return bytes.Value switch
        {
            < 1024 => $"{bytes.Value} B",
            < 1024 * 1024 => Format(bytes.Value / 1024d, "KB"),
            _ => Format(bytes.Value / 1024d / 1024d, "MB"),
        };
    }

    /// <summary>A number with a German thousands separator (12.345).</summary>
    public static string Number(long value)
    {
        var text = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var sb = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            if (i > 0 && (text.Length - i) % 3 == 0 && text[i - 1] != '-')
            {
                sb.Append('.');
            }

            sb.Append(text[i]);
        }

        return sb.ToString();
    }
}
