using System.Net;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using ThixInstall.Cloud.Business;
using ThixInstall.Cloud.Data;
using ThixInstall.Cloud.Web;
using ThixInstall.Shared;

namespace ThixInstall.Cloud.Tests;

/// <summary>Our own apps from the live catalog of MatLauncher: what is taken, and that the work of an administrator stays.</summary>
[Collection(TestWorld.Collection)]
public sealed class MatAppCatalogTests
{
    private const string Catalog = """
        {
          "launcher": { "name": "MatLauncher", "repository": "Real-TTX/MatLauncher", "manifest": "https://github.com/x/matlauncher-update.json", "icon": "https://icons.example.com/a.png" },
          "collections": [ { "id": "office", "name": { "de": "Das ganze Büro" }, "apps": ["matnote", "thixfred", "gone", "unknown"] }, { "id": "one", "name": { "de": "Allein" }, "apps": ["matnote"] } ],
          "apps": [
            { "id": "thixfred", "name": "ThixFred", "tagline": "Launcher", "relevance": "normal", "repository": "Real-TTX/ThixFred", "manifest": "https://github.com/x/thixfred-update.json", "icon": "https://icons.example.com/a.png", "mac": { "bundle": "ThixFred.app" } },
            { "id": "matnote", "name": "MatNote", "tagline": "Notizen", "relevance": "top", "repository": "Real-TTX/MatNoteDesktop", "manifest": "https://github.com/x/matnote-update.json", "mac": { "bundle": "../evil.app" } },
            { "id": "gone", "name": "Gone", "tagline": "Alt", "repository": "Real-TTX/Gone", "manifest": "https://github.com/x/gone-update.json", "retired": true },
            { "id": "foreign", "name": "Foreign", "tagline": "Fremd", "repository": "Somebody/Foreign", "manifest": "https://github.com/x/foreign-update.json" },
            { "id": "../bad", "name": "Bad", "repository": "Real-TTX/Bad", "manifest": "https://github.com/x/bad-update.json" }
          ]
        }
        """;

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1];

    [Fact]
    public void OnlyCompleteAppsOfOurOwnRepositoriesAreTaken()
    {
        var (apps, collections) = MatAppCatalog.Parse(Catalog);
        Assert.Equal(["matlauncher", "thixfred", "matnote", "gone"], apps.Select(a => a.Key));
        Assert.Equal("matnote-update.json", apps[2].Manifest);
        Assert.Equal("ThixFred.app", apps[1].MacBundle);
        Assert.Null(apps[2].MacBundle);
        Assert.True(apps[3].Retired);
        var office = Assert.Single(collections);
        Assert.Equal(["matnote", "thixfred"], office.Keys);
    }

    [DbFact]
    public async Task TheAppsArriveOnceAndWhatAnAdministratorDidStays()
    {
        await using var test = await TestDatabase.CreateAsync();
        var admin = await test.AddUserAsync("admin", admin: true);
        // the seeded ThixNote (never touched) becomes MatNote; ThixFred was renamed by a person and stays
        var note = await test.AddPackageAsync("thixnote");
        var fred = await test.AddPackageAsync("thixfred");
        await test.Db.Packages.Where(p => p.Id == fred.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.Name, "Mein Fred").SetProperty(p => p.UpdateUserId, admin.Id));
        var world = new FakeWorld(r => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = r.RequestUri!.AbsoluteUri == MatAppCatalog.Url ? new StringContent(Catalog) : new ByteArrayContent(Png),
        });
        try
        {
            Net.UseHandlerForTests(world);
            Assert.Equal(1, await MatAppCatalog.SyncAsync(test.NewContext()));
            var requests = world.Requests;
            Assert.Equal(0, await MatAppCatalog.SyncAsync(test.NewContext()));
            Assert.Equal(requests, world.Requests);

            var packages = await test.NewContext().Packages.ToDictionaryAsync(p => p.Key);
            Assert.Equal(["matlauncher", "matnote", "thixfred"], packages.Keys.Order());
            Assert.Equal(note.Id, packages["matnote"].Id);
            Assert.Equal("Real-TTX/MatNoteDesktop", packages["matnote"].ThixRepository);
            Assert.Equal("Mein Fred", packages["thixfred"].Name);
            // the catalog and three small logos, never an installer; and our apps are resolved before all others
            Assert.True(requests <= 4, $"{requests} requests");
            await test.AddPackageAsync("another");
            await test.NewContext().Packages.Where(p => p.Key == "matnote").ExecuteUpdateAsync(s => s.SetProperty(p => p.ResolvedDate, DateTime.UtcNow.AddDays(-1)));
            Assert.Equal([packages["matlauncher"].Id, packages["matnote"].Id], (await ReleaseService.DueAsync(test.NewContext())).Take(2));
            Assert.True(await test.NewContext().PackageIcons.AnyAsync(i => i.PackageId == packages["matlauncher"].Id));
            Assert.Equal("Das ganze Büro", Assert.Single(await MatAppCatalog.CollectionsAsync(test.NewContext())).Name);

            // an administrator deletes MatLauncher: the next sync leaves it deleted
            await using (var db = test.NewContext())
            {
                db.Packages.Remove(await db.Packages.SingleAsync(p => p.Key == "matlauncher"));
                await db.SaveChangesAsync();
                await SettingService.SetAsync(db, MatAppCatalog.SyncedKey, DateTime.UtcNow.AddDays(-1).ToString("O"));
            }

            Assert.Equal(0, await MatAppCatalog.SyncAsync(test.NewContext()));
            Assert.False(await test.NewContext().Packages.AnyAsync(p => p.Key == "matlauncher"));
        }
        finally
        {
            Net.UseHandlerForTests(TestDatabase.Offline);
        }
    }

    private static string Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    /// <summary>The catalog with ThixFred alone.</summary>
    private static string OnlyFred(string repository, bool retired = false, byte[]? logo = null) => $$"""
        { "apps": [ { "id": "thixfred", "name": "ThixFred", "tagline": "Launcher", "relevance": "top", "repository": "{{repository}}", "manifest": "https://github.com/x/thixfred-update.json",
            "icon": "https://icons.example.com/{{Sha(logo ?? Png)[..8]}}.png", "iconSha256": "{{Sha(logo ?? Png)}}", "retired": {{(retired ? "true" : "false")}}, "leaveAloneWhileRunning": true } ] }
        """;

    private static async Task SyncAgainAsync(TestDatabase test)
    {
        await SettingService.SetAsync(test.NewContext(), MatAppCatalog.SyncedKey, DateTime.UtcNow.AddDays(-1).ToString("O"));
        await MatAppCatalog.SyncAsync(test.NewContext());
    }

    [DbFact]
    public async Task AChangedLogoArrivesButNeverOverWhatAnAdministratorDidToTheIcon()
    {
        await using var test = await TestDatabase.CreateAsync();
        var admin = await test.AddUserAsync("admin", admin: true);
        var actor = new Actor(admin.Id, true);
        byte[] second = [.. Png, 2], third = [.. Png, 3], uploaded = [.. Png, 9];
        var logo = Png;
        var world = new FakeWorld(r => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = r.RequestUri!.AbsoluteUri == MatAppCatalog.Url ? new StringContent(OnlyFred("Real-TTX/ThixFred", logo: logo)) : new ByteArrayContent(logo),
        });
        try
        {
            Net.UseHandlerForTests(world);
            await MatAppCatalog.SyncAsync(test.NewContext());
            var id = (await test.NewContext().Packages.SingleAsync()).Id;
            async Task<byte[]?> IconAsync() => (await CatalogService.IconAsync(test.NewContext(), id))?.Data;
            Assert.Equal(Png, await IconAsync());

            // the same logo is not loaded again, a new one is
            var requests = world.Requests;
            await SyncAgainAsync(test);
            Assert.Equal(requests + 1, world.Requests);
            logo = second;
            await SyncAgainAsync(test);
            Assert.Equal(second, await IconAsync());

            // removed by an administrator: it stays away, also when there is a new logo
            Assert.True((await CatalogService.SetIconAsync(test.NewContext(), actor, id, null)).Ok);
            await SyncAgainAsync(test);
            logo = third;
            await SyncAgainAsync(test);
            Assert.Null(await IconAsync());

            // uploaded by an administrator (the request names them): it stays too
            await using (var db = test.NewContext())
            {
                db.ActingUserId = admin.Id;
                Assert.True((await CatalogService.SetIconAsync(db, actor, id, uploaded)).Ok);
            }

            await SyncAgainAsync(test);
            Assert.Equal(uploaded, await IconAsync());
        }
        finally
        {
            Net.UseHandlerForTests(TestDatabase.Offline);
        }
    }

    [DbFact]
    public async Task ResolvingAPackageIsNotAnEditSoTheCatalogStillReachesIt()
    {
        await using var test = await TestDatabase.CreateAsync();
        var admin = await test.AddUserAsync("admin", admin: true);
        var catalog = OnlyFred("Real-TTX/ThixFred");
        Net.UseHandlerForTests(new FakeWorld(r => r.RequestUri!.AbsoluteUri == MatAppCatalog.Url ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(catalog) } : null));
        try
        {
            await MatAppCatalog.SyncAsync(test.NewContext());
            var id = (await test.NewContext().Packages.SingleAsync()).Id;
            await using (var request = test.NewContext())
            {
                request.ActingUserId = admin.Id;
                Assert.True((await ReleaseService.ResolveNowAsync(request, new Actor(admin.Id, true), id)).Ok);
            }

            catalog = OnlyFred("Real-TTX/ThixFredNew", retired: true);
            await SyncAgainAsync(test);
            var package = await test.NewContext().Packages.SingleAsync();
            Assert.Equal("Real-TTX/ThixFredNew", package.ThixRepository);
            Assert.False(package.IsPublic);

            // an edit still counts, and resolving after it does not take it back
            await using (var request = test.NewContext())
            {
                request.ActingUserId = admin.Id;
                await CatalogService.SaveGeneralAsync(request, new Actor(admin.Id, true), new PackageInput { Id = id, Name = "Mein Fred", Category = "Werkzeuge" });
                await ReleaseService.ResolveNowAsync(request, new Actor(admin.Id, true), id);
            }

            await SyncAgainAsync(test);
            Assert.Equal("Mein Fred", (await test.NewContext().Packages.SingleAsync()).Name);
        }
        finally
        {
            Net.UseHandlerForTests(TestDatabase.Offline);
        }
    }

    [DbFact]
    public async Task ANewReleaseBehindTheSameAddressIsFetchedWithTheChecksumOfItsManifest()
    {
        await using var test = await TestDatabase.CreateAsync();
        byte[] first = [.. "MZ first"u8], second = [.. "MZ second"u8], third = [.. "MZ third"u8];
        var published = first; // what the address of the setup sends
        var named = first; // what the manifest names
        var setups = 0;
        Net.UseHandlerForTests(new FakeWorld(r =>
        {
            var url = r.RequestUri!.AbsoluteUri;
            if (url.EndsWith("ThixFredSetup.exe", StringComparison.Ordinal))
            {
                setups++;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(published) };
            }

            return url == MatAppCatalog.Url ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(OnlyFred("Real-TTX/ThixFred")) }
                : url.EndsWith("thixfred-update.json", StringComparison.Ordinal)
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($$"""{ "version": "0.1.{{named.Length}}", "setup": "ThixFredSetup.exe", "sha256": "{{Sha(named)}}" }""") }
                    : null;
        }));
        DownloadCache.UseDirectory(Directory.CreateTempSubdirectory("thixinstall-cache-").FullName);
        try
        {
            await MatAppCatalog.SyncAsync(test.NewContext());
            var package = await test.NewContext().Packages.SingleAsync();
            await ReleaseService.ResolveAsync(test.NewContext(), package.Id);
            async Task<PackageDto> OnDeviceAsync() => Assert.Single((await CatalogService.CatalogAsync(test.NewContext(), null, TargetOs.Windows, CpuArchitecture.X64)).Packages);
            var plan = (await OnDeviceAsync()).Install!;
            Assert.True((await OnDeviceAsync()).LeaveAloneWhileRunning);
            var releaseId = long.Parse(plan.DownloadUrl!.Split('/').Last(), System.Globalization.CultureInfo.InvariantCulture);
            Task<Outcome<CachedFile>> GetAsync() => DownloadCache.ReleaseAsync(test.NewContext(), releaseId, CancellationToken.None);

            // a new release came out after the last look at the manifest; many devices ask at once
            published = named = second;
            await test.NewContext().Releases.ExecuteUpdateAsync(s => s.SetProperty(r => r.ResolvedDate, DateTime.UtcNow.AddHours(-1)));
            var answers = await Task.WhenAll(GetAsync(), GetAsync(), GetAsync());
            Assert.All(answers, a => Assert.Equal(Sha(second), a.Value?.Sha256));
            Assert.Equal(1, setups);
            Assert.Equal(Sha(second), (await OnDeviceAsync()).Install!.Sha256);

            // it is in the cache now: also the file of a release the channel has replaced since
            published = named = third;
            Assert.Equal(Sha(second), (await GetAsync()).Value?.Sha256);
            Assert.Equal(1, setups);

            // a release that comes out between the manifest and the file: the manifest is read once more
            var actor = new Actor((await test.AddUserAsync("admin", admin: true)).Id, true);
            await DownloadCache.ClearAsync(test.NewContext(), actor);
            Assert.Equal(Sha(third), (await GetAsync()).Value?.Sha256);

            // a file no manifest names is never kept or sent
            await DownloadCache.ClearAsync(test.NewContext(), actor);
            published = first;
            Assert.False((await GetAsync()).Ok);
            Assert.Equal(0, await test.NewContext().CacheFiles.CountAsync());

            // the background looks at our own apps more often than at all others
            await test.AddPackageAsync("another");
            await test.NewContext().Packages.ExecuteUpdateAsync(s => s.SetProperty(p => p.ResolvedDate, DateTime.UtcNow.AddHours(-1)));
            Assert.Equal([package.Id], await ReleaseService.DueAsync(test.NewContext()));
        }
        finally
        {
            Net.UseHandlerForTests(TestDatabase.Offline);
        }
    }

    [Theory]
    [InlineData("KommasKorrektus", "Kommas-Korrektus")]
    [InlineData("Energiesparplan", "Ener-gie-spar-plan")]
    [InlineData("LibreOffice", "LibreOffice")]
    [InlineData("Visual Studio Code", "Visual Studio Code")]
    public void ALongNameSaysWhereItMayBreak(string name, string expected) => Assert.Equal(expected, Ui.Soft(name).Replace('\u00AD', '-'));
}
