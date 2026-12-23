using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ThixInstall.Cloud.Data;
using ThixInstall.Shared;

namespace ThixInstall.Cloud.Business;

/// <summary>One app of the live catalog of MatLauncher, as far as ThixInstall needs it.</summary>
public sealed record MatApp(string Key, string Name, string Tagline, string Relevance, string Repository, string Manifest, string? MacBundle, string? IconUrl, string? IconSha256, bool Retired, bool LeaveAloneWhileRunning);

/// <summary>A hand-picked group of the launcher ("Das ganze Büro"): a starter set of the start page.</summary>
public sealed record MatCollection(string Id, string Name, IReadOnlyList<string> Keys);

/// <summary>
/// Our own apps (Mat and Thix) in the catalog. They come from the live catalog of MatLauncher (<c>docs/catalog.json</c> on its main branch), the same list
/// the launcher shows, so a new app appears here without a release of ThixInstall. A package an administrator changed or deleted stays as it is. Only
/// repositories of <see cref="Owner"/> are taken: the file decides what devices install.
/// </summary>
public static class MatAppCatalog
{
    public const string Url = "https://raw.githubusercontent.com/Real-TTX/MatLauncher/main/docs/catalog.json";
    public const string Owner = "Real-TTX/";
    public const string Category = "Mat-Apps";

    /// <summary>MatLauncher keeps the Mat apps up to date and needs no account: the start page adds it to the first Mat app somebody picks.</summary>
    public const string LauncherKey = "matlauncher";

    public const string SyncedKey = "MatAppsSynced";
    public const string CollectionsKey = "MatAppCollections";

    /// <summary>The setting with the logos this cloud loaded: the SHA-256 by the key of the app.</summary>
    public const string LogosKey = "MatAppLogos";

    /// <summary>The setting with the keys of the apps no device may update while they run.</summary>
    public const string LeftAloneKey = "MatAppsLeftAlone";

    public static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    /// <summary>Apps that changed their name: the package of the old key becomes the new one.</summary>
    private static readonly Dictionary<string, string> OldKeys = new(StringComparer.Ordinal) { ["matnote"] = "thixnote" };

    /// <summary>Reads the catalog; entries that are incomplete or of a foreign repository are left out. Throws <see cref="JsonException"/> for no JSON.</summary>
    public static (IReadOnlyList<MatApp> Apps, IReadOnlyList<MatCollection> Collections) Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var apps = new List<MatApp>();
        if (Child(root, "launcher") is { } launcher && Read(launcher, LauncherKey, "Installiert deine Mat-Apps und hält sie aktuell.", "top") is { } own)
        {
            apps.Add(own);
        }

        foreach (var entry in Items(root, "apps"))
        {
            if (Text(entry, "id") is { } id && Business.Text.Slug(id) == id && Read(entry, id, null, Text(entry, "relevance") ?? "normal") is { } app
                && apps.All(a => a.Key != app.Key))
            {
                apps.Add(app);
            }
        }

        var known = apps.Where(a => !a.Retired).Select(a => a.Key).ToHashSet(StringComparer.Ordinal);
        var collections = new List<MatCollection>();
        foreach (var entry in Items(root, "collections"))
        {
            var keys = Items(entry, "apps").Where(k => k.ValueKind == JsonValueKind.String).Select(k => k.GetString()!).Where(known.Contains).Distinct().ToList();
            if (Text(entry, "id") is { } id && Child(entry, "name") is { } name && Text(name, "de") is { } german && keys.Count > 1)
            {
                collections.Add(new MatCollection(id, german, keys));
            }
        }

        return (apps, collections);
    }

    /// <summary>Reads the live catalog when the last time is longer ago than <see cref="Interval"/>; returns how many packages are new.</summary>
    public static async Task<int> SyncAsync(AppDbContext db, CancellationToken ct = default)
    {
        if (DateTime.TryParse(await SettingService.GetRawAsync(db, SyncedKey, ct), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var last)
            && DateTime.UtcNow - last < Interval)
        {
            return 0;
        }

        using var response = await Net.GetAsync(Url, TimeSpan.FromSeconds(30), ct);
        response.EnsureSuccessStatusCode();
        var (apps, collections) = Parse(await response.Content.ReadAsStringAsync(ct));
        if (apps.Count == 0)
        {
            return 0;
        }

        var added = await StoreAsync(db, apps, ct);
        await FetchIconsAsync(db, apps, ct);
        await SettingService.SetAsync(db, CollectionsKey, JsonSerializer.Serialize(collections), ct);
        await SettingService.SetAsync(db, LeftAloneKey, JsonSerializer.Serialize(apps.Where(a => a.LeaveAloneWhileRunning).Select(a => a.Key)), ct);
        await SettingService.SetAsync(db, SyncedKey, DateTime.UtcNow.ToString("O"), ct);
        return added;
    }

    /// <summary>The collections of the last sync (none before the first one).</summary>
    public static async Task<IReadOnlyList<MatCollection>> CollectionsAsync(AppDbContext db, CancellationToken ct = default)
        => await SettingService.GetRawAsync(db, CollectionsKey, ct) is { Length: > 0 } json ? JsonSerializer.Deserialize<List<MatCollection>>(json) ?? [] : [];

    /// <summary>The keys of the apps that work for hours and are never updated while they run (<see cref="PackageDto.LeaveAloneWhileRunning"/>); null before the first sync.</summary>
    public static async Task<IReadOnlySet<string>?> LeftAloneAsync(AppDbContext db, CancellationToken ct = default)
        => await SettingService.GetRawAsync(db, LeftAloneKey, ct) is { Length: > 0 } json ? JsonSerializer.Deserialize<HashSet<string>>(json) : null;

    private static async Task<int> StoreAsync(AppDbContext db, IReadOnlyList<MatApp> apps, CancellationToken ct)
    {
        var keys = apps.Select(a => a.Key).Concat(OldKeys.Values).ToList();
        // also the deleted ones: what an administrator removed does not come back
        var existing = await db.Packages.IgnoreQueryFilters().Where(p => keys.Contains(p.Key)).ToListAsync(ct);
        var added = 0;
        foreach (var (app, order) in apps.OrderBy(Rank).Select((app, index) => (app, index)))
        {
            var package = existing.FirstOrDefault(p => p.Key == app.Key)
                ?? (OldKeys.TryGetValue(app.Key, out var old) ? existing.FirstOrDefault(p => p.Key == old) : null);
            if (package is null)
            {
                if (app.Retired)
                {
                    continue;
                }

                package = new Package { Key = app.Key, IsPublic = true };
                db.Packages.Add(package);
                added++;
            }
            else if (package.UpdateState == SoftEntity.Deleted || package.UpdateUserId is not null)
            {
                continue;
            }

            package.Key = app.Key;
            package.Name = app.Name;
            package.Publisher = "Matthias Schmoldt";
            package.Category = Category;
            package.Homepage = "https://github.com/" + app.Repository;
            package.Description = app.Tagline;
            package.IsPublic = !app.Retired;
            package.IsFeatured = app.Relevance == "top";
            package.SortOrder = order;
            package.WindowsMethod = InstallMethod.ThixApp;
            package.MacMethod = InstallMethod.ThixApp;
            if (package.ThixRepository != app.Repository || package.ThixManifest != app.Manifest)
            {
                // the release of the old address no longer counts
                package.ResolvedDate = null;
            }

            package.ThixRepository = app.Repository;
            package.ThixManifest = app.Manifest;
            package.MacAppBundleName = app.MacBundle;
            // the homepage is the repository, its icon would be the one of GitHub: FetchIconsAsync takes the logo
            package.IconFetchDate ??= DateTime.UtcNow;
        }

        await db.SaveChangesAsync(ct);
        return added;

        static int Rank(MatApp app) => app.Key == LauncherKey ? 0 : app.Relevance switch { "top" => 1, "special" => 3, _ => 2 };
    }

    /// <summary>
    /// Loads the logos that are new or changed. An icon an administrator uploaded stays (the row names them), and so does an app whose icon they removed: a logo
    /// that was loaded once and is no longer there is not loaded again.
    /// </summary>
    private static async Task FetchIconsAsync(AppDbContext db, IReadOnlyList<MatApp> apps, CancellationToken ct)
    {
        var loaded = await SettingService.GetRawAsync(db, LogosKey, ct) is { Length: > 0 } json ? JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [] : [];
        var byKey = apps.Where(a => a.IconUrl is not null && !a.Retired).ToDictionary(a => a.Key);
        var keys = byKey.Keys.ToList();
        var packages = await db.Packages.AsNoTracking().Where(p => keys.Contains(p.Key))
            .Select(p => new
            {
                p.Id, p.Key, HasIcon = db.PackageIcons.Any(i => i.PackageId == p.Id),
                IsUploaded = db.PackageIcons.Any(i => i.PackageId == p.Id && (i.CreateUserId != null || i.UpdateUserId != null)),
            }).ToListAsync(ct);
        var changed = false;
        foreach (var package in packages)
        {
            var app = byKey[package.Key];
            var known = loaded.GetValueOrDefault(package.Key);
            // without a checksum in the catalog (MatLauncher itself) only the file tells
            var isDue = package.HasIcon ? !package.IsUploaded && (known is null || app.IconSha256 != known) : known is null;
            if (!isDue || await IconFetcher.DownloadAsync(app.IconUrl!, ct) is not { } icon)
            {
                continue;
            }

            var sha = Convert.ToHexString(SHA256.HashData(icon.Data)).ToLowerInvariant();
            if (package.HasIcon && sha == known)
            {
                continue;
            }

            await CatalogService.StoreIconAsync(db, package.Id, icon.Data, icon.Type, ct);
            loaded[package.Key] = sha;
            changed = true;
        }

        if (changed)
        {
            await SettingService.SetAsync(db, LogosKey, JsonSerializer.Serialize(loaded), ct);
        }
    }

    private static MatApp? Read(JsonElement entry, string key, string? tagline, string relevance)
    {
        var repository = Text(entry, "repository");
        var manifest = Text(entry, "manifest");
        var file = manifest?[(manifest.LastIndexOf('/') + 1)..];
        if (Text(entry, "name") is not { Length: <= 100 } name || !ThixAppResolver.IsValidRepository(repository) || !ThixAppResolver.IsValidManifest(file)
            || !repository!.StartsWith(Owner, StringComparison.Ordinal))
        {
            return null;
        }

        var bundle = Child(entry, "mac") is { } mac && Text(mac, "bundle") is { } b && b.EndsWith(".app", StringComparison.Ordinal) && b.IndexOfAny(['/', '\\']) < 0 ? b : null;
        return new MatApp(key, name, tagline ?? Business.Text.Clip(Text(entry, "tagline"), 300), relevance, repository, file!, bundle, Text(entry, "icon"),
            Text(entry, "iconSha256")?.ToLowerInvariant(), IsTrue(entry, "retired"), IsTrue(entry, "leaveAloneWhileRunning"));
    }

    private static bool IsTrue(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string? Text(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? Business.Text.Clean(value.GetString(), 500) : null;

    private static JsonElement? Child(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;

    private static IEnumerable<JsonElement> Items(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
}
