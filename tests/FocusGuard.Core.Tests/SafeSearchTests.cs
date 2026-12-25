using System.Diagnostics;
using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class SafeSearchTests
{
    private static readonly DateTimeOffset Noon = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly SiteLists Lists = new(new Dictionary<string, ulong[]> { ["porn"] = new[] { SiteLists.KeyOf("adult.example") } });
    private static LimiterConfig Config(Group unlisted = Group.Blocked) => new() { Enabled = true, WebsitesOn = true, SiteDefaultGroup = unlisted };
    private static SitePolicy Build(LimiterConfig config, LimiterState? state = null) => SitePolicy.Build(config, state ?? new(), Noon, TimeZoneInfo.Utc, Lists);

    [Fact]
    public void It_is_on_with_the_website_rules_until_a_parent_turns_it_off()
    {
        Assert.True(Build(Config()).SafeSearch);
        Assert.False(Build(Config() with { SafeSearchOn = false }).SafeSearch);
        Assert.False(Build(Config() with { WebsitesOn = false }).SafeSearch);
        Assert.False(Build(Config() with { Enabled = false }).SafeSearch);
    }

    [Fact]
    public void It_stays_on_in_free_time()
    {
        var free = new LimiterState { Overrides = new() { new Override { Kind = OverrideKind.FreeTime, Until = Noon.AddHours(1) } } };
        Assert.True(Build(Config(), free).SafeSearch);
        // The same engines at an address without a safe one.
        Assert.Contains("html.duckduckgo.com", Build(Config(), free).Blocklist);
        Assert.Contains("html.duckduckgo.com", Build(Config()).Blocklist);
        Assert.DoesNotContain("html.duckduckgo.com", Build(Config() with { SafeSearchOn = false }).Blocklist);
        Assert.True(Build(Config(), free).RedirectsSearch);
    }

    [Fact]
    public void The_browser_needs_the_script_only_while_one_of_those_search_engines_is_open()
    {
        Assert.False(Build(Config()).RedirectsSearch);
        Assert.True(Build(SiteRules.Set(Config(), "bing.com", Group.Always)).RedirectsSearch);
        Assert.True(Build(Config(Group.Always)).RedirectsSearch);
        Assert.False(Build(Config(Group.Always) with { SafeSearchOn = false }).RedirectsSearch);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Search_engines_it_does_not_cover_are_blocked_until_a_parent_allows_one(bool freeTime)
    {
        var state = freeTime ? new LimiterState { Overrides = new() { new Override { Kind = OverrideKind.FreeTime, Until = Noon.AddHours(1) } } } : new();
        var config = Config(Group.Always);
        bool Open(LimiterConfig c, string site, LimiterState? s = null) => new RuleEngine(c, s ?? state, TimeZoneInfo.Utc, Lists).EvaluateSite(site, Noon).Allowed;

        foreach (var site in SafeSearch.NotCovered)
        {
            Assert.False(Open(config, site), site);
            Assert.False(Open(config, "www." + site), site);
            Assert.Contains(site, Build(config, state).Blocklist);
        }
        // The rest of a site that also has a search engine stays open.
        Assert.True(Open(config, "mail.yahoo.com"));
        Assert.True(Open(config, "duckduckgo.com"));

        var allowed = SiteRules.Set(config, "ecosia.org", Group.Always);
        Assert.True(Open(allowed, "www.ecosia.org"));
        Assert.DoesNotContain("ecosia.org", Build(allowed, state).Blocklist);
        Assert.Contains("startpage.com", Build(allowed, state).Blocklist);

        var unlocked = new LimiterState { Overrides = new(state.Overrides) { new Override { Kind = OverrideKind.UnlockItem, RuleId = SiteNames.IdFor("yahoo.com"), Until = Noon.AddHours(1) } } };
        Assert.True(Open(config, "uk.search.yahoo.com", unlocked));
        Assert.DoesNotContain("search.yahoo.com", Build(config, unlocked).Blocklist);

        foreach (var off in new[] { config with { SafeSearchOn = false }, config with { WebsitesOn = false } })
        {
            Assert.True(Open(off, "ecosia.org"));
            Assert.DoesNotContain("ecosia.org", Build(off, state).Blocklist);
        }
    }

    [Theory]
    [InlineData("uk.search.yahoo.com", "mail.yahoo.com")]
    [InlineData("mail.yahoo.com", "uk.search.yahoo.com")]
    [InlineData("search.brave.com", "brave.com")]
    [InlineData("brave.com", "search.brave.com")]
    public void Closing_a_search_page_leaves_the_rest_of_its_site_open(string first, string second)
    {
        var watch = new SiteWatch();
        var config = Config(Group.Always) with { SafeSearchOn = false };
        SiteScan Scan(LimiterConfig c, int seconds, LimiterState? s = null) =>
            watch.Check(new RuleEngine(c, s ?? new(), TimeZoneInfo.Utc, Lists), new[] { first, second }, Noon.AddSeconds(seconds), _ => null, (_, _) => false);

        Assert.All(Scan(config, 0).Verdicts, v => Assert.True(v.Allowed));
        config = config with { SafeSearchOn = true };
        var closing = Scan(config, 2); // Both were open, so the search page gets its countdown.
        var search = first.Contains("search") ? first : second;
        var id = SiteNames.IdFor(SafeSearch.NotCoveredEntry(search)!);
        Assert.Equal(id, Assert.Single(closing.ClosingSoon).RuleId);
        Assert.Equal(search, Assert.Single(closing.Verdicts, v => !v.Allowed).Page);

        // Asking uses that id, and a yes opens the search page.
        var unlocked = new LimiterState { Overrides = new() { new Override { Kind = OverrideKind.UnlockItem, RuleId = id, Until = Noon.AddHours(1) } } };
        Assert.All(Scan(config, 4, unlocked).Verdicts, v => Assert.True(v.Allowed));
        Assert.DoesNotContain(SafeSearch.NotCoveredEntry(search)!, Build(config, unlocked).Blocklist);
    }

    [Theory]
    [InlineData(false, Group.Blocked)]
    [InlineData(false, Group.Always)]
    [InlineData(true, Group.Blocked)]
    [InlineData(true, Group.Always)]
    public void Allowing_part_of_one_opens_that_part_in_the_browser(bool freeTime, Group unlisted)
    {
        var free = new List<Override>();
        if (freeTime) free.Add(new Override { Kind = OverrideKind.FreeTime, Until = Noon.AddHours(1) });
        var byRule = Build(SiteRules.Set(Config(unlisted), "uk.search.yahoo.com", Group.Always), new LimiterState { Overrides = free });
        var byUnlock = Build(Config(unlisted), new LimiterState { Overrides = new(free) { new Override { Kind = OverrideKind.UnlockItem, RuleId = "site:uk.search.yahoo.com", Until = Noon.AddHours(1) } } });
        foreach (var policy in new[] { byRule, byUnlock })
        {
            Assert.Contains("search.yahoo.com", policy.Blocklist);
            Assert.Contains("uk.search.yahoo.com", policy.Allowlist);
        }
    }

    [Fact]
    public void Allowing_ai_helpers_does_not_open_a_search_engine_it_does_not_cover()
    {
        var config = SiteRules.Set(Config(Group.Always), SiteListGroups.IdFor(SiteListGroups.Ai), Group.Always);
        bool Open(LimiterConfig c) => new RuleEngine(c, new(), TimeZoneInfo.Utc, Lists).EvaluateSite("search.brave.com/ask", Noon).Allowed;
        Assert.False(Open(config));
        Assert.DoesNotContain("search.brave.com/ask", Build(config).Allowlist);
        Assert.True(Open(config with { SafeSearchOn = false }));
    }

    [Fact]
    public void Only_edge_has_a_setting_for_bing()
    {
        Assert.Contains(("ForceBingSafeSearch", 2), SafeSearch.Settings(@"Microsoft\Edge"));
        Assert.DoesNotContain(SafeSearch.Settings(@"Google\Chrome"), s => s.Name == "ForceBingSafeSearch");
        Assert.All(Browsers.PolicyKeys, k => Assert.Contains(("ForceGoogleSafeSearch", 1), SafeSearch.Settings(k)));
    }

    [Theory]
    [InlineData("www.bing.com", "strict.bing.com")]
    [InlineData("DuckDuckGo.com.", "safe.duckduckgo.com")]
    [InlineData("links.duckduckgo.com", null)]
    [InlineData("notbing.com", null)]
    public void Each_goes_to_its_own_safe_address(string host, string? safe) => Assert.Equal(safe, SafeSearch.HostFor(host));

    [Fact]
    public void The_script_sends_them_to_the_checker_even_when_a_parent_allowed_them()
    {
        var asked = new[] { "www.bing.com", "WWW.BING.COM.", "duckduckgo.com", "example.com", "constructor" };
        const string there = "PROXY 127.0.0.1:123";
        Assert.Equal(new[] { there, there, there, "DIRECT", "DIRECT" }, Run(SafeSearch.Script(123), asked));
        var ruled = new[] { "bing.com", "duckduckgo.com" };
        Assert.Equal(new[] { there, there, there, "DIRECT", "DIRECT" }, Run(Lists.Script(ruled, 123, safeSearch: true), asked));
        Assert.All(Run(Lists.Script(ruled, 123), asked), a => Assert.Equal("DIRECT", a));
    }

    /// <summary>Runs the script the way a browser would. Needs Node, which GitHub's Windows computers have.</summary>
    private static string[] Run(string script, string[] hosts)
    {
        var code = $"{script}\nconsole.log({System.Text.Json.JsonSerializer.Serialize(hosts)}.map(h=>FindProxyForURL('https://'+h+'/',h)).join('|'))";
        using var node = Process.Start(new ProcessStartInfo("node", "-") { RedirectStandardInput = true, RedirectStandardOutput = true })!;
        node.StandardInput.Write(code);
        node.StandardInput.Close();
        return node.StandardOutput.ReadToEnd().Trim().Split('|');
    }
}
