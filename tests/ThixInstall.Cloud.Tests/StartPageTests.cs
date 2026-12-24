using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using ThixInstall.Cloud.Business;
using ThixInstall.Cloud.Data;
using ThixInstall.Cloud.Pages;
using ThixInstall.Cloud.Web;
using ThixInstall.Shared;

namespace ThixInstall.Cloud.Tests;

/// <summary>The start page: the starter sets, the order of the shelves, the names of packages, the answer for the page script, and what an address may pick.</summary>
[Collection(TestWorld.Collection)] // the folder of the uploaded programs is one for the whole process
public sealed partial class StartPageTests
{
    private static PickerItem App(long id, string key, string category = "Werkzeuge", bool featured = false) => new(id, key, key, null, category, false, featured, null, false, null);

    /* ---- the starter sets ---- */

    [Theory]
    [InlineData(TargetOs.Windows)]
    [InlineData(TargetOs.MacOS)]
    public void EverySetIsMadeOfAppsOfTheSeededCatalog(TargetOs os)
    {
        Assert.All(StarterSets.KeysFor(os), key => Assert.Contains(key, SeedData.Keys));
        var sets = StarterSets.For(os, StarterSets.KeysFor(os).Select((key, index) => App(index + 1, key)));
        Assert.Equal(["Das Nötigste", "Büro", "Familie", "Kreativ", "Entwicklung"], sets.Select(s => s.Name));
        Assert.All(sets, set => Assert.InRange(set.Apps.Count, 5, 6));
        // no two boxes look the same: the first apps are the ones that look out
        Assert.Equal(sets.Count, sets.Select(s => s.Apps[0].Key).Distinct().Count());
    }

    [Fact]
    public void ASetHoldsOnlyWhatTheVisitorSeesAndNeedsTwoApps()
    {
        var sets = StarterSets.For(TargetOs.Windows, [App(1, "firefox"), App(2, "vlc"), App(3, "git"), App(4, "something-else")]);
        Assert.Equal(["essentials", "family"], sets.Select(s => s.Key));
        Assert.Equal([1L, 2L], sets[0].Apps.Select(a => a.Id));
        Assert.Empty(StarterSets.For(TargetOs.Windows, []));
    }

    [Fact]
    public void ScriptsNeverGetIntoASet()
        => Assert.Empty(StarterSets.For(TargetOs.Windows, [App(1, "firefox"), App(2, "vlc") with { IsScript = true }]));

    /* ---- the shelves, the tiles, the words ---- */

    [Fact]
    public void TheShelvesFillTheRowsAndLoseNothing()
    {
        var items = new[] { ("Browser", 4), ("Kommunikation", 6), ("Medien", 5), ("Bilder", 3), ("Eigenes", 1) }
            .SelectMany((c, at) => Enumerable.Range(0, c.Item2).Select(i => App((at * 100) + i + 1, $"{c.Item1}-{i}", c.Item1, featured: i == 2))).ToList();
        var shelves = IndexModel.Shelve(items);
        // four browsers and five media apps are one row of nine, six and three the next
        Assert.Equal(["Browser", "Medien", "Kommunikation", "Bilder", "Eigenes"], shelves.Select(s => s.Category));
        Assert.Equal(items.Select(i => i.Id).Order(), shelves.SelectMany(s => s.Items).Select(i => i.Id).Order());
        Assert.All(shelves.Where(s => s.Items.Count > 2), s => Assert.True(s.Items[0].IsFeatured));
        Assert.Equal(2, shelves[^1].Columns);
    }

    [Theory]
    [InlineData("vivaldi", null, "ti-stage--full ti-stage--vivaldi")]
    [InlineData("tomorrow", IconStyle.OwnPublisher, "ti-stage--full ti-stage--own")] // also an app this build does not know
    [InlineData("7zip", null, "ti-stage--wide")]
    [InlineData("firefox", "Mozilla", "ti-stage")]
    public void AnIconFillsItsTileInItsOwnWay(string key, string? publisher, string classes)
        => Assert.Contains($"class=\"{(classes == "ti-stage" ? classes : "ti-stage " + classes)}\"", Ui.Stage(App(1, key) with { HasIcon = true, Publisher = publisher }).ToString());

    /* ---- our own apps ---- */

    [Fact]
    public void TheCollectionsOfTheLauncherAreSetsOfTheMatAppsAVisitorSees()
    {
        PickerItem[] visible = [App(1, "matdo") with { IsMatApp = true }, App(2, "matnote") with { IsMatApp = true }, App(3, "thixpdf")];
        var sets = StarterSets.ForMatApps(
            [new MatCollection("a", "Papierlos", ["matnote", "gone", "matdo"]), new MatCollection("b", "Zu klein", ["matdo", "gone"]), new MatCollection("c", "Fremd", ["matdo", "thixpdf"])], visible);
        var set = Assert.Single(sets);
        Assert.Equal(("Papierlos", 2), (set.Name, set.Apps.Count));
        Assert.Equal([2L, 1L], set.Apps.Select(a => a.Id));
    }

    [Theory]
    [InlineData(0, 0, "ThixInstall")]
    [InlineData(1, 0, "1 App")]
    [InlineData(7, 0, "7 Apps")]
    [InlineData(0, 1, "1 Einstellung")]
    [InlineData(0, 2, "2 Einstellungen")]
    [InlineData(7, 1, "8 Apps und Einstellungen")]
    public void APackageWithoutANameSaysWhatIsInIt(int apps, int scripts, string name) => Assert.Equal(name, BundleService.AutomaticName(apps, scripts));

    [Theory]
    [InlineData("ThixInstall", true)]
    [InlineData("1 App", true)]
    [InlineData("6 Apps", true)]
    [InlineData("8 Apps und Einstellungen", true)]
    [InlineData("5 Apps und Skripte", true)] // an older cloud
    [InlineData("Büro-PC", false)]
    [InlineData("5 Apps für Oma", false)]
    [InlineData("Apps", false)]
    public void ANameNobodyGaveIsKnownAgain(string name, bool automatic) => Assert.Equal(automatic, BundleService.IsAutomaticName(name));

    [Fact]
    public void EveryAutomaticNameIsKnownAgain()
        => Assert.All(from apps in Enumerable.Range(0, 4) from scripts in Enumerable.Range(0, 4) select BundleService.AutomaticName(apps, scripts), name => Assert.True(BundleService.IsAutomaticName(name), name));

    [Fact]
    public void AnUnsignedMacProgramIsAllowedInTheSystemSettings()
        => Assert.Contains(Ui.Steps(TargetOs.MacOS), step => step.Contains("Datenschutz & Sicherheit › „Dennoch öffnen“", StringComparison.Ordinal));

    /* ---- the page over HTTP ---- */

    private static WebApplicationFactory<Program> Cloud(TestDatabase test) => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
    {
        b.UseEnvironment("Testing");
        b.UseSetting("ConnectionStrings:Default", test.ConnectionString);
        b.UseSetting("DataDirectory", Directory.CreateTempSubdirectory("thixinstall-test-").FullName);
    });

    private static HttpClient Browser(WebApplicationFactory<Program> app) => app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenField();

    [GeneratedRegex("<input[^>]*name=\"PackageIds\"[^>]*>")]
    private static partial Regex AppBoxes();

    private static async Task<string> GetAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    /// <summary>The ids the page arrives with.</summary>
    private static List<long> Picked(string html) => AppBoxes().Matches(html).Select(m => m.Value).Where(tag => tag.Contains("checked", StringComparison.Ordinal))
        .Select(tag => long.Parse(Regex.Match(tag, "value=\"(\\d+)\"").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).ToList();

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, bool json, string? token, params (string Name, string Value)[] fields)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent(fields.Select(f => KeyValuePair.Create(f.Name, f.Value))
                .Concat(token is null ? [] : [KeyValuePair.Create("__RequestVerificationToken", token)])),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(json ? "application/json" : "text/html"));
        return await client.SendAsync(request);
    }

    private static async Task SignInAsync(HttpClient client, string name, string password)
    {
        var token = TokenField().Match(await GetAsync(client, "/Account/Login")).Groups[1].Value;
        var response = await PostAsync(client, "/Account/Login", json: false, token, ("UserName", name), ("Password", password));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }

    private static string Id(long id) => id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    [DbFact]
    public async Task NobodyFillsTheDatabaseWithPackages()
    {
        await using var test = await TestDatabase.CreateAsync();
        await test.AddUserAsync("admin", admin: true);
        await using var app = Cloud(test);
        var client = Browser(app);
        var answers = new List<HttpStatusCode>();
        for (var i = 0; i < 31; i++)
        {
            answers.Add((await PostAsync(client, "/?os=windows", json: true, token: null)).StatusCode);
        }

        Assert.DoesNotContain(HttpStatusCode.TooManyRequests, answers.Take(30));
        Assert.Equal(HttpStatusCode.TooManyRequests, answers[^1]);
        // looking is never limited
        await GetAsync(client, "/?os=windows");
    }

    [DbFact]
    public async Task ThePageScriptGetsTheLinkAndTheDownloadsAndAPlainFormTheRedirect()
    {
        await using var test = await TestDatabase.CreateAsync();
        var admin = await test.AddUserAsync("admin", admin: true);
        var tool = await test.AddPackageAsync("own-tool", mac: InstallMethod.Homebrew);
        await using var app = Cloud(test);
        var client = Browser(app);
        var token = TokenField().Match(await GetAsync(client, "/?os=windows")).Groups[1].Value;

        // no program in this cloud: there is a package and a link, but no download is promised
        var none = await PostAsync(client, "/?os=windows", json: true, token, ("PackageIds", Id(tool.Id)));
        Assert.Equal(HttpStatusCode.OK, none.StatusCode);
        Assert.Equal("application/json", none.Content.Headers.ContentType!.MediaType);
        Assert.True(none.Headers.CacheControl!.NoStore);
        using (var answer = JsonDocument.Parse(await none.Content.ReadAsStringAsync()))
        {
            Assert.Empty(answer.RootElement.GetProperty("downloads").EnumerateArray());
            var made = answer.RootElement.GetProperty("token").GetString()!;
            Assert.Equal("http://localhost/b/" + made, answer.RootElement.GetProperty("link").GetString());
            var page = await GetAsync(client, "/b/" + made);
            Assert.Contains("Das Programm für Windows fehlt in dieser Cloud noch.", page);
            Assert.DoesNotContain("/download?platform=", page);
        }

        foreach (var platform in new[] { "win-x64", "osx-arm64", "osx-x64" })
        {
            using var upload = new MemoryStream(platform == "win-x64" ? "MZ a program"u8.ToArray() : "PK a program"u8.ToArray());
            Assert.True((await AgentService.UploadAsync(new Actor(admin.Id, true), platform, upload, upload.Length)).Ok);
        }

        foreach (var (os, labels) in new[] { ("windows", new[] { "Für Windows herunterladen" }), ("macos", ["Mac mit Apple-Chip", "Mac mit Intel-Chip"]) })
        {
            var response = await PostAsync(client, "/?os=" + os, json: true, token, ("PackageIds", Id(tool.Id)));
            using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var made = answer.RootElement.GetProperty("token").GetString()!;
            var downloads = answer.RootElement.GetProperty("downloads").EnumerateArray().ToList();
            Assert.Equal(labels, downloads.Select(d => d.GetProperty("label").GetString()));
            Assert.All(downloads, d => Assert.Equal($"/b/{made}/download?platform={d.GetProperty("platform").GetString()}", d.GetProperty("url").GetString()));
        }

        // without a script: the same post leads to the page of the package
        var plain = await PostAsync(client, "/?os=windows", json: false, token, ("PackageIds", Id(tool.Id)));
        Assert.Equal(HttpStatusCode.Redirect, plain.StatusCode);
        Assert.Matches("^/b/[0-9a-f]{32}$", plain.Headers.Location!.ToString());

        // nothing picked: the reason, as JSON or on the page
        var empty = await PostAsync(client, "/?os=windows", json: true, token);
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        using (var answer = JsonDocument.Parse(await empty.Content.ReadAsStringAsync()))
        {
            Assert.Equal("Das Paket ist noch leer.", answer.RootElement.GetProperty("error").GetString());
        }

        Assert.Contains("Das Paket ist noch leer.", await (await PostAsync(client, "/?os=windows", json: false, token)).Content.ReadAsStringAsync());

        // the anti-forgery check holds for both, and only a signed-in person gets ThixInstall alone
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(client, "/?os=windows", json: true, null, ("PackageIds", Id(tool.Id)))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(client, "/?os=windows&handler=AgentOnly", json: true, token)).StatusCode);
    }

    [DbFact]
    public async Task AnAddressPicksOnlyWhatThePersonMaySee()
    {
        await using var test = await TestDatabase.CreateAsync();
        var admin = await test.AddUserAsync("admin", admin: true, password: "admin-password");
        var open = await test.AddPackageAsync("open-tool", mac: InstallMethod.Homebrew);
        var hidden = await test.AddPackageAsync("hidden-tool", isPublic: false);
        var windows = await test.AddPackageAsync("windows-tool");
        await using var app = Cloud(test);
        var visitor = Browser(app);

        Assert.Empty(Picked(await GetAsync(visitor, "/?os=windows")));
        var html = await GetAsync(visitor, "/?os=windows&apps=open-tool,hidden-tool,WINDOWS-TOOL,no-such-app");
        Assert.Equal([open.Id, windows.Id], Picked(html).Order());
        Assert.DoesNotContain("hidden-tool", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("noindex", html);

        // the other system: what it has stays, the rest goes
        Assert.Equal([open.Id], Picked(await GetAsync(visitor, "/?os=macos&apps=open-tool,windows-tool")));

        // a package as a template: its system, its content - without the app a visitor must not see
        var made = await BundleService.CreateAsync(test.NewContext(), new Actor(admin.Id, true), new BundleRequest(TargetOs.Windows, [open.Id, hidden.Id], [], "Vorlage", false, null));
        Assert.True(made.Ok, made.Error);
        html = await GetAsync(visitor, "/?from=" + made.Value);
        Assert.Equal([open.Id], Picked(html));
        Assert.DoesNotContain("hidden-tool", html, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Picked(await GetAsync(visitor, "/?from=ffffffffffffffffffffffffffffffff")));
        Assert.Empty(Picked(await GetAsync(visitor, "/?from=nonsense")));

        // and what is not on the page cannot be posted either
        var token = TokenField().Match(await GetAsync(visitor, "/?os=windows")).Groups[1].Value;
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(visitor, "/?os=windows", json: true, token, ("PackageIds", Id(hidden.Id)))).StatusCode);

        var person = Browser(app);
        await SignInAsync(person, "admin", "admin-password");
        Assert.Equal([open.Id, hidden.Id], Picked(await GetAsync(person, "/?os=windows&apps=open-tool,hidden-tool")).Order());
        html = await GetAsync(person, "/?from=" + made.Value);
        Assert.Equal([open.Id, hidden.Id], Picked(html).Order());
        Assert.Contains("ThixInstall mitinstallieren", html);
        Assert.Contains("Nur ThixInstall herunterladen", html);
    }

    [DbFact]
    public async Task SettingsTravelToTheOtherSystemAndEnterSendsThePackage()
    {
        await using var test = await TestDatabase.CreateAsync();
        await test.AddUserAsync("admin", admin: true, password: "admin-password");
        await using var app = Cloud(test);
        var visitor = Browser(app);
        _ = await visitor.GetAsync("/health"); // the start seeds the scripts
        static List<string> Settings(string html) => Regex.Matches(html, "<label class=\"ti-opt\"[^>]*data-key=\"([^\"]+)\".*?</label>", RegexOptions.Singleline)
            .Where(m => m.Value.Contains("checked", StringComparison.Ordinal)).Select(m => m.Groups[1].Value).ToList();

        Assert.Empty(Settings(await GetAsync(visitor, "/?os=windows")));
        var html = await GetAsync(visitor, "/?os=windows&settings=win-show-extensions,win-dark-mode,no-such-setting");
        Assert.Equal(["win-dark-mode", "win-show-extensions"], Settings(html).Order());
        Assert.Contains("noindex", html);
        Assert.Contains("2 Einstellungen", html); // also said without a script
        // the same setting of the other system; the one that is only there for Windows goes
        Assert.Equal(["mac-show-extensions"], Settings(await GetAsync(visitor, "/?os=macos&settings=win-show-extensions,win-dark-mode")));

        // Enter in a field takes the first submit button of the form: never "Nur ThixInstall herunterladen"
        var person = Browser(app);
        await SignInAsync(person, "admin", "admin-password");
        html = await GetAsync(person, "/?os=windows");
        var form = html[html.IndexOf("id=\"start-form\"", StringComparison.Ordinal)..];
        Assert.Contains("handler=AgentOnly", form);
        Assert.DoesNotContain("formaction", Regex.Match(form, "<button[^>]*type=\"submit\"[^>]*>").Value);
    }

    [DbFact]
    public async Task OldTextsOfTheSeededScriptsChangeUnlessSomebodyWroteThem()
    {
        await using var test = await TestDatabase.CreateAsync();
        await SeedData.EnsureAsync(test.NewContext());
        var before = await test.NewContext().Scripts.ToDictionaryAsync(s => s.Key, s => s.Description);
        await test.NewContext().Scripts.Where(s => s.Key == "win-high-performance").ExecuteUpdateAsync(s => s.SetProperty(x => x.Description, "Aktiviert den Energiesparplan Höchstleistung.").SetProperty(x => x.Name, "Energiesparplan „Höchstleistung“"));
        await test.NewContext().Scripts.Where(s => s.Key == "win-update-scan").ExecuteUpdateAsync(s => s.SetProperty(x => x.Description, "Von uns geschrieben."));
        await test.NewContext().Packages.Where(p => p.Key == "git").ExecuteUpdateAsync(p => p.SetProperty(x => x.DetectDisplayName, "Git"));
        await test.NewContext().Packages.Where(p => p.Key == "slack").ExecuteUpdateAsync(p => p.SetProperty(x => x.DetectDisplayName, "Von uns"));
        await SeedData.EnsureAsync(test.NewContext());
        var after = await test.NewContext().Scripts.ToDictionaryAsync(s => s.Key, s => s.Description);
        Assert.Equal(before["win-high-performance"], after["win-high-performance"]);
        Assert.NotEqual("Aktiviert den Energiesparplan Höchstleistung.", after["win-high-performance"]);
        Assert.Equal("Höchstleistung", (await test.NewContext().Scripts.SingleAsync(s => s.Key == "win-high-performance")).Name);
        Assert.Equal("Von uns geschrieben.", after["win-update-scan"]);
        // "Git" would also be "GitHub CLI"
        Assert.Equal("^Git( version .*)?$", (await test.NewContext().Packages.SingleAsync(p => p.Key == "git")).DetectDisplayName);
        Assert.Equal("Von uns", (await test.NewContext().Packages.SingleAsync(p => p.Key == "slack")).DetectDisplayName);
    }

    [DbFact]
    public async Task TheOptionsOfAThixAppTravelFromThePageIntoThePackageAndBackIntoATemplate()
    {
        await using var test = await TestDatabase.CreateAsync();
        await test.AddUserAsync("admin", admin: true);
        // with every question a setup can ask
        var fred = await test.AddMatAppAsync("thixfred", 0, installer: new InstallerConfig
        {
            DesktopShortcut = new InstallerSwitch { Default = true }, Autostart = new InstallerSwitch { Default = true }, AutomaticUpdates = new InstallerSwitch { Default = true },
            FileTypes = [new InstallerFileType { Extension = ".md", Name = "Markdown", Default = true }, new InstallerFileType { Extension = ".txt", Name = "Text" }],
        });
        await using var app = Cloud(test);
        var client = Browser(app);

        var html = await GetAsync(client, "/?os=windows");
        Assert.Contains("data-thix-options=\"thixfred\"", html);
        var token = TokenField().Match(html).Groups[1].Value;
        var prefix = $"Options[{Id(fred.Id)}].";
        var response = await PostAsync(client, "/?os=windows", json: true, token, ("PackageIds", Id(fred.Id)), (prefix + "DesktopShortcut", "false"),
            (prefix + "Autostart", "false"), (prefix + "AutomaticUpdates", "true"), (prefix + "FileTypes", ""), (prefix + "FileTypes", ".txt"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var made = answer.RootElement.GetProperty("token").GetString()!;

        var template = await BundleService.TemplateAsync(test.NewContext(), made);
        Assert.Equal([fred.Id], template!.PackageIds);
        Assert.True(template.Choices[fred.Id].SameAs(new InstallChoices(false, false, true, [".txt"])));

        // the page of a package names a choice somebody made, not the defaults of the app
        Assert.Contains("ohne Autostart", await GetAsync(client, "/b/" + made));
        var untouched = await PostAsync(client, "/?os=windows", json: true, token, ("PackageIds", Id(fred.Id)), (prefix + "DesktopShortcut", "true"),
            (prefix + "Autostart", "true"), (prefix + "AutomaticUpdates", "true"), (prefix + "FileTypes", ""), (prefix + "FileTypes", ".md"));
        using var second = JsonDocument.Parse(await untouched.Content.ReadAsStringAsync());
        Assert.DoesNotContain("Autostart", await GetAsync(client, "/b/" + second.RootElement.GetProperty("token").GetString()));

        // the template shows the same answers again
        html = await GetAsync(client, "/?from=" + made);
        Assert.Equal([fred.Id], Picked(html));
        bool On(string type) => Regex.Match(html, $"<input[^>]*value=\"{Regex.Escape(type)}\"[^>]*>").Value.Contains("checked", StringComparison.Ordinal);
        Assert.False(On(".md"));
        Assert.True(On(".txt"));
        Assert.DoesNotContain("checked", Regex.Match(html, $"<input[^>]*id=\"opt-{fred.Id}-shortcut\"[^>]*>").Value);
        Assert.Contains("checked", Regex.Match(html, $"<input[^>]*id=\"opt-{fred.Id}-updates\"[^>]*>").Value);
    }

    /// <summary>The Mat apps of the page in its order: key and what the server says about it ("launcher", "app").</summary>
    private static List<(string Key, string Mark)> MatApps(string html)
    {
        var start = html.IndexOf("id=\"mat-apps\"", StringComparison.Ordinal);
        return start < 0 ? [] : Regex.Matches(html[start..html.IndexOf("</section>", start, StringComparison.Ordinal)], "<label class=\"ti-app\"[^>]*data-key=\"([^\"]+)\"[^>]*>")
            .Select(m => (m.Groups[1].Value, Regex.Match(m.Value, "data-mat=\"([^\"]*)\"").Groups[1].Value)).ToList();
    }

    [DbFact]
    public async Task OurOwnAppsStandFirstInTheOrderOfTheLauncherWithItsCollections()
    {
        await using var test = await TestDatabase.CreateAsync();
        await test.AddUserAsync("admin", admin: true, password: "admin-password");
        await test.AddMatAppAsync("thixzip", 1, onMac: false);
        await test.AddMatAppAsync("matdo", 2, installer: new InstallerConfig { Autostart = new InstallerSwitch() });
        await test.AddMatAppAsync("matlauncher", 0);
        await test.AddMatAppAsync("secret", 3, isPublic: false);
        await using (var db = test.NewContext())
        {
            // an administrator moved one into another category: it is still one of ours; a foreign app in our category stands there without the mark
            await db.Packages.Where(p => p.Key == "matdo").ExecuteUpdateAsync(s => s.SetProperty(p => p.Category, "Büro"));
            var foreign = await test.AddPackageAsync("foreign");
            await db.Packages.Where(p => p.Id == foreign.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.Category, MatAppCatalog.Category).SetProperty(p => p.SortOrder, 9));
            await SettingService.SetAsync(db, MatAppCatalog.CollectionsKey, JsonSerializer.Serialize(new[] { new MatCollection("a", "Papierlos", ["matdo", "thixzip"]) }));
        }

        await using var app = Cloud(test);
        var visitor = Browser(app);
        var html = await GetAsync(visitor, "/?os=windows");
        Assert.Equal([("matlauncher", "launcher"), ("thixzip", "app"), ("matdo", "app"), ("foreign", "")], MatApps(html));
        Assert.Contains("Alle 4 zeigen", html);
        Assert.Contains("aria-label=\"Papierlos: MATDO, THIXZIP\"", html);
        Assert.True(html.IndexOf("id=\"start-sets\"", StringComparison.Ordinal) < html.IndexOf("id=\"mat-apps\"", StringComparison.Ordinal));
        Assert.True(html.IndexOf("id=\"mat-apps\"", StringComparison.Ordinal) < html.IndexOf("aria-label=\"Browser\"", StringComparison.Ordinal));
        Assert.DoesNotContain("aria-label=\"Büro\"", html);

        // the other system: what is there for it, and no set of one app
        html = await GetAsync(visitor, "/?os=macos");
        Assert.Equal(["matlauncher", "matdo"], MatApps(html).Select(a => a.Key));
        Assert.DoesNotContain("Papierlos", html);

        // signed in too
        var person = Browser(app);
        await SignInAsync(person, "admin", "admin-password");
        Assert.Equal(["matlauncher", "thixzip", "matdo", "secret", "foreign"], MatApps(await GetAsync(person, "/?os=windows")).Select(a => a.Key));
    }

    [DbFact]
    public async Task TheLauncherComesAlongOnThePageOnlyNeverInThePost()
    {
        await using var test = await TestDatabase.CreateAsync();
        await test.AddUserAsync("admin", admin: true);
        var launcher = await test.AddMatAppAsync("matlauncher", 0);
        var todo = await test.AddMatAppAsync("matdo", 1);
        await using var app = Cloud(test);
        var client = Browser(app);
        const string Along = "data-companion=\"auto\"";

        var html = await GetAsync(client, "/?os=windows&apps=matdo");
        Assert.Equal([launcher.Id, todo.Id], Picked(html).Order());
        Assert.Contains(Along, html);
        Assert.Matches("<p class=\"ti-along\" id=\"pack-along\">MATLAUNCHER hält deine Mat-Apps aktuell.</p>", html);
        Assert.Equal(2, Picked(await GetAsync(client, "/?os=macos&apps=matdo")).Count);

        // named in the address it was picked by hand; without a Mat app nothing comes; taken out before, it stays out
        html = await GetAsync(client, "/?os=windows&apps=matdo,matlauncher");
        Assert.Equal(2, Picked(html).Count);
        Assert.DoesNotContain(Along, html);
        Assert.Single(Picked(await GetAsync(client, "/?os=windows&apps=firefox")));
        html = await GetAsync(client, "/?os=windows&apps=matdo&without=matlauncher");
        Assert.Equal([todo.Id], Picked(html));
        Assert.Contains("data-without=\"matlauncher\"", html);
        Assert.Contains("noindex", html);

        // the post makes exactly what was ticked, and the template shows exactly that
        var token = TokenField().Match(html).Groups[1].Value;
        var response = await PostAsync(client, "/?os=windows", json: true, token, ("PackageIds", Id(todo.Id)));
        using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var made = answer.RootElement.GetProperty("token").GetString()!;
        Assert.Equal([todo.Id], (await BundleService.TemplateAsync(test.NewContext(), made))!.PackageIds);
        html = await GetAsync(client, "/?from=" + made);
        Assert.Equal([todo.Id], Picked(html));
        Assert.DoesNotContain(Along, html);

        // no launcher in this cloud: nothing comes, nothing breaks
        await test.NewContext().Packages.Where(p => p.Id == launcher.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsPublic, false));
        html = await GetAsync(client, "/?os=windows&apps=matdo");
        Assert.Equal([todo.Id], Picked(html));
        Assert.DoesNotContain("pack-along", html);
        Assert.DoesNotContain("data-mat=\"launcher\"", html);
    }
}
