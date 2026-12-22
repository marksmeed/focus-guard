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
