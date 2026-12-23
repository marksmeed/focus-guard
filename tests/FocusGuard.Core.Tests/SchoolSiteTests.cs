using System.Text;

namespace FocusGuard.Core.Tests;

public class SchoolSiteTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
    private static readonly SiteLists Lists = new(new Dictionary<string, ulong[]>
    {
        ["games"] = new[] { "phonicsplay.co.uk", "ttrockstars.com", "poki.com" }.Select(SiteLists.KeyOf).Order().ToArray(),
    });

    private static LimiterConfig Config() => SiteRules.Ensure(DefaultConfig.Create()) with { Enabled = true, WebsitesOn = true, SiteDefaultGroup = Group.Blocked };

    private static Decision At(LimiterConfig config, string site, LimiterState? state = null) =>
        new RuleEngine(config, state ?? new(), TimeZoneInfo.Utc, Lists).EvaluateSite(site, Noon);

    [Theory]
    [InlineData("mathsgenie.co.uk")]
    [InlineData("nrich.maths.org")]
    [InlineData("educake.co.uk")]
    [InlineData("phet.colorado.edu")]
    [InlineData("phonicsplay.co.uk")] // Also on the public list of games.
    public void School_sites_open_from_the_start_even_before_the_lists_are_downloaded(string site)
    {
        Assert.True(At(Config(), site).Allowed);
        Assert.True(new RuleEngine(Config(), new(), TimeZoneInfo.Utc).EvaluateSite(site, Noon).Allowed);
        var homework = new LimiterState { Overrides = { new Override { Kind = OverrideKind.HomeworkMode, Until = Noon.AddHours(1) } } };
        Assert.True(At(Config(), site, homework).Allowed);
        var policy = SitePolicy.Build(Config(), new(), Noon, TimeZoneInfo.Utc, Lists);
        Assert.Contains(SchoolSites.Current.EntryFor(site)!, policy.Allowlist);
        Assert.Contains("*", policy.Blocklist);
    }

    [Fact]
    public void Only_the_listed_part_of_a_site_opens()
    {
        Assert.False(At(Config(), "colorado.edu").Allowed);
        Assert.Equal("phet.colorado.edu", SiteLists.NameFor("phet.colorado.edu", null));
        Assert.Equal("maths.org", SiteLists.NameFor("nrich.maths.org", null));
    }

    [Fact]
    public void A_parent_can_block_one_or_all_of_them()
    {
        var one = SiteRules.Set(Config(), "mathsgenie.co.uk", Group.Blocked);
        Assert.False(At(one, "mathsgenie.co.uk").Allowed);
        Assert.True(At(one, "educake.co.uk").Allowed);
        var all = SiteRules.Set(Config(), "group:school", Group.Blocked);
        Assert.False(At(all, "educake.co.uk").Allowed);
        Assert.Contains("educake.co.uk", SitePolicy.Build(all, new(), Noon, TimeZoneInfo.Utc, Lists).Blocklist);
        Assert.Equal(SchoolSites.Current.Sites.Count, SiteListGroups.Summarise(Config(), null).Single(g => g.Id == "group:school").Count);
    }

    [Fact]
    public void Signing_in_works_outside_youtubes_times()
    {
        var config = SiteRules.Set(Config(), "youtube.com", Group.Blocked);
        Assert.False(At(config, "youtube.com").Allowed);
        Assert.True(At(config, "accounts.youtube.com").Allowed);
        Assert.Contains("accounts.youtube.com", SitePolicy.Build(config, new(), Noon, TimeZoneInfo.Utc).Allowlist);
        Assert.False(At(SiteRules.Set(config, "group:school", Group.Blocked) with { Rules = config.Rules.Prepend(new Rule { Id = "own", Name = "own", Kind = RuleKind.Site, Group = Group.Blocked, Domains = { "accounts.youtube.com" } }).ToList() }, "accounts.youtube.com").Allowed);
    }

    [Fact]
    public void Bing_is_added_once_to_pcs_that_already_have_a_list()
    {
        var before = Config();
        before = before with { SitesEdition = 1, Rules = before.Rules.Where(r => !r.Domains.Any(d => d.StartsWith("bing.com"))).ToList() };
        Assert.False(At(before, "bing.com").Allowed);
        var after = SiteRules.Ensure(before);
        Assert.Equal(before.Rules.Count + 2, after.Rules.Count);
        Assert.True(At(after, "bing.com/search").Allowed);
        Assert.Equal("videos", new RuleEngine(after, new()).MatchSite("bing.com/videos/search")!.GroupId);
        Assert.Same(after, SiteRules.Ensure(after));
        // A parent's own choice about Bing stays.
        var blocked = SiteRules.Ensure(SiteRules.Set(before, "bing.com", Group.Blocked));
        Assert.False(At(blocked, "bing.com").Allowed);
        Assert.Equal(Group.Blocked, new RuleEngine(blocked, new()).MatchSite("bing.com/videos/search")!.Group);
    }

    [Fact]
    public void The_new_address_is_allowed_on_pcs_that_already_have_a_list()
    {
        var before = Config();
        before = before with { SitesEdition = 2, Rules = before.Rules.Where(r => !r.Domains.Any(d => d.StartsWith("focuscollie."))).ToList() };
        var after = SiteRules.Ensure(before);
        Assert.Equal(before.Rules.Count + 1, after.Rules.Count);
        foreach (var site in new[] { "focuscollie.uk/help.html", "www.focuscollie.co.uk", "focuscollie.com", "focusguard.uk/updates" })
            Assert.True(new RuleEngine(after, new()).MatchSite(site) is { Group: Group.Always }, site);
        Assert.Same(after, SiteRules.Ensure(after));
    }

    [Theory]
    [InlineData("https://sites.google.com/view/Year8-Science/home?a=1", "sites.google.com/view/Year8-Science")]
    [InlineData("sites.google.com/school.org/class8/links", "sites.google.com/school.org/class8")]
    [InlineData("https://sites.google.com/u/0/view/year8/home", "sites.google.com/view/year8")]
    [InlineData("https://sites.google.com/u/1/", null)]
    [InlineData("https://sites.google.com/u/0/view", null)]
    [InlineData("https://sites.google.com/view/", null)]
    [InlineData("https://sites.google.com/view?a=1", null)]
    [InlineData("https://sites.google.com/", "sites.google.com")]
    [InlineData("https://www.bbc.co.uk/iplayer", "bbc.co.uk")]
    public void Adding_a_google_site_adds_only_that_one(string address, string? entry) => Assert.Equal(entry, SiteNames.ToAdd(address));

    [Fact]
    public void One_google_site_can_be_allowed_while_the_rest_stay_blocked()
    {
        var config = SiteRules.Set(Config(), "https://sites.google.com/view/Year8-Science/home", Group.Always);
        Assert.True(At(config, "sites.google.com/view/Year8-Science/home").Allowed);
        Assert.True(At(config, "sites.google.com/view/Year8-Science").Allowed);
        Assert.False(At(config, "sites.google.com/view/unblocked-games").Allowed);
        Assert.False(At(config, "sites.google.com/view/Year8-Science-my-games").Allowed);
        Assert.Contains("sites.google.com/view/Year8-Science", SitePolicy.Build(config, new(), Noon, TimeZoneInfo.Utc).Allowlist);
        Assert.False(At(SiteRules.Set(config, "sites.google.com/view/Year8-Science", Group.Blocked), "sites.google.com/view/Year8-Science").Allowed);
    }

    [Fact]
    public void A_school_site_that_turns_into_something_serious_is_blocked()
    {
        var lists = new SiteLists(new Dictionary<string, ulong[]> { ["porn"] = new[] { SiteLists.KeyOf("mathsgenie.co.uk") } });
        Assert.False(new RuleEngine(Config(), new(), TimeZoneInfo.Utc, lists).EvaluateSite("mathsgenie.co.uk", Noon).Allowed);
        Assert.DoesNotContain("mathsgenie.co.uk", SitePolicy.Build(Config(), new(), Noon, TimeZoneInfo.Utc, lists).Allowlist);
        Assert.True(At(SiteRules.Set(Config(), "mathsgenie.co.uk", Group.Always), "mathsgenie.co.uk").Allowed);
    }

    [Theory]
    [InlineData("accounts.google.com/v3/signin?continue=https://sites.google.com/view/a", "accounts.google.com/v3/signin")]
    [InlineData("https://accounts.google.com/v3/signin?continue=https://sites.google.com/view/a", "accounts.google.com/v3/signin")]
    [InlineData("poki.com/https://bbc.co.uk/news", "poki.com/https://bbc.co.uk/news")]
    [InlineData("https://poki.com/a/https%3A//example.com/news", "poki.com/a/https://example.com/news")]
    [InlineData("poki.com?https://bbc.co.uk/news", "poki.com")]
    public void Another_address_inside_an_address_is_not_the_site(string address, string page)
    {
        Assert.Equal(page, SiteNames.PageFromAddress(address));
        Assert.Equal(SiteNames.HostOf(page), RuleEngine.NormalizeHost(address));
        Assert.Equal(SiteNames.HostOf(page), SiteNames.FromAddress(address));
        Assert.Equal(page.StartsWith("accounts"), At(Config(), page).Allowed);
    }

    [Fact]
    public void Everything_fits_in_the_browsers_own_lists()
    {
        var config = Config();
        config = config with { Rules = config.Rules.Append(new Rule { Id = "many", Name = "many", Kind = RuleKind.Site, Group = Group.Always, Domains = Enumerable.Range(0, SiteRules.MaxDomains).Select(i => $"site{i}.example").ToList() }).ToList() };
        Assert.InRange(SitePolicy.Build(config, new(), Noon, TimeZoneInfo.Utc, Lists).Allowlist.Count, SiteRules.MaxDomains, 1000);
    }

    [Theory]
    [InlineData("""{"kind":"known-programs","version":2,"sites":["a.com"]}""")]
    [InlineData("""{"kind":"school-sites","version":2,"sites":["co.uk"]}""")]
    [InlineData("""{"kind":"school-sites","version":2,"sites":["https://a.com/x"]}""")]
    [InlineData("""{"kind":"school-sites","version":2,"sites":[]}""")]
    public void A_bad_list_is_refused(string json) => Assert.Throws<InvalidDataException>(() => SchoolSites.Parse(Encoding.UTF8.GetBytes(json)));
}
