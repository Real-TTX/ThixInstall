using Microsoft.EntityFrameworkCore;
using ThixInstall.Cloud.Data;

namespace ThixInstall.Cloud.Business;

/// <summary>
/// Looks once for the icon of a package without one: in the collections of <see cref="IconLibrary"/> (sharp), then on its homepage
/// (<c>/apple-touch-icon.png</c>, <c>/favicon.ico</c>). Only a real image is kept (its first bytes decide, see <see cref="CatalogService.IconType"/>); every failure is ignored. An administrator can upload an icon instead.
/// </summary>
public static class IconFetcher
{
    private static readonly string[] Candidates = ["/apple-touch-icon.png", "/apple-touch-icon-precomposed.png", "/favicon.ico"];

    /// <summary>The setting that remembers that the seeded catalog got its icons from the library.</summary>
    public const string LibraryKey = "IconsFromLibrary";

    /// <summary>
    /// Once per cloud: the seeded apps take the icon of the library, also when the homepage already gave them a small one. An icon a person uploaded
    /// (the row names them) stays. Tried again later while the library cannot be reached at all.
    /// </summary>
    public static async Task<int> RefreshSeededAsync(AppDbContext db, CancellationToken ct)
    {
        if (await SettingService.GetRawAsync(db, LibraryKey, ct) is not null)
        {
            return 0;
        }

        var seeded = SeedData.Keys;
        var due = await db.Packages.AsNoTracking()
            .Where(p => seeded.Contains(p.Key) && !db.PackageIcons.Any(i => i.PackageId == p.Id && (i.CreateUserId != null || i.UpdateUserId != null)))
            .Select(p => new { p.Id, p.Key, p.Name }).ToListAsync(ct);
        var found = 0;
        foreach (var package in due)
        {
            if (IconLibrary.UrlFor(package.Key, package.Name) is { } url && await DownloadAsync(url, ct) is { } icon)
            {
                await CatalogService.StoreIconAsync(db, package.Id, icon.Data, icon.Type, ct);
                found++;
            }
        }

        if (found > 0 || due.Count == 0)
        {
            await SettingService.SetAsync(db, LibraryKey, DateTime.UtcNow.ToString("O"), ct);
        }

        return found;
    }

    /// <summary>Tries the packages that were not looked at yet; returns how many got an icon.</summary>
    public static async Task<int> RunAsync(AppDbContext db, int max, CancellationToken ct)
    {
        var due = await db.Packages.AsNoTracking()
            .Where(p => p.IconFetchDate == null && !db.PackageIcons.Any(i => i.PackageId == p.Id))
            .OrderBy(p => p.Id).Take(max).Select(p => new { p.Id, p.Key, p.Name, p.Homepage }).ToListAsync(ct);
        var found = 0;
        foreach (var package in due)
        {
            if (await FetchAsync(package.Key, package.Name, package.Homepage, ct) is { } icon)
            {
                await CatalogService.StoreIconAsync(db, package.Id, icon.Data, icon.Type, ct);
                found++;
            }

            await db.Packages.Where(p => p.Id == package.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.IconFetchDate, DateTime.UtcNow), ct);
        }

        return found;
    }

    /// <summary>Looks for the icon of one package now (a new app of "App hinzufügen"); true when it got one.</summary>
    public static async Task<bool> RunForAsync(AppDbContext db, long packageId, CancellationToken ct)
    {
        var package = await db.Packages.AsNoTracking().Where(p => p.Id == packageId).Select(p => new { p.Key, p.Name, p.Homepage }).FirstOrDefaultAsync(ct);
        var icon = package is null ? null : await FetchAsync(package.Key, package.Name, package.Homepage, ct);
        if (icon is not null)
        {
            await CatalogService.StoreIconAsync(db, packageId, icon.Value.Data, icon.Value.Type, ct);
        }

        await db.Packages.Where(p => p.Id == packageId).ExecuteUpdateAsync(s => s.SetProperty(p => p.IconFetchDate, DateTime.UtcNow), ct);
        return icon is not null;
    }

    /// <summary>An icon at an address a source names (Chocolatey's icons are often SVG); null when it is no image or too large.</summary>
    public static async Task<(byte[] Data, string Type)?> DownloadAsync(string url, CancellationToken ct)
    {
        if (!Text.IsHttpUrl(url))
        {
            return null;
        }

        try
        {
            using var response = await Net.GetAsync(url, TimeSpan.FromSeconds(10), ct);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > CatalogService.MaxIconBytes)
            {
                return null;
            }

            var data = await response.Content.ReadAsByteArrayAsync(ct);
            return data.Length <= CatalogService.MaxIconBytes && CatalogService.IconType(data) is { } type ? (data, type) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private static async Task<(byte[] Data, string Type)?> FetchAsync(string key, string name, string? homepage, CancellationToken ct)
    {
        if (IconLibrary.UrlFor(key, name) is { } url && await DownloadAsync(url, ct) is { } sharp)
        {
            return sharp;
        }

        if (!Uri.TryCreate(homepage, UriKind.Absolute, out var uri))
        {
            return null;
        }

        foreach (var path in Candidates)
        {
            try
            {
                using var response = await Net.GetAsync(new Uri(uri, path).ToString(), TimeSpan.FromSeconds(10), ct);
                if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > CatalogService.MaxIconBytes)
                {
                    continue;
                }

                var data = await response.Content.ReadAsByteArrayAsync(ct);
                if (data.Length <= CatalogService.MaxIconBytes && CatalogService.IconType(data) is { } type and not "image/svg+xml")
                {
                    return (data, type);
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                // try the next one
            }
        }

        return null;
    }
}
