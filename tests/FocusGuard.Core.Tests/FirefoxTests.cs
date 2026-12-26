using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace FocusGuard.Core.Tests;

public class FirefoxTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    private static LimiterConfig Config(params Rule[] rules) => new() { Enabled = true, WebsitesOn = true, SiteDefaultGroup = Group.Blocked, Rules = rules.ToList(), SafeSearchOn = false };
    private static Rule Site(string domain, Group group) => new() { Id = domain, Name = domain, Kind = RuleKind.Site, Domains = new() { domain }, Group = group };
    private static bool Allows(LimiterConfig config, string page, LimiterState? state = null) => FirefoxRules.Allows(new RuleEngine(config, state ?? new(), TimeZoneInfo.Utc), config, page, Now);

    [Fact]
    public void GoesByTheSameRulesAsTheOtherBrowsers()
    {
        var config = Config(Site("school.org", Group.Always), Site("bad.org", Group.Blocked));
        Assert.True(Allows(config, "www.school.org/homework"));
        Assert.False(Allows(config, "bad.org"));
        Assert.False(Allows(config, "other.org"));
        Assert.True(Allows(config with { SiteDefaultGroup = Group.Always }, "other.org"));
        Assert.True(Allows(config with { WebsitesOn = false }, "bad.org"));
        Assert.True(Allows(config with { Enabled = false }, "bad.org"));
    }

    [Fact]
    public void AnUnlockWorksStraightAway()
    {
        var state = new LimiterState { Overrides = new() { new Override { Kind = OverrideKind.UnlockItem, RuleId = "site:other.org", Until = Now.AddMinutes(10) } } };
        Assert.True(Allows(Config(), "other.org", state));
    }

    [Fact]
    public void SearchEnginesAtAddressesWithoutSafeResultsAreBlockedWithSafeSearch()
    {
        var config = Config() with { SiteDefaultGroup = Group.Always };
        Assert.True(Allows(config, "lite.duckduckgo.com"));
        Assert.False(Allows(config with { SafeSearchOn = true }, "lite.duckduckgo.com"));
        Assert.False(Allows(config with { SafeSearchOn = true }, "ecosia.org/search"));
        Assert.True(Allows(config with { SafeSearchOn = true }, "duckduckgo.com"));
    }

    [Theory]
    [InlineData("https://www.google.co.uk/search?q=cats", "https://www.google.co.uk/search?q=cats&safe=active&ssui=on")]
    [InlineData("https://www.google.com/search?safe=off&q=cats#top", "https://www.google.com/search?q=cats&safe=active&ssui=on#top")]
    [InlineData("https://www.google.com/search?q=cats&safe=active&ssui=on&safe=off", "https://www.google.com/search?q=cats&safe=active&ssui=on")]
    [InlineData("https://www.google.com/search?q=cats&safe=active&ssui=on", null)]
    [InlineData("https://www.google.com/", "https://www.google.com/?safe=active&ssui=on")]
    [InlineData("https://www.google.com/maps?q=cats", null)]
    [InlineData("https://docs.google.com/document/d/1", null)]
    [InlineData("https://www.bing.com/images/search?q=cats", "https://www.bing.com/images/search?q=cats&adlt=strict")]
    [InlineData("https://duckduckgo.com/?q=cats&kp=-2", "https://duckduckgo.com/?q=cats&kp=1")]
    [InlineData("https://example.com/search?q=cats", null)]
    public void SearchesGetSafeResults(string address, string? instead)
    {
        Assert.Equal(instead, FirefoxRules.SearchInstead(address, safeSearch: true, withoutAi: false));
        if (instead is not null) Assert.Null(FirefoxRules.SearchInstead(instead, true, false)); // Or Firefox would go round in circles.
        Assert.Null(FirefoxRules.SearchInstead(address, false, false));
    }

    [Theory]
    [InlineData("https://www.google.com/search?q=cats", "https://www.google.com/search?q=cats&udm=14")]
    [InlineData("https://www.google.com/search?q=cats&udm=50", "https://www.google.com/search?q=cats&udm=14")]
    [InlineData("https://www.google.com/search?q=cats&udm=2", null)]
    [InlineData("https://www.google.com/search?q=cats&tbm=nws", null)]
    public void GoogleWithoutAiAnswers(string address, string? instead) => Assert.Equal(instead, FirefoxRules.SearchInstead(address, false, true));

    // ---------- Between the extension and the service ----------

    private static FirefoxLink Link(Func<IpcRequest, IpcResponse> service, List<IpcRequest>? asked = null) => new(r => { asked?.Add(r); return Task.FromResult(service(r)); });

    [Fact]
    public async Task OnlyThePageGoesToTheService()
    {
        var asked = new List<IpcRequest>();
        var link = Link(r => new() { Ok = true, FirefoxSearch = new(false, false), Verdicts = new() { new(r.Sites![0], true, false) } }, asked);
        var answer = await link.AnswerAsync(new() { Id = 7, Check = "https://www.school.org/work?name=Sam&token=secret#part" });
        Assert.Equal((7, true, null), (answer!.Id, answer.Allow, answer.To));
        Assert.DoesNotContain("secret", Ipc.Serialize(asked.Single()));
        Assert.Equal("school.org/work", asked.Single().Sites!.Single().Replace("www.", ""));
    }

    [Fact]
    public async Task BlocksWhatTheServiceBlocksAndEndsWithoutIt()
    {
        var blocked = await Link(r => new() { Ok = true, Verdicts = new() { new(r.Sites![0], false, true) } }).AnswerAsync(new() { Check = "https://other.org/" });
        Assert.False(blocked!.Allow);
        Assert.False((await Link(_ => new() { Ok = true, Verdicts = new() }).AnswerAsync(new() { Check = "https://other.org/" }))!.Allow);
        Assert.Null(await Link(_ => IpcResponse.Fail("gone")).AnswerAsync(new() { Check = "https://other.org/" }));
        Assert.True((await Link(_ => new() { Ok = true }).AnswerAsync(new() { Check = "https://other.org/" }))!.Allow); // Somebody the rules aren't for.
    }

    [Fact]
    public async Task PagesWithNoWebsiteAreAskedAboutToo()
    {
        var asked = new List<IpcRequest>();
        var link = Link(_ => new() { Ok = true, Verdicts = new() }, asked);
        Assert.False((await link.AnswerAsync(new() { Check = "http://printer/" }))!.Allow);
        Assert.False((await link.AnswerAsync(new() { Check = "data:text/html,<h1>Game</h1>" }))!.Allow);
        Assert.All(asked, r => Assert.Equal(SiteNames.LocalPages, r.Sites!.Single()));
        Assert.True((await link.AnswerAsync(new() { Check = "file:///C:/homework.pdf" }))!.Allow);
    }

    [Fact]
    public async Task TabsAreSortedAndTheirAnswersComeBackAsAddresses()
    {
        var asked = new List<IpcRequest>();
        var link = Link(_ => new() { Ok = true, FirefoxSearch = new(true, false), Verdicts = new() { new("game.org/play", false, true), new("school.org", true, false), new("soon.org", false, false) } }, asked);
        var answer = await link.AnswerAsync(new() { Tabs = new() { new("https://game.org/play?level=2", true), new("https://school.org/", false), new("https://soon.org/", true), new("about:blank", true), new("moz-extension://5f2c/x.html", false) } });
        Assert.Equal(new[] { "https://game.org/play?level=2" }, answer!.Close);
        Assert.Equal(new[] { "https://school.org/" }, answer.Open);
        Assert.True(answer.SafeSearch);
        Assert.Equal(new[] { "game.org/play", "soon.org" }, asked.Single().Sites);
        Assert.Equal(new[] { "school.org", "extension-pages.local" }, asked.Single().BackgroundSites);
    }

    [Fact]
    public async Task SpeaksFirefoxsWayOfSendingMessages()
    {
        var from = new MemoryStream();
        foreach (var text in new[] { """{"id":1,"check":"https://school.org/"}""", """{"id":2,"tabs":[{"url":"https://school.org/","showing":true}]}""" })
        {
            var length = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(length, Encoding.UTF8.GetByteCount(text));
            from.Write(length);
            from.Write(Encoding.UTF8.GetBytes(text));
        }
        from.Position = 0;
        var to = new MemoryStream();
        await Link(r => new() { Ok = true, Verdicts = new() { new(r.Sites![0], true, false) } }).RunAsync(from, to);
        var said = to.ToArray();
        var size = BinaryPrimitives.ReadInt32LittleEndian(said);
        using var first = JsonDocument.Parse(said.AsMemory(4, size));
        Assert.Equal((1, true), (first.RootElement.GetProperty("id").GetInt32(), first.RootElement.GetProperty("allow").GetBoolean()));
        using var second = JsonDocument.Parse(said.AsMemory(8 + size));
        Assert.Equal("https://school.org/", second.RootElement.GetProperty("open")[0].GetString());
    }

    [Fact]
    public async Task EndsWhenTheServiceIsGoneEvenWhileFirefoxIsQuiet()
    {
        using var server = new System.IO.Pipes.AnonymousPipeServerStream();
        using var client = new System.IO.Pipes.AnonymousPipeClientStream(server.GetClientHandleAsString());
        var running = Link(_ => IpcResponse.Fail("gone")).RunAsync(client, new MemoryStream());
        var text = """{"id":1,"check":"https://school.org/"}"""u8.ToArray();
        server.Write(BitConverter.GetBytes(text.Length));
        server.Write(text);
        await running.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void KnowsWhenFirefoxStartedIt()
    {
        Assert.True(FirefoxLink.IsStart(new[] { @"C:\Program Files\FocusGuard\firefox-link.json", "websites@focusguard.uk" }));
        Assert.False(FirefoxLink.IsStart(new[] { @"C:\Program Files\FocusGuard\firefox-link.json", "other@example.com" }));
        Assert.False(FirefoxLink.IsStart(new[] { "--role", "enforcer" }));
    }

    // ---------- Pages and the watch ----------

    [Fact]
    public void PagesCountInTheirOwnSessionWhileTheyAreNew()
    {
        var pages = new FirefoxPages();
        Assert.Empty(pages.Report(10, 1, new() { "game.org" }, new() { "school.org" }, new(), 1000));
        pages.Report(20, 2, new() { "other.org" }, new(), new(), 1000);
        Assert.Equal(new[] { "game.org" }, pages.In(1, 2000).Showing);
        Assert.Equal(new[] { "school.org" }, pages.In(1, 2000).Background);
        Assert.Empty(pages.In(1, 9000).Showing);
        pages.Decided(1, new[] { new SiteVerdict("game.org", false, true), new SiteVerdict("chrome.org", true, false) }, 2000);
        Assert.Equal(new[] { "game.org" }, pages.Report(10, 1, new() { "game.org" }, new(), new(), 2500).Select(v => v.Page));
        Assert.Empty(pages.Report(20, 2, new() { "game.org" }, new(), new(), 2500));
        Assert.Empty(pages.Report(10, 1, new() { "game.org" }, new(), new(), 60_000));
    }

    private static List<int> Look(FirefoxWatch watch, long tick, long? heard) => watch.Look(new[] { (10, (DateTime?)DateTime.UnixEpoch, heard) }, tick);

    [Fact]
    public void AFirefoxWithoutTheExtensionIsClosedAfterHalfAMinute()
    {
        var watch = new FirefoxWatch();
        for (var s = 0; s < 30; s++) Assert.Empty(Look(watch, s * 1000, null));
        Assert.Equal(new[] { 10 }, Look(watch, 30_000, null));
    }

    [Fact]
    public void OneThatAnswersStaysOpenAlsoAfterSleep()
    {
        var watch = new FirefoxWatch();
        for (var s = 0; s < 60; s++) Assert.Empty(Look(watch, s * 1000, s * 1000 - 1500));
        for (var s = 0; s < 5; s++) Assert.Empty(Look(watch, 9_000_000 + s * 1000, 58_500)); // The PC was asleep for hours.
        Assert.Empty(Look(watch, 9_006_000, 9_005_000));
        // The extension is stopped later on.
        for (var s = 0; s < 39; s++) Assert.Empty(Look(watch, 9_006_000 + s * 1000, 9_005_000));
        Assert.Equal(new[] { 10 }, Look(watch, 9_047_000, 9_005_000));
    }

    [Fact]
    public void FindsTheFirefoxAPageBelongsTo()
    {
        var parents = new Dictionary<int, int> { [30] = 20, [20] = 10, [10] = 5, [5] = 1 };
        Assert.Equal(10, FirefoxWatch.RootOf(30, parents, id => id is 10 or 20 or 30));
        Assert.Equal(10, FirefoxWatch.RootOf(10, parents, id => id is 10 or 20 or 30));
        Assert.True(FirefoxWatch.IsNotABrowser(new[] { "firefox.exe", "-contentproc", "-x" }));
        Assert.True(FirefoxWatch.IsNotABrowser(new[] { "firefox.exe", "--backgroundtask", "update" }));
        Assert.False(FirefoxWatch.IsNotABrowser(new[] { "firefox.exe", "https://backgroundtask.org" }));
    }

    // ---------- What comes with the program ----------

    private static string Root()
    {
        var folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "FocusGuard.sln"))) folder = Path.GetDirectoryName(folder.TrimEnd(Path.DirectorySeparatorChar))!;
        return folder;
    }

    [Fact]
    public void TheExtensionAndTheProgramUseTheSameNames()
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root(), "extension", "firefox", "manifest.json")));
        Assert.Equal(FirefoxRules.ExtensionId, manifest.RootElement.GetProperty("browser_specific_settings").GetProperty("gecko").GetProperty("id").GetString());
        using var link = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root(), "src", "FocusGuard.Service", FirefoxRules.LinkFile)));
        Assert.Equal(FirefoxRules.LinkName, link.RootElement.GetProperty("name").GetString());
        Assert.Equal(FirefoxRules.ExtensionId, link.RootElement.GetProperty("allowed_extensions")[0].GetString());
        Assert.Contains($"'{FirefoxRules.LinkName}'", File.ReadAllText(Path.Combine(Root(), "extension", "firefox", "background.js")));
    }

    [Fact]
    public void AnExtensionThatIsNotSignedDoesNotCount()
    {
        var file = Path.GetTempFileName();
        try
        {
            Assert.False(FirefoxRules.IsSigned(file));
            File.Delete(file);
            using (var zip = System.IO.Compression.ZipFile.Open(file, System.IO.Compression.ZipArchiveMode.Create)) zip.CreateEntry("manifest.json");
            Assert.False(FirefoxRules.IsSigned(file));
            using (var zip = System.IO.Compression.ZipFile.Open(file, System.IO.Compression.ZipArchiveMode.Update)) zip.CreateEntry("META-INF/mozilla.rsa");
            Assert.True(FirefoxRules.IsSigned(file));
        }
        finally { File.Delete(file); }
        Assert.False(FirefoxRules.IsSigned(file));
    }
}
