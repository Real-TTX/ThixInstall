using System.Net;
using Microsoft.EntityFrameworkCore;
using ThixInstall.Cloud.Business;
using ThixInstall.Cloud.Data;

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
}
