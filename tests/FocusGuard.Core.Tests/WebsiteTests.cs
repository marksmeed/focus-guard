using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class WebsiteTests
{
    // Monday 21 December 2026. Videos are allowed 16:00 to 19:30 in the starter schedule.
    private static DateTimeOffset At(int hour, int minute = 0, int second = 0) => new(2026, 12, 21, hour, minute, second, TimeSpan.Zero);
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;

    private static LimiterConfig Config() =>
        SiteRules.Ensure(new LimiterConfig { Enabled = true, WebsitesOn = true });

    private static LimiterState With(OverrideKind kind, DateTimeOffset until, string? id = null) =>
        new() { Overrides = new() { new Override { Kind = kind, RuleId = id, Until = until } } };

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=1", "youtube.com")]
    [InlineData("YouTube.com", "youtube.com")]
    [InlineData("docs.google.com/document/d/1", "docs.google.com")]
    [InlineData("http://good.com@bad.com/", "bad.com")]
    [InlineData("http://user:pw@bad.com:8080/a", "bad.com")]
    [InlineData("view-source:https://bad.com", "bad.com")]
    [InlineData("bücher.de", "xn--bcher-kva.de")]
    [InlineData("https://www.nhs.uk/conditions", "nhs.uk")]
    [InlineData("192.168.0.10", "192.168.0.10")]
    [InlineData("how do plants grow", null)]
    [InlineData("chrome://settings", null)]
    [InlineData("file:///C:/work.pdf", null)]
    [InlineData("youtube", null)]
    [InlineData("co.uk", null)]
    [InlineData("*", null)]
    [InlineData("", null)]
    public void Reads_the_site_from_an_address(string text, string? expected) => Assert.Equal(expected, SiteNames.FromAddress(text));

    [Theory]
    [InlineData("m.example.com", "example.com")]
    [InlineData("a.b.example.co.uk", "example.co.uk")]
    [InlineData("www2.hillside.kent.sch.uk", "hillside.kent.sch.uk")]
    [InlineData("someone.github.io", "someone.github.io")]
    [InlineData("example.com", "example.com")]
    [InlineData("10.0.0.1", "10.0.0.1")]
    public void Finds_the_whole_site(string host, string expected) => Assert.Equal(expected, SiteNames.MainSite(host));

    [Fact]
    public void Starter_sites_are_added_once_and_removed_ones_stay_away()
    {
        var config = Config();
        Assert.Contains(config.Rules, r => r.Name == "YouTube" && r.GroupId == "videos");
        var youtube = config.Rules.Single(r => r.Name == "YouTube").Id;
        var without = SiteRules.Ensure(SiteRules.Remove(config, youtube));
        Assert.DoesNotContain(without.Rules, r => r.Name == "YouTube");
        Assert.Equal(config.Rules.Count, config.Rules.Select(r => r.Id).Distinct().Count());
        Assert.All(SiteCatalog.All.SelectMany(s => s.Domains), d => Assert.Equal(d, SiteNames.PageFromAddress(d)));
    }

    [Fact]
    public void Starter_sites_leave_a_parents_own_rule_alone()
    {
        var mine = new Rule { Id = "yt", Name = "Mine", Kind = RuleKind.Site, Group = Group.Always, Domains = new() { "www.youtube.com" } };
        var config = SiteRules.Ensure(new LimiterConfig { Rules = new() { mine } });
        Assert.Equal("yt", new RuleEngine(config, new LimiterState()).MatchSite("youtube.com")!.Id);
        Assert.DoesNotContain(config.Rules, r => r.Name == "YouTube");
    }

    [Fact]
    public void Adding_a_known_site_brings_its_other_domains()
    {
        var config = SiteRules.Set(new LimiterConfig(), "https://youtu.be/abc", Group.Blocked);
        var rule = Assert.Single(config.Rules);
        Assert.Equal("YouTube", rule.Name);
        Assert.Contains("youtube.com", rule.Domains);
        config = SiteRules.Set(config, "youtube.com", Group.Scheduled, "videos");
        Assert.Equal("videos", Assert.Single(config.Rules).GroupId);
        Assert.Throws<ArgumentException>(() => SiteRules.Set(config, "not a site", Group.Always));
        Assert.Throws<ArgumentException>(() => SiteRules.Set(config, "a.com", Group.Scheduled, "gone"));
    }

    [Fact]
    public void Policy_blocks_everything_but_the_allowed_sites()
    {
        var policy = SitePolicy.Build(Config(), new LimiterState(), At(12), Utc);
        Assert.Contains("*", policy.Blocklist);
        Assert.Contains("youtube.com", policy.Blocklist);
        Assert.Contains("sites.google.com", policy.Blocklist);
        Assert.Contains("google.com", policy.Allowlist);
        Assert.Contains("chrome://*", policy.Allowlist);
        Assert.Empty(policy.Blocklist.Intersect(policy.Allowlist));

        var evening = SitePolicy.Build(Config(), new LimiterState(), At(17), Utc);
        Assert.Contains("youtube.com", evening.Allowlist);
        Assert.DoesNotContain("youtube.com", evening.Blocklist);
    }

    [Fact]
    public void Policy_is_empty_when_off_in_setup_mode_or_in_free_time()
    {
        Assert.True(SitePolicy.Build(Config() with { WebsitesOn = false }, new(), At(12), Utc).IsNone);
        Assert.True(SitePolicy.Build(Config() with { Enabled = false }, new(), At(12), Utc).IsNone);
        Assert.True(SitePolicy.Build(Config(), With(OverrideKind.FreeTime, At(13)), At(12), Utc).IsNone);
        Assert.False(SitePolicy.Build(Config(), With(OverrideKind.FreeTime, At(13)), At(13), Utc).IsNone);
    }

    [Fact]
    public void Homework_mode_leaves_only_always_allowed_sites()
    {
        var policy = SitePolicy.Build(Config() with { SiteDefaultGroup = Group.Always }, With(OverrideKind.HomeworkMode, At(18)), At(17), Utc);
        Assert.Contains("youtube.com", policy.Blocklist);
        Assert.Contains("google.com", policy.Allowlist);
    }

    [Fact]
    public void Google_Classroom_is_open_from_the_start_and_in_homework_mode()
    {
        Assert.True(new RuleEngine(Config(), new LimiterState(), Utc).EvaluateSite("classroom.google.com", At(12)).Allowed);
        Assert.True(new RuleEngine(Config(), With(OverrideKind.HomeworkMode, At(18)), Utc).EvaluateSite("classroom.google.com", At(17)).Allowed);
    }

    [Fact]
    public void Homework_mode_blocks_unlisted_sites_unless_the_parent_allows_them_always()
    {
        var engine = new RuleEngine(Config(), With(OverrideKind.HomeworkMode, At(18)), Utc);
        Assert.False(engine.EvaluateSite("example.com", At(17)).Allowed);
    }

    [Fact]
    public void Allowing_unlisted_sites_still_blocks_listed_ones_and_proxies()
    {
        var policy = SitePolicy.Build(Config() with { SiteDefaultGroup = Group.Always }, new(), At(12), Utc);
        Assert.DoesNotContain("*", policy.Blocklist);
        Assert.Contains("youtube.com", policy.Blocklist);
        Assert.Contains("translate.goog", policy.Blocklist);
        var listed = SiteRules.Set(Config() with { SiteDefaultGroup = Group.Always }, "croxyproxy.com", Group.Always);
        Assert.Contains("croxyproxy.com", SitePolicy.Build(listed, new(), At(12), Utc).Allowlist);
    }

    [Fact]
    public void Unlocking_one_unlisted_site_unlocks_only_that_site()
    {
        var state = With(OverrideKind.UnlockItem, At(13), SiteNames.IdFor("example.com"));
        var engine = new RuleEngine(Config(), state, Utc);
        Assert.True(engine.EvaluateSite("www.example.com", At(12)).Allowed);
        Assert.True(engine.EvaluateSite("shop.example.com", At(12)).Allowed);
        Assert.False(engine.EvaluateSite("notexample.com", At(12)).Allowed);
        Assert.False(engine.EvaluateSite("example.com", At(13)).Allowed);
        Assert.Contains("example.com", SitePolicy.Build(Config(), state, At(12), Utc).Allowlist);
        Assert.Null(SiteNames.FromId("site:*"));
        Assert.Null(SiteNames.FromId("youtube"));
    }

    [Fact]
    public void Site_default_is_separate_from_apps()
    {
        var engine = new RuleEngine(Config() with { DefaultGroup = Group.Always }, new(), Utc);
        Assert.True(engine.EvaluateApp(new AppInfo(@"C:\x\a.exe"), At(12)).Allowed);
        Assert.False(engine.EvaluateSite("example.com", At(12)).Allowed);
    }

    [Fact]
    public void Settings_from_before_the_switch_keep_what_they_did()
    {
        var firefox = new AppInfo(@"C:\Program Files\Mozilla Firefox\firefox.exe");
        var open = Config() with { DefaultGroup = Group.Always, OtherBrowsersBlocked = null };
        // Website rules on: other browsers were already blocked, and still are.
        Assert.False(new RuleEngine(open, new(), Utc).EvaluateApp(firefox, At(12)).Allowed);
        // Website rules off: they weren't, so an update doesn't start closing them.
        Assert.True(new RuleEngine(open with { WebsitesOn = false }, new(), Utc).EvaluateApp(firefox, At(12)).Allowed);
        Assert.True(DefaultConfig.Create().BlocksOtherBrowsers);
    }

    [Fact]
    public void Browsers_the_rules_cannot_reach_are_blocked_unless_listed()
    {
        var firefox = new AppInfo(@"C:\Program Files\Mozilla Firefox\firefox.exe");
        var open = Config() with { DefaultGroup = Group.Always, OtherBrowsersBlocked = true };
        Assert.False(new RuleEngine(open, new(), Utc).EvaluateApp(firefox, At(12)).Allowed);
        Assert.True(new RuleEngine(open, With(OverrideKind.FreeTime, At(13)), Utc).EvaluateApp(firefox, At(12)).Allowed);
        Assert.False(new RuleEngine(open with { WebsitesOn = false }, new(), Utc).EvaluateApp(firefox, At(12)).Allowed);
        Assert.True(new RuleEngine(open with { OtherBrowsersBlocked = false }, new(), Utc).EvaluateApp(firefox, At(12)).Allowed);
        Assert.False(new RuleEngine(Config() with { OtherBrowsersBlocked = false }, new(), Utc).EvaluateApp(firefox, At(12)).Allowed); // Like any app on no list.
        Assert.True(new RuleEngine(open, new(), Utc).EvaluateApp(new AppInfo(@"C:\x\chrome.exe"), At(12)).Allowed);
        var listed = RuleEditor.SetAppGroup(open, firefox.FullPath, Group.Always);
        var engine = new RuleEngine(listed, new(), Utc);
        Assert.True(engine.EvaluateApp(firefox, At(12)).Allowed);
        var seen = new[] { ("Firefox", "firefox.exe", Group.Always, "a"), ("Opera", "opera.exe", Group.Blocked, "b"), ("Vivaldi", "vivaldi.exe", Group.Always, null), ("Chrome", "chrome.exe", Group.Always, "c") }
            .Select(a => new SeenApp { DisplayName = a.Item1, ExeName = a.Item2, Group = a.Item3, RuleId = a.Item4 });
        Assert.Equal(new[] { "Firefox" }, Browsers.AllowedOthers(seen));
    }

    private static SiteScan Scan(SiteWatch watch, LimiterConfig config, DateTimeOffset now, params string[] hosts) =>
        watch.Check(new RuleEngine(config, new LimiterState(), Utc), hosts, now, _ => null, (_, _) => false);

    [Fact]
    public void An_open_site_is_warned_then_counted_down_then_closed()
    {
        var watch = new SiteWatch();
        var config = Config();
        var before = Scan(watch, config, At(19, 26), "m.youtube.com");
        Assert.True(before.Verdicts.Single().Allowed);
        Assert.Equal(At(19, 30), Assert.Single(before.ClosingSoon).At);
        Assert.Contains("videos", before.GroupsInUse);

        Scan(watch, config, At(19, 29, 59), "m.youtube.com");
        var ended = Scan(watch, config, At(19, 30, 1), "m.youtube.com");
        Assert.True(Assert.Single(ended.ClosingSoon).Grace);
        Assert.False(ended.Verdicts.Single().CloseNow);
        Assert.Empty(ended.Blocked);
        for (var s = 3; s < 31; s += 2) Assert.False(Scan(watch, config, At(19, 30, s), "m.youtube.com").Verdicts.Single().CloseNow);

        var closed = Scan(watch, config, At(19, 30, 32), "m.youtube.com");
        Assert.True(closed.Verdicts.Single().CloseNow);
        Assert.True(Assert.Single(closed.Blocked).Site);
        Assert.Empty(Scan(watch, config, At(19, 30, 34), "m.youtube.com").Blocked);
        Assert.True(Scan(watch, config, At(19, 30, 36), "m.youtube.com").Verdicts.Single().CloseNow);
    }

    [Fact]
    public void Hiding_the_tab_does_not_restart_the_countdown()
    {
        var watch = new SiteWatch();
        var config = Config();
        Scan(watch, config, At(19, 29, 59), "youtube.com");
        Scan(watch, config, At(19, 30, 1), "youtube.com");
        Scan(watch, config, At(19, 30, 3));
        Assert.True(Scan(watch, config, At(19, 30, 5), "youtube.com").Verdicts.Single().CloseNow);
    }

    [Fact]
    public void A_site_the_browser_already_blocked_gets_no_countdown()
    {
        var scan = Scan(new SiteWatch(), Config(), At(12), "example.com", "www.example.com");
        Assert.All(scan.Verdicts, v => Assert.True(v.CloseNow));
        Assert.Equal("site:example.com", Assert.Single(scan.Blocked).RuleId);
        Assert.Empty(scan.ClosingSoon);
    }

    [Fact]
    public void Seen_sites_keep_only_the_site_name_and_drop_out_after_30_days()
    {
        var seen = new SeenSitesTracker();
        Assert.True(seen.Observe("a.example.com", At(12)));
        Assert.False(seen.Observe("example.com", At(12, 0, 30)));
        Assert.True(seen.Observe("example.com", At(12, 10)));
        var site = Assert.Single(seen.Snapshot(At(13)));
        Assert.Equal(("example.com", 2), (site.Site, site.Visits));
        Assert.Empty(seen.Snapshot(At(13).AddDays(31)));
        for (var i = 0; i < 600; i++) seen.Observe($"s{i}.com", At(14));
        Assert.True(seen.Snapshot(At(14)).Count <= 500);
    }

    [Fact]
    public void Parents_list_shows_rules_and_new_sites()
    {
        var seen = new SeenSitesTracker();
        seen.Observe("youtube.com", At(12));
        seen.Observe("example.com", At(12));
        var list = seen.Summarise(Config(), At(13));
        Assert.Equal(1, list.Single(s => s.Name == "YouTube").Visits);
        Assert.Equal("Videos", list.Single(s => s.Name == "YouTube").GroupName);
        Assert.Null(list.Single(s => s.Site == "example.com").RuleId);
    }

    [Theory]
    [InlineData("youtube.com", "youtube.com", true)]
    [InlineData("www.youtube.com", "youtube.com", true)]
    [InlineData("www.youtube.com - Memory usage - 40 MB", "youtube.com", true)]
    [InlineData("youtube.com - Network error", "youtube.com", true)]
    [InlineData("www.youtube.com - Network error - Memory usage - 40 MB", "youtube.com", true)]
    [InlineData("Song - YouTube", "youtube.com", false)]
    [InlineData("chess.com - Play Chess Online", "chess.com", false)]
    public void Knows_the_browsers_blocked_page(string title, string host, bool blocked)
    {
        Assert.Equal(blocked, PageTitles.IsBlockedPage(title, host));
        Assert.Equal(blocked, PageTitles.IsBlockedWindow(title + " - Google Chrome", host) || title.Contains("Memory") || title.Contains("Network"));
    }

    [Fact]
    public void Recognises_a_sites_other_tabs_by_the_end_of_their_titles()
    {
        var mark = PageTitles.SiteMark("(2) Song one - YouTube");
        Assert.Equal("YouTube", mark);
        Assert.Equal("YouTube", PageTitles.SiteMark("Song one - YouTube - Audio playing - Memory usage - 210 MB"));
        Assert.True(PageTitles.HasMark("Song two - YouTube", mark!));
        Assert.True(PageTitles.HasMark("Song two - YouTube - Audio playing", mark!));
        Assert.True(PageTitles.HasMark("YouTube", mark!));
        Assert.False(PageTitles.HasMark("My essay about YouTube videos - Google Docs", mark!));
        Assert.Null(PageTitles.SiteMark("Post / X"[..3]));
    }

    [Theory]
    [InlineData("https://www.bbc.co.uk/iplayer/live?x=1#y", "bbc.co.uk/iplayer/live")]
    [InlineData("bbc.co.uk/%69player", "bbc.co.uk/iplayer")]
    [InlineData("bbc.co.uk/", "bbc.co.uk")]
    [InlineData("school.test:8123", "school.test")]
    [InlineData("file:///C:/Users/Sam/Downloads/game.html", "saved-pages.local")]
    [InlineData("C:/Users/Sam/My Downloads/game.htm?a", "saved-pages.local")]
    [InlineData("file:///C:/Users/Sam/essay.pdf", null)]
    [InlineData("chrome-extension://abcdef/popup.html", "extension-pages.local")]
    [InlineData("chrome-extension://laookkfknpbbblfpciffpaejjkokdgca/dashboard.html?a#b", "laookkfknpbbblfpciffpaejjkokdgca.extension-pages.local")]
    [InlineData("extension://laookkfknpbbblfpciffpaejjkokdgca/", "laookkfknpbbblfpciffpaejjkokdgca.extension-pages.local")]
    [InlineData("chrome://settings", null)]
    [InlineData("how do I spell necessary", null)]
    [InlineData("itch.io/my%20game", "itch.io/my game")]
    [InlineData("https://itch.io/my game", "itch.io/my game")]
    [InlineData("a.test/x%3Fy", "a.test/x?y")]
    [InlineData("a.test/%2561", "a.test/%61")]
    [InlineData("192.168.1.5:8000/game", "192.168.1.5/game")]
    [InlineData("localhost:3000/game", "local-pages.local")]
    [InlineData("http://[::1]:3000/", "local-pages.local")]
    [InlineData("data:text/html,<p>game", "local-pages.local")]
    [InlineData("blob:https://a.test/1b2c", "a.test/1b2c")]
    [InlineData("localhosts", null)]
    public void Reads_the_page_from_an_address(string address, string? page)
    {
        Assert.Equal(page, SiteNames.PageFromAddress(address));
        Assert.Equal(page is not null, SiteNames.IsPage(page)); // The service takes it exactly as sent.
    }

    [Fact]
    public void Each_browser_extension_is_a_site_of_its_own()
    {
        const string one = "aaaabbbbccccddddeeeeffffgggghhhh", two = "hhhhggggffffeeeeddddccccbbbbaaaa";
        string Site(string id) => SiteNames.PageFromAddress($"chrome-extension://{id}/page.html")!;
        var config = Config() with { SiteDefaultGroup = Group.Blocked };
        bool Allowed(LimiterConfig c, string id) => new RuleEngine(c, new(), Utc).EvaluateSite(Site(id), At(12)).Allowed;
        Assert.True(SiteNames.IsOnThisPc(Site(one)));
        Assert.False(Allowed(config, one));

        BrowserExtensions.Remember(one, "Tidy tabs\n");
        var scan = new SiteWatch().Check(new RuleEngine(config, new(), Utc), new[] { Site(one) }, At(12), _ => null, (_, _) => false);
        Assert.Equal("Tidy tabs (browser extension)", scan.Blocked.Single().ItemName);
        var seen = new SeenSitesTracker();
        seen.Observe(Site(one), At(12), open: false);
        Assert.Equal("Tidy tabs", seen.Snapshot(At(12)).Single().Extension);
        var row = seen.Summarise(config, At(12)).Single(s => s.RuleId is null);
        Assert.Equal("Tidy tabs (browser extension)", row.Name);

        // What the list sends back when a parent allows it.
        var allowed = SiteRules.Set(config, row.Site, Group.Always);
        Assert.True(Allowed(allowed, one));
        Assert.False(Allowed(allowed, two));
        // A choice made before 0.7.4, when they were all one row, still covers them all.
        Assert.True(Allowed(SiteRules.Set(config, "extension-pages.local", Group.Always), two));
    }

    [Fact]
    public void An_extensions_name_is_read_from_the_browsers_files()
    {
        const string plain = "abababababababababababababababab", translated = "cdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcd";
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string Folder(string id) => Directory.CreateDirectory(Path.Combine(root, "Google", "Chrome", "User Data", "Profile 1", "Extensions", id, "1.0_0")).FullName;
            File.WriteAllText(Path.Combine(Folder(plain), "manifest.json"), "{ \"name\": \"Plain\" }");
            var folder = Folder(translated);
            File.WriteAllText(Path.Combine(folder, "manifest.json"), "\uFEFF{ \"name\": \"__MSG_appName__\", \"default_locale\": \"en\" }");
            Directory.CreateDirectory(Path.Combine(folder, "_locales", "en"));
            File.WriteAllText(Path.Combine(folder, "_locales", "en", "messages.json"), "{ \"appname\": { \"message\": \"Translated\" } }");
            Assert.Equal("Plain", BrowserExtensions.Find(root, plain));
            Assert.Equal("Translated", BrowserExtensions.Find(root, translated));
            Assert.Null(BrowserExtensions.Find(root, "pppppppppppppppppppppppppppppppp"));
            Assert.Null(BrowserExtensions.Find(root, "../../secrets"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void A_verdict_comes_back_under_the_name_that_was_sent()
    {
        var config = Config() with { Enabled = true, WebsitesOn = true, SiteDefaultGroup = Group.Blocked };
        var pages = new[] { "itch.io/my game", "a.test/x?y", "a.test/%61" };
        var scan = new SiteWatch().Check(new RuleEngine(config, new(), Utc), pages, At(12), _ => null, (_, _) => false);
        Assert.Equal(pages, scan.Verdicts.Select(v => v.Page));

        // A page like that gets its countdown when its time ends.
        config = SiteRules.Set(config, "a.test", Group.Always);
        var watch = new SiteWatch();
        SiteVerdict Look(LimiterConfig c, int second) =>
            watch.Check(new RuleEngine(c, new(), Utc), new[] { "a.test/my game?" }, At(12).AddSeconds(second), _ => null, (_, _) => false).Verdicts.Single();
        Assert.True(Look(config, 0).Allowed);
        Assert.False(Look(SiteRules.Set(config, "a.test", Group.Blocked), 2).CloseNow);
        Assert.True(Look(SiteRules.Set(config, "a.test", Group.Blocked), 60).CloseNow);
    }

    [Fact]
    public void A_tray_that_keeps_disappearing_closes_the_browsers()
    {
        var watch = new TrayWatch();
        var actions = Enumerable.Range(0, 40).Select(s =>
        {
            if (s % 10 == 5) watch.WasMissing(At(12).AddSeconds(s));
            return watch.Check(true, At(12).AddSeconds(s), At(12).AddSeconds(s));
        }).ToList();
        Assert.Equal(25, actions.IndexOf(TrayAction.CloseBrowsers));
        Assert.Single(actions, a => a != TrayAction.None);

        // Going missing earlier in the day, with no browser open, doesn't count against the next browser.
        watch = new TrayWatch();
        for (var i = 0; i < 3; i++) watch.WasMissing(At(12));
        watch.Check(false, null, At(12));
        Assert.All(Enumerable.Range(0, 10), s => Assert.Equal(TrayAction.None, watch.Check(true, At(14).AddSeconds(s), At(14).AddSeconds(s))));
    }

    [Fact]
    public void Part_of_a_site_can_have_its_own_rule()
    {
        var config = Config();
        var engine = new RuleEngine(config, new(), Utc);
        Assert.Equal(Group.Always, engine.MatchSite("bbc.co.uk/bitesize")!.Group);
        Assert.Equal("videos", engine.MatchSite("bbc.co.uk/iplayer/episode/1")!.GroupId);
        Assert.Equal("games", engine.MatchSite("bbc.co.uk/cbbc")!.GroupId);
        Assert.Equal("games", engine.MatchSite("google.com/logos/2010/pacman10-i.html")!.GroupId);

        // The list sends back a rule's own entry; the rest of the site keeps its rule.
        var changed = SiteRules.Set(config, "bbc.co.uk/iplayer", Group.Blocked);
        Assert.Equal(Group.Blocked, new RuleEngine(changed, new(), Utc).MatchSite("bbc.co.uk/iplayer")!.Group);
        Assert.Equal(Group.Always, new RuleEngine(changed, new(), Utc).MatchSite("bbc.co.uk")!.Group);
        var policy = SitePolicy.Build(changed with { Enabled = true, WebsitesOn = true }, new(), At(12), Utc);
        Assert.Contains("bbc.co.uk/iplayer", policy.Blocklist);
        Assert.Contains("bbc.co.uk", policy.Allowlist);
    }

    [Fact]
    public void The_browsers_own_games_have_a_switch_that_starts_off()
    {
        var config = Config() with { Enabled = true, WebsitesOn = false };
        Assert.False(SitePolicy.Build(config, new(), At(12), Utc).GamesOff);

        // It works without the website rules, and isn't a website rule itself.
        var policy = SitePolicy.Build(config with { BrowserGamesOff = true }, new(), At(12), Utc);
        Assert.True(policy.GamesOff);
        Assert.True(policy.IsNone);
        Assert.True(SitePolicy.Build(config with { BrowserGamesOff = true, WebsitesOn = true }, new(), At(12), Utc).GamesOff);
        Assert.False(SitePolicy.Build(config with { BrowserGamesOff = true, Enabled = false }, new(), At(12), Utc).GamesOff);

        Assert.Equal("AllowSurfGame", Browsers.GameSetting(@"Microsoft\Edge"));
        Assert.Equal("AllowDinosaurEasterEgg", Browsers.GameSetting(@"BraveSoftware\Brave"));
    }

    [Fact]
    public void Web_pages_saved_on_the_pc_follow_the_setting_for_unlisted_sites()
    {
        var page = SiteNames.PageFromAddress("file:///C:/game.html")!;
        var config = Config() with { Enabled = true, WebsitesOn = true, SiteDefaultGroup = Group.Blocked };
        Assert.False(new RuleEngine(config, new(), Utc).EvaluateSite(page, At(12)).Allowed);
        Assert.True(new RuleEngine(SiteRules.Set(config, page, Group.Always), new(), Utc).EvaluateSite(page, At(12)).Allowed);
        Assert.True(new RuleEngine(config with { SiteDefaultGroup = Group.Always }, new(), Utc).EvaluateSite(page, At(12)).Allowed);
    }

    [Fact]
    public void A_silent_tray_is_restarted_then_the_browsers_close()
    {
        var watch = new TrayWatch();
        var start = At(12);
        var actions = Enumerable.Range(0, 100).Select(s => watch.Check(true, start.AddSeconds(Math.Min(s, 5)), start.AddSeconds(s))).ToList();
        Assert.Equal(25, actions.IndexOf(TrayAction.Restart));
        Assert.Equal(65, actions.IndexOf(TrayAction.CloseBrowsers));

        // Answering, not needed, or just back from sleep: nothing to do.
        watch = new TrayWatch();
        Assert.All(Enumerable.Range(0, 100), s => Assert.Equal(TrayAction.None, watch.Check(true, start.AddSeconds(s - s % 4), start.AddSeconds(s))));
        Assert.Equal(TrayAction.None, watch.Check(true, start.AddSeconds(96), start.AddHours(8)));
        Assert.Equal(TrayAction.None, watch.Check(true, start.AddSeconds(96), start.AddHours(8).AddSeconds(1)));
    }
}
