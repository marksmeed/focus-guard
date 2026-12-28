using System.Net;
using System.Net.Sockets;
using System.Text;
using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class SiteListTests
{
    // Monday 21 December 2026. Games are allowed 16:00 to 19:30 in the starter schedule.
    private static DateTimeOffset At(int hour) => new(2026, 12, 21, hour, 0, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;

    private static ulong[] List(params string[] sites) =>
        SiteLists.Parse(new StringReader("# Notes\n" + string.Join("\n", sites.Concat(Enumerable.Range(0, 60).Select(i => $"filler{i}.{sites[0]}")))));

    private static readonly SiteLists Lists = new(new Dictionary<string, ulong[]>
    {
        ["porn"] = List("adult.example", "xxx", "poki.com"),
        ["games"] = List("arcade.example", "www.maths-games.example", "rbxcdn.com"),
        ["streaming"] = List("googlevideo.com", "tv.example", "both.example"),
        ["social"] = List("chat.example", "both.example"),
    });

    private static LimiterConfig Config(Group unlisted = Group.Blocked) =>
        SiteRules.Ensure(new LimiterConfig { Enabled = true, WebsitesOn = true, SiteDefaultGroup = unlisted });

    private static RuleEngine Engine(LimiterConfig config, LimiterState? state = null) => new(config, state ?? new(), Utc, Lists);

    private static LimiterState With(OverrideKind kind, string? id = null) =>
        new() { Overrides = new() { new Override { Kind = kind, RuleId = id, Until = At(23) } } };

    [Theory]
    [InlineData("adult.example", "porn")]
    [InlineData("a.b.adult.example", "porn")]
    [InlineData("anything.xxx", "porn")]
    [InlineData("notadult.example", null)]
    [InlineData("maths-games.example", "games")]
    [InlineData("both.example", "streaming")]
    [InlineData("poki.com", "games")]
    [InlineData("example.com", null)]
    public void Finds_the_ready_made_group(string host, string? expected) => Assert.Equal(expected, Lists.Find(host)?.Id);

    [Fact]
    public void Something_that_is_not_a_list_is_refused()
    {
        Assert.Throws<InvalidDataException>(() => SiteLists.Parse(new StringReader("<html><body>Not found</body></html>")));
        Assert.Throws<InvalidDataException>(() => SiteLists.Parse(new StringReader("one.example\ntwo.example")));
        Assert.Throws<InvalidDataException>(() => SiteLists.FromBytes(new byte[9]));
    }

    [Fact]
    public void A_saved_list_reads_back_the_same()
    {
        var keys = List("adult.example");
        Assert.Equal(keys, SiteLists.FromBytes(SiteLists.ToBytes(keys)));
    }

    [Fact]
    public void Groups_apply_when_other_sites_are_allowed()
    {
        var engine = Engine(Config(Group.Always));
        Assert.True(engine.EvaluateSite("example.com", At(12)).Allowed);
        Assert.False(engine.EvaluateSite("adult.example", At(12)).Allowed);
        Assert.False(engine.EvaluateSite("arcade.example", At(12)).Allowed);
        Assert.True(engine.EvaluateSite("arcade.example", At(17)).Allowed);
        Assert.Equal("games", engine.GroupUsingTime(engine.EvaluateSite("arcade.example", At(17)).Rule, At(17))?.Id);
    }

    [Fact]
    public void Game_sites_open_at_games_times_even_when_other_sites_are_blocked()
    {
        var engine = Engine(Config());
        Assert.False(engine.EvaluateSite("arcade.example", At(12)).Allowed);
        Assert.True(engine.EvaluateSite("arcade.example", At(17)).Allowed);
        Assert.False(engine.EvaluateSite("example.com", At(17)).Allowed);
    }

    [Fact]
    public void A_parents_own_rule_wins()
    {
        var config = SiteRules.Set(Config(Group.Always), "adult.example", Group.Always);
        Assert.True(Engine(config).EvaluateSite("adult.example", At(12)).Allowed);
        config = SiteRules.Set(Config(Group.Always), "arcade.example", Group.Blocked);
        Assert.False(Engine(config).EvaluateSite("arcade.example", At(17)).Allowed);
    }

    [Fact]
    public void Free_time_opens_games_but_not_porn()
    {
        var engine = Engine(Config(), With(OverrideKind.FreeTime));
        Assert.True(engine.EvaluateSite("arcade.example", At(12)).Allowed);
        Assert.True(engine.EvaluateSite("example.com", At(12)).Allowed);
        Assert.False(engine.EvaluateSite("adult.example", At(12)).Allowed);
    }

    [Fact]
    public void Blocking_a_site_by_hand_keeps_it_blocked_in_free_time()
    {
        var config = SiteRules.Set(SiteRules.Set(Config(), "adult.example", Group.Blocked), "arcade.example", Group.Blocked);
        var free = With(OverrideKind.FreeTime);
        Assert.False(Engine(config, free).EvaluateSite("www.adult.example", At(12)).Allowed);
        Assert.True(Engine(config, free).EvaluateSite("arcade.example", At(12)).Allowed);
        Assert.Contains("adult.example", SitePolicy.Build(config, free, At(12), Utc, Lists).Blocklist);

        var rule = Engine(config).MatchSite("adult.example")!.Id;
        var both = free with { Overrides = free.Overrides.Append(new Override { Kind = OverrideKind.UnlockItem, RuleId = rule, Until = At(23) }).ToList() };
        Assert.True(Engine(config, both).EvaluateSite("adult.example", At(12)).Allowed);
        Assert.DoesNotContain("adult.example", SitePolicy.Build(config, both, At(12), Utc, Lists).Blocklist);
    }

    [Fact]
    public void A_site_listed_only_in_part_goes_by_that_part()
    {
        var lists = new SiteLists(new Dictionary<string, ulong[]> { ["games"] = List("arcade.shared.example") });
        Assert.Equal("arcade.shared.example", lists.SiteFor("level1.arcade.shared.example"));
        Assert.Equal("shared.example", lists.SiteFor("www2.shared.example"));

        var seen = new SeenSitesTracker();
        seen.Observe("level1.arcade.shared.example/play", At(17), lists);
        var opened = seen.Snapshot(At(17)).Select(s => s.Site).ToList();
        Assert.Equal(new[] { "arcade.shared.example" }, opened);
        Assert.Contains("arcade.shared.example", SitePolicy.Build(Config(), new(), At(17), Utc, lists, opened).Allowlist);

        var blocked = new RuleEngine(Config(), new(), Utc, lists).EvaluateSite("level1.arcade.shared.example", At(12));
        Assert.Equal("site:arcade.shared.example", blocked.Rule!.Id);
    }

    [Fact]
    public void Mistakes_in_a_list_are_left_out()
    {
        var lists = new SiteLists(new Dictionary<string, ulong[]> { ["porn"] = List("adult.example", "com", "co.uk", "google.com", "bbc.co.uk", "sites.google.com") });
        Assert.Null(lists.Find("example.com"));
        Assert.Null(lists.Find("shop.co.uk"));
        Assert.Null(lists.Find("bbc.co.uk"));
        Assert.Null(lists.Find("google.com"));
        Assert.NotNull(lists.Find("sites.google.com"));
    }

    [Theory]
    [InlineData("93.184.215.14", true)]
    [InlineData("2606:2800:21f:cb07::1", true)]
    [InlineData("172.32.0.1", true)]
    [InlineData("127.0.0.2", false)]
    [InlineData("::ffff:127.0.0.2", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("10.0.0.1", false)]
    [InlineData("172.16.5.5", false)]
    [InlineData("169.254.1.1", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("::", false)]
    [InlineData("::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fd00::1", false)]
    public void The_checker_only_connects_to_the_internet(string address, bool expected) =>
        Assert.Equal(expected, SiteChecker.IsOnTheInternet(IPAddress.Parse(address)));

    [Fact]
    public void Allowing_one_site_does_not_allow_its_group()
    {
        var blocked = Engine(Config(Group.Always)).EvaluateSite("www.adult.example", At(12));
        Assert.Equal("site:adult.example", blocked.Rule!.Id);
        var engine = Engine(Config(Group.Always), With(OverrideKind.UnlockItem, blocked.Rule.Id));
        Assert.True(engine.EvaluateSite("adult.example", At(12)).Allowed);
        Assert.False(engine.EvaluateSite("other.xxx", At(12)).Allowed);
    }

    [Fact]
    public void Pictures_and_videos_go_with_the_site_they_belong_to()
    {
        var config = Config(Group.Always);
        Assert.False(Engine(config).EvaluateSite("r1.googlevideo.com", At(12)).Allowed);
        Assert.True(Engine(SiteRules.Set(config, "youtube.com", Group.Always)).EvaluateSite("r1.googlevideo.com", At(12)).Allowed);
        Assert.True(Engine(config).EvaluateSite("t1.rbxcdn.com", At(17)).Allowed);
    }

    [Fact]
    public void A_parent_can_change_a_group()
    {
        var config = SiteRules.Set(Config(Group.Always), "group:social", Group.Always);
        Assert.True(Engine(config).EvaluateSite("chat.example", At(12)).Allowed);
        config = SiteRules.Set(config, "group:social", Group.Scheduled, "games");
        Assert.False(Engine(config).EvaluateSite("chat.example", At(12)).Allowed);
        Assert.True(Engine(config).EvaluateSite("chat.example", At(17)).Allowed);
        Assert.Throws<ArgumentException>(() => SiteRules.Set(config, "group:social", Group.Scheduled, "nothing"));
        Assert.Single(config.SiteLists);

        // Losing its times blocks it, the same as an app.
        config = AppGroups.Delete(config, "games");
        Assert.False(Engine(config).EvaluateSite("chat.example", At(17)).Allowed);
        Assert.Equal(Group.Blocked, SiteListGroups.Summarise(config, Lists).Single(g => g.Id == "group:social").Group);
    }

    [Fact]
    public void The_browser_checks_lists_only_when_needed()
    {
        SitePolicy Build(LimiterConfig c, LimiterState? s = null, int hour = 12, params string[] opened) => SitePolicy.Build(c, s ?? new(), At(hour), Utc, Lists, opened);

        Assert.False(Build(Config()).ChecksLists); // Everything unlisted is blocked anyway.
        Assert.True(Build(Config(Group.Always)).ChecksLists);
        var free = Build(Config(), With(OverrideKind.FreeTime), 12, "adult.example", "arcade.example");
        Assert.True(free.ChecksLists);
        Assert.Equal(new[] { "adult.example" }, free.Blocklist.Except(SafeSearch.OtherAddresses).Where(s => !SafeSearch.NotCovered.Any(d => SiteNames.IsUnder(SiteNames.HostOf(s), d))));
        Assert.True(SitePolicy.Build(Config(), With(OverrideKind.FreeTime), At(12), Utc).IsNone); // No lists yet.

        Assert.Contains("arcade.example", Build(Config(), null, 17, "arcade.example", "example.com").Allowlist);
        Assert.DoesNotContain("example.com", Build(Config(), null, 17, "arcade.example", "example.com").Allowlist);
        Assert.Contains("arcade.example", Build(Config(Group.Always), null, 12, "arcade.example").Blocklist);
    }

    [Fact]
    public void Opened_sites_say_which_group_they_are_in()
    {
        var seen = new SeenSitesTracker();
        seen.Observe("arcade.example", At(12));
        seen.Observe("example.com", At(12));
        var sites = seen.Summarise(Config(), At(12), Lists).Where(s => s.RuleId is null).ToList();
        Assert.Equal(("Online games", "Games"), (sites.Single(s => s.Site == "arcade.example").ListName, sites.Single(s => s.Site == "arcade.example").GroupName));
        Assert.Null(sites.Single(s => s.Site == "example.com").ListName);
    }

    [Fact]
    public void The_script_stays_small_enough_for_the_browsers()
    {
        var many = new SiteLists(new Dictionary<string, ulong[]>
        {
            ["porn"] = Enumerable.Range(0, 520_000).Select(i => SiteLists.KeyOf($"site{i}.example")).Order().ToArray(),
        });
        var ruled = Enumerable.Range(0, SiteRules.MaxDomains).Select(i => $"a-rather-long-website-name-{i}.example.co.uk");
        Assert.InRange(many.Script(ruled, 12345).Length, 900_000, 1_048_000);
        Assert.True(many.MightHave("www.site77.example"));
        var wrong = Enumerable.Range(0, 20_000).Count(i => many.MightHave($"other{i}"));
        Assert.InRange(wrong, 0, 300);
    }

    // ---------- The checker ----------

    private static async Task<string> SendAsync(int port, string request)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(request));
        using var reader = new StreamReader(client.GetStream());
        return await reader.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static SiteChecker Checker() => new(
        host => host switch { "adult.example" => Decision.Block("Porn websites are blocked", null), "localhost" => Decision.Allow("", null), _ => null },
        port => $"script for {port}");

    [Fact]
    public async Task The_checker_hands_out_the_script_only_at_its_own_address()
    {
        using var checker = Checker();
        var path = new Uri(checker.ScriptUrl("v1")).AbsolutePath;
        Assert.EndsWith($"script for {checker.Port}", await SendAsync(checker.Port, $"GET {path} HTTP/1.1\r\nHost: x\r\n\r\n"));
        Assert.StartsWith("HTTP/1.1 400", await SendAsync(checker.Port, "GET /other HTTP/1.1\r\nHost: x\r\n\r\n"));
    }

    [Fact]
    public async Task The_checker_refuses_blocked_sites_and_ones_it_was_not_asked_about()
    {
        using var checker = Checker();
        Assert.StartsWith("HTTP/1.1 403", await SendAsync(checker.Port, "CONNECT adult.example:443 HTTP/1.1\r\n\r\n"));
        var page = await SendAsync(checker.Port, "GET http://adult.example/ HTTP/1.1\r\n\r\n");
        Assert.Contains("<title>adult.example</title>", page);
        Assert.Contains("Porn websites are blocked", page);
        Assert.StartsWith("HTTP/1.1 400", await SendAsync(checker.Port, "CONNECT example.com:443 HTTP/1.1\r\n\r\n"));
    }

    [Fact]
    public async Task The_checker_never_reaches_services_on_this_pc()
    {
        using var checker = Checker();
        Assert.StartsWith("HTTP/1.1 502", await SendAsync(checker.Port, $"CONNECT localhost:{checker.Port} HTTP/1.1\r\n\r\n"));
    }
}
