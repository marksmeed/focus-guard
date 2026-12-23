using System.Text;

namespace FocusGuard.Core.Tests;

public class AiSiteTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    /// <summary>The starter list, website rules on, and websites and apps on no list blocked or allowed.</summary>
    private static LimiterConfig Config(Group sites, Group? apps = null) => SiteRules.Ensure(DefaultConfig.AddKnownFolders(AppGroups.Ensure(new LimiterConfig()))) with
    {
        Enabled = true, WebsitesOn = true, SiteDefaultGroup = sites, DefaultGroup = apps ?? sites,
    };

    private static LimiterState In(OverrideKind mode) => new() { Overrides = new() { new Override { Kind = mode, Until = Noon.AddHours(1) } } };
    private static readonly LimiterState Homework = In(OverrideKind.HomeworkMode);

    private static bool Allowed(LimiterConfig config, string address, LimiterState? state = null) =>
        new RuleEngine(config, state ?? new(), TimeZoneInfo.Utc).EvaluateSite(SiteNames.PageFromAddress(address)!, Noon).Allowed;

    private static SitePolicy Policy(LimiterConfig config, LimiterState? state = null) => SitePolicy.Build(config, state ?? new(), Noon, TimeZoneInfo.Utc);

    private static LimiterConfig SetAi(LimiterConfig config, Group group, string? groupId = null) => SiteRules.Set(config, "group:ai", group, groupId);

    [Theory]
    [InlineData("https://www.google.com/search?q=volcanoes&udm=50&hl=en", "google.com/ai")]
    [InlineData("google.co.uk/search?udm=50&q=volcanoes", "google.com/ai")]
    [InlineData("google.fr/search?q=a&udm=50#top", "google.com/ai")]
    [InlineData("https://www.google.com/ai", "google.com/ai")]
    [InlineData("google.com/search?q=udm%3D50", "google.com/search")]
    [InlineData("google.com/search?q=volcanoes&udm=2", "google.com/search")]
    [InlineData("google.com/search?q=volcanoes#udm=50", "google.com/search")]
    [InlineData("google.com/search?q=volcanoes&udm=500", "google.com/search")]
    [InlineData("google.com/webhp?udm=50", "google.com/ai")]
    [InlineData("images.google.com/search?q=a&udm=50", "google.com/ai")]
    [InlineData("duckduckgo.com/?q=a&ia=chat", "duck.ai")]
    [InlineData("duckduckgo.com/?q=a&ia=web", "duckduckgo.com")]
    [InlineData("google.example.com/search?udm=50", "google.example.com/search")]
    [InlineData("google.com/airports", "google.com/airports")]
    [InlineData("example.com/search?udm=50", "example.com/search")]
    [InlineData("classroom.google.com/ai", "classroom.google.com/ai")]
    public void GoogleAiModeIsAPageOfItsOwn(string address, string page) => Assert.Equal(page, SiteNames.PageFromAddress(address));

    [Fact]
    public void SearchWordsAreStillReadInAiMode() =>
        Assert.Equal(new SiteSearch("google.com/ai", "why is the sky blue"), SearchWords.FromAddress("google.com/search?q=why+is+the+sky+blue&udm=50"));

    [Theory]
    [InlineData(Group.Always, true)]
    [InlineData(Group.Blocked, false)]
    public void NothingIsOpenedByItselfAndHomeworkModeIsWithoutThem(Group unlisted, bool atOtherTimes)
    {
        var config = Config(unlisted);
        foreach (var address in new[] { "chatgpt.com", "claude.ai/new", "gemini.google.com/app", "copilot.microsoft.com", "google.com/search?q=a&udm=50", "bing.com/chat?q=a" })
        {
            Assert.Equal(atOtherTimes, Allowed(config, address));
            Assert.False(Allowed(config, address, Homework));
            Assert.True(Allowed(config, address, In(OverrideKind.FreeTime)));
        }
        foreach (var address in new[] { "google.com/search?q=a", "docs.google.com/document", "classroom.google.com", "microsoft.com", "bing.com/search?q=a", "wikipedia.org" })
        {
            Assert.True(Allowed(config, address));
            Assert.True(Allowed(config, address, Homework));
        }
    }

    [Fact]
    public void AParentCanAllowThemForHomework()
    {
        var config = HomeworkRules.SetSite(Config(Group.Always), "group:ai", true);
        Assert.True(Allowed(config, "gemini.google.com", Homework));
        Assert.False(Policy(config, Homework).AiOff);
        Assert.Contains(HomeworkItem.From(new StatusInfo { SiteLists = SiteListGroups.Summarise(config, null), Groups = config.Groups }), i => i.Id == "group:ai" && i.Works);
    }

    [Fact]
    public void AllowingThemAtOtherTimesKeepsHomeworkModeWithoutThem()
    {
        var config = SetAi(Config(Group.Blocked), Group.Always);
        Assert.True(Allowed(config, "chatgpt.com"));
        Assert.False(Allowed(config, "chatgpt.com", Homework));
        config = SetAi(HomeworkRules.SetSite(config, "group:ai", true), Group.Scheduled, "games");
        Assert.True(Allowed(config, "chatgpt.com", Homework));
        Assert.False(Allowed(config, "chatgpt.com")); // Games start in the afternoon.
    }

    [Fact]
    public void AParentsRuleForOneHelperWins()
    {
        var config = SiteRules.Set(SetAi(Config(Group.Blocked), Group.Blocked), "chat.openai.com", Group.Always);
        Assert.Equal("ChatGPT", config.Rules[0].Name);
        Assert.True(Allowed(config, "chatgpt.com", Homework));
        Assert.True(Allowed(config, "chat.openai.com"));
        Assert.False(Allowed(config, "gemini.google.com"));

        // One for all of Google doesn't.
        config = SiteRules.Set(config, "google.com", Group.Always);
        Assert.False(Allowed(config, "gemini.google.com"));
        Assert.False(Allowed(config, "google.com/search?udm=50"));
    }

    [Fact]
    public void AllowingAiModeIsAboutNothingElseOnGoogle()
    {
        Assert.Equal("google.com/ai", SiteNames.ToAdd("https://www.google.com/search?q=a&udm=50"));
        Assert.Equal("google.com", SiteNames.ToAdd("https://www.google.com/search?q=a"));
        var config = SiteRules.Set(Config(Group.Blocked), "google.com/ai", Group.Always);
        Assert.Equal(("Google AI Mode", "google.com/ai"), (config.Rules[0].Name, config.Rules[0].Domains.Single()));
        Assert.True(Allowed(config, "google.com/search?udm=50"));
        Assert.Contains("google.com/search?udm=50", Policy(config).Allowlist);
    }

    [Theory]
    [InlineData("google.com/search?udm=50")]
    [InlineData("gemini.google.com")]
    [InlineData("chatgpt.com")]
    [InlineData("copilot.microsoft.com")]
    public void UnlockingOneOpensOnlyThatOne(string address)
    {
        var config = SetAi(Config(Group.Blocked), Group.Blocked);
        var asked = new RuleEngine(config, new(), TimeZoneInfo.Utc).EvaluateSite(SiteNames.PageFromAddress(address)!, Noon).Rule!;
        Assert.NotNull(SiteNames.FromId(asked.Id));
        var state = new LimiterState { Overrides = new() { new Override { Kind = OverrideKind.UnlockItem, RuleId = asked.Id, Until = Noon.AddHours(1) } } };
        Assert.True(Allowed(config, address, state));
        Assert.False(Allowed(config, "claude.ai", state));
        Assert.Contains(address, Policy(config, state).Allowlist);
        Assert.Contains("claude.ai", Policy(config, state).Blocklist);
    }

    [Fact]
    public void AHelperOnASiteThatIsBlockedStaysBlocked()
    {
        var config = SetAi(Config(Group.Always), Group.Always);
        Assert.False(Allowed(config, "x.com/home")); // Social media, outside its times.
        Assert.False(Allowed(config, "x.com/i/grok"));
        Assert.True(Allowed(config, "grok.com"));
    }

    [Theory]
    [InlineData("games", "poe.com", true)]
    [InlineData("dating", "character.ai", false)]
    public void AHelperInAnotherReadyMadeGroupStaysClosedWithIt(string list, string site, bool freeTime)
    {
        var lists = new SiteLists(new Dictionary<string, ulong[]> { [list] = new[] { SiteLists.KeyOf(site) } });
        var config = SetAi(Config(Group.Always), Group.Always);
        bool Opens(LimiterState state) => new RuleEngine(config, state, TimeZoneInfo.Utc, lists).EvaluateSite(site, Noon).Allowed;
        Assert.False(Opens(new()));
        Assert.Equal(freeTime, Opens(In(OverrideKind.FreeTime)));
        Assert.Equal(!freeTime, SitePolicy.Build(config, In(OverrideKind.FreeTime), Noon, TimeZoneInfo.Utc, lists).Blocklist.Contains(site));
        Assert.Contains(site, SitePolicy.Build(config, new(), Noon, TimeZoneInfo.Utc, lists).Blocklist);
        Assert.True(Opens(new() { Overrides = new() { new Override { Kind = OverrideKind.UnlockItem, RuleId = "site:" + site, Until = Noon.AddHours(1) } } }));
    }

    [Theory]
    [InlineData(Group.Always)]
    [InlineData(Group.Blocked)]
    public void TheBrowsersAreToldInHomeworkMode(Group unlisted)
    {
        var policy = Policy(Config(unlisted), Homework);
        foreach (var entry in new[] { "gemini.google.com", "chatgpt.com", "claude.ai", "google.com/ai", "google.com/search?udm=50", "google.co.uk/search?udm=50", "brave://leo-ai" })
            Assert.Contains(entry, policy.Blocklist);
        Assert.Contains("google.com", policy.Allowlist);
        Assert.True(policy.AiOff);
        Assert.True(policy.Blocklist.Count < 700 && policy.Allowlist.Count < 700); // The browsers read up to 1,000.
        Assert.False(Policy(Config(unlisted) with { WebsitesOn = false }, Homework).AiOff);
        Assert.False(Policy(Config(unlisted), In(OverrideKind.FreeTime)).AiOff);
        Assert.Equal(unlisted == Group.Blocked, Policy(Config(unlisted)).AiOff);
    }

    [Fact]
    public void EveryBrowserHasSettingsForItsOwnHelper() =>
        Assert.Equal(new[] { "GeminiSettings", "HubsSidebarEnabled", "BraveAIChatEnabled" }, Browsers.Controlled.Select(b => Browsers.AiSettings(b.PolicyKey)[0].Name));

    [Fact]
    public void TheParentsListShowsThemUnderTheGroup()
    {
        var config = Config(Group.Always);
        var seen = new SeenSitesTracker();
        foreach (var address in new[] { "google.com/search?udm=50", "google.com/search?q=a", "gemini.google.com/app", "copilot.microsoft.com" })
            seen.Observe(SiteNames.PageFromAddress(address)!, Noon);
        var listed = seen.Summarise(config, Noon).Where(s => s.ListName == "AI helpers").ToList();
        Assert.Equal(new[] { "Google AI Mode", "copilot.microsoft.com", "gemini.google.com" }, listed.Select(s => s.Name).Order(StringComparer.Ordinal));
        Assert.All(listed, s => Assert.False(s.InHomework));
        Assert.Equal(1, seen.Summarise(config, Noon).Single(s => s.RuleId == "web-google-com").Visits);
        Assert.True(SiteListGroups.Summarise(config, null).Single(l => l.Name == "AI helpers").Count > 30);
    }

    // ---------- Their own programs ----------

    private static readonly AppToSort ChatGpt = new(@"C:\Program Files\WindowsApps\OpenAI.ChatGPT-Desktop_1.2025.1_x64__2p2nqsd0c76g0\app\ChatGPT.exe", "ChatGPT") { Package = "OpenAI.ChatGPT-Desktop_1.2025.1_x64__2p2nqsd0c76g0" };
    private static readonly AppToSort Claude = new(@"C:\Users\sam\AppData\Local\AnthropicClaude\app-1.2.3\claude.exe", "Claude", Publisher: "CN=\"Anthropic, PBC\", O=\"Anthropic, PBC\", L=San Francisco, S=California, C=US");

    private static LimiterConfig Sort(LimiterConfig config, params AppToSort[] apps) =>
        AppCategories.AutoSort(config, apps.Length > 0 ? apps : new[] { ChatGpt, Claude }, AppCategories.BuiltIn).Config;
    private static bool Runs(LimiterConfig config, AppToSort app, LimiterState? state = null) =>
        new RuleEngine(config, state ?? new(), TimeZoneInfo.Utc).EvaluateApp(new AppInfo(app.Path, app.Publisher), Noon).Allowed;

    [Fact]
    public void TheirProgramsFollowTheGroup()
    {
        var config = Sort(Config(Group.Blocked, apps: Group.Always));
        foreach (var app in new[] { ChatGpt, Claude })
        {
            Assert.True(Runs(config, app)); // Website settings alone don't close a program that was open.
            Assert.False(Runs(config, app, Homework));
            Assert.False(Runs(AiApps.Follow(SetAi(config, Group.Blocked)), app));
            Assert.True(Runs(AiApps.Follow(HomeworkRules.SetSite(SetAi(config, Group.Always), "group:ai", true)), app, Homework));
        }
        Assert.Same(config, AiApps.Follow(config));
    }

    [Fact]
    public void WhereUnknownProgramsAreBlockedNothingOpensUntilAParentSaysSo()
    {
        var config = Config(Group.Blocked);
        Assert.Same(config, Sort(config));
        config = Sort(SetAi(config, Group.Always));
        Assert.True(Runs(config, Claude));
        Assert.False(Runs(config, Claude, Homework));
    }

    [Fact]
    public void AProgramThatOnlyHasTheNameIsNeverLeftOpenForIt()
    {
        var named = new[] { new AppToSort(@"C:\Tools\claude.exe", "Thing"), new AppToSort(@"C:\Tools\thing.exe", "Gemini"), new AppToSort(@"C:\Tools\WindowsApps\Claude_1.0.0.0_x64__pzs8sxrjxfjjc\claude.exe", "Claude") };
        var strict = SetAi(Config(Group.Blocked), Group.Always);
        Assert.All(named, a => Assert.False(Runs(Sort(strict, a), a)));

        // Where unknown programs are open it is still closed for homework, and closes when they are blocked later.
        foreach (var app in named)
        {
            var open = Sort(Config(Group.Always), app);
            Assert.True(Runs(open, app));
            Assert.False(Runs(open, app, Homework));
            Assert.False(Runs(AiApps.Follow(SetAi(open, Group.Blocked)), app));
            Assert.False(Runs(AiApps.Follow(SetAi(open, Group.Always) with { DefaultGroup = Group.Blocked }), app));
        }
        Assert.True(Runs(AiApps.Follow(Sort(SetAi(Config(Group.Always), Group.Always)) with { DefaultGroup = Group.Blocked }), Claude));
    }

    [Fact]
    public void AGameWithAHelpersNameIsAGame()
    {
        var game = new AppToSort(@"D:\Steam\steamapps\common\Thing\claude.exe", "Thing");
        Assert.Equal("games", Sort(Config(Group.Always), game).Rules[^1].GroupId);
    }

    [Fact]
    public void AProgramAParentMovedStaysThere()
    {
        var config = RuleEditor.SetAppGroup(Sort(Config(Group.Always)), Claude.Path, Group.Always, "Claude");
        config = AiApps.Follow(SetAi(config, Group.Blocked));
        Assert.True(Runs(config, Claude));
        Assert.False(Runs(config, ChatGpt));
        config = OwnChanges.Undo(Sort(Config(Group.Always)), config.Rules.First(r => r.Name == "ChatGPT").Id).Config;
        Assert.DoesNotContain(Sort(config).Rules, r => r.Name == "ChatGPT");
    }

    [Fact]
    public void AWebsiteMadeIntoAnAppIsLeftToTheWebsiteRules()
    {
        Assert.Null(AiSites.Current.AppFor(@"C:\Program Files\Google\Chrome\Application\chrome_proxy.exe", "Gemini"));
        Assert.NotNull(AiSites.Current.AppFor(@"C:\Users\sam\AppData\Local\Google\Thing\app.exe", "Gemini"));
    }

    // ---------- The list ----------

    [Fact]
    public void TheBuiltInListIsSoundAndNoSchoolSiteIsInIt()
    {
        Assert.Equal(AiSites.Current.Sites.Count(), AiSites.Current.Sites.Distinct().Count());
        Assert.All(AiSites.Current.Sites, s => Assert.Null(SchoolSites.Current.EntryFor(SiteNames.HostOf(s))));
        Assert.All(new[] { "ChatGPT", "Claude", "Gemini", "Copilot", "Google AI Mode" }, n => Assert.Contains(AiSites.Current.Helpers, h => h.Name == n));
        Assert.All(AiSites.Current.Helpers, h => Assert.NotNull(SiteNames.FromId(SiteNames.IdFor(h.Sites[0]))));
    }

    [Theory]
    [InlineData("""{"kind":"school-sites","version":2,"helpers":[{"name":"A","sites":["a.com"]}]}""")]
    [InlineData("""{"kind":"ai-sites","version":0,"helpers":[{"name":"A","sites":["a.com"]}]}""")]
    [InlineData("""{"kind":"ai-sites","version":2,"helpers":[]}""")]
    [InlineData("""{"kind":"ai-sites","version":2,"helpers":[{"name":"A","sites":["co.uk"]}]}""")]
    [InlineData("""{"kind":"ai-sites","version":2,"helpers":[{"name":"A","sites":["https://a.com"]}]}""")]
    [InlineData("""{"kind":"ai-sites","version":2,"helpers":[{"name":"A","sites":["a.com/b?c=1"]}]}""")]
    [InlineData("""{"kind":"ai-sites","version":2,"helpers":[{"name":"A","sites":["a.com"]}],"apps":[{"name":"A","exeNames":["a"]}]}""")]
    public void ABadListIsRefused(string json) => Assert.Throws<InvalidDataException>(() => AiSites.Parse(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public void APcThatHasFocusGuardIsToldOnce()
    {
        var before = Config(Group.Always) with { AiHelpersStarted = false };
        Assert.Contains("AI helpers", OwnChanges.NewInLists(before, DefaultConfig.AddKnownFolders(before), Noon)!.Detail);
        var strict = before with { SiteDefaultGroup = Group.Blocked };
        Assert.Contains("blocked until you allow them", OwnChanges.NewInLists(strict, DefaultConfig.AddKnownFolders(strict), Noon)!.Detail);
        var after = DefaultConfig.AddKnownFolders(before);
        Assert.Same(after, DefaultConfig.AddKnownFolders(after));
    }
}
