using System.Net;
using Microsoft.EntityFrameworkCore;
using ThixInstall.Cloud.Business;
using ThixInstall.Cloud.Data;
using ThixInstall.Shared;

namespace ThixInstall.Cloud.Tests;

/// <summary>The sharp icons of the library: the addresses, and the one exchange of the small icons an older cloud fetched from the homepages.</summary>
[Collection(TestWorld.Collection)]
public sealed class IconTests
{
    private static readonly byte[] Sharp = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1];
    private static readonly byte[] Small = [0, 0, 1, 0, 1, 0, 16, 16, 2];
    private static readonly byte[] Uploaded = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 3];

    [Theory]
    [InlineData("firefox", "Firefox", "/homarr-labs/dashboard-icons/png/firefox.png")]
    [InlineData("chrome", "Google Chrome", "/homarr-labs/dashboard-icons/png/google-chrome.png")]
    [InlineData("vlc", "VLC media player", "/icons/vlc.png")]
    [InlineData("the-unarchiver", "The Unarchiver", "/images/unarchiver.png")]
    [InlineData("immich", "Immich Server", "/png/immich-server.png")]
    public void TheLibraryKnowsWhereTheIconOfAnAppIs(string key, string name, string end)
        => Assert.EndsWith(end, IconLibrary.UrlFor(key, name), StringComparison.Ordinal);

    [Fact]
    public void EverySeededAppHasAPngAddress()
        => Assert.All(SeedData.Keys, key => Assert.EndsWith(".png", IconLibrary.UrlFor(key, key), StringComparison.Ordinal));

    [DbFact]
    public async Task TheSeededAppsChangeToTheSharpIconsOnceAndAnUploadedIconStays()
    {
        await using var test = await TestDatabase.CreateAsync();
        var admin = await test.AddUserAsync("admin", admin: true);
        var firefox = await test.AddPackageAsync("firefox");
        var brave = await test.AddPackageAsync("brave");
        var own = await test.AddPackageAsync("own-tool");
        foreach (var package in new[] { firefox, brave, own })
        {
            test.Db.PackageIcons.Add(new PackageIcon { PackageId = package.Id, Data = Small, ContentType = "image/x-icon" });
        }

        await test.Db.SaveChangesAsync();
        // a person uploaded the one of Brave: the row carries their id
        await test.Db.PackageIcons.Where(i => i.PackageId == brave.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.Data, Uploaded).SetProperty(i => i.UpdateUserId, admin.Id));

        try
        {
            Net.UseHandlerForTests(TestDatabase.Offline);
            Assert.Equal(0, await IconFetcher.RefreshSeededAsync(test.NewContext(), CancellationToken.None));

            // the library answers now: the offline attempt did not count
            Net.UseHandlerForTests(new FakeWorld(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Sharp) }));
            Assert.Equal(1, await IconFetcher.RefreshSeededAsync(test.NewContext(), CancellationToken.None));
            Assert.Equal(0, await IconFetcher.RefreshSeededAsync(test.NewContext(), CancellationToken.None));
        }
        finally
        {
            Net.UseHandlerForTests(TestDatabase.Offline);
        }

        var icons = await test.NewContext().PackageIcons.ToDictionaryAsync(i => i.PackageId, i => i.Data);
        Assert.Equal(Sharp, icons[firefox.Id]);
        Assert.Equal(Uploaded, icons[brave.Id]);
        Assert.Equal(Small, icons[own.Id]);
    }
}
