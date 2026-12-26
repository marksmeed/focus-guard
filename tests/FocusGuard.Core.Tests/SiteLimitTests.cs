using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class SiteLimitTests
{
    // Monday 21 Dec 2026, UTC.
    private static DateTimeOffset At(int hour, int minute = 0, int day = 21) => new(2026, 12, day, hour, minute, 0, TimeSpan.Zero);
    private static readonly List<DayOfWeek> EveryDay = Enum.GetValues<DayOfWeek>().ToList();

    private static LimiterConfig Config(params SiteLimit[] limits)
    {
        var config = new LimiterConfig
        {
            Enabled = true, WebsitesOn = true, SafeSearchOn = false,
            Groups = new() { new() { Id = "videos", Name = "Videos", Schedule = new() { new() { Days = EveryDay, Start = new(16, 0), End = new(20, 0) } } } },
            Rules = new()
            {
                new() { Id = "yt", Name = "YouTube", Kind = RuleKind.Site, Group = Group.Scheduled, GroupId = "videos", Domains = new() { "youtube.com", "youtu.be" } },
                new() { Id = "music", Name = "YouTube Music", Kind = RuleKind.Site, Group = Group.Always, Domains = new() { "music.youtube.com" } },
                new() { Id = "bbc", Name = "BBC", Kind = RuleKind.Site, Group = Group.Always, Domains = new() { "bbc.co.uk" } },
            },
        };
        foreach (var l in limits) config = SiteLimits.Save(config, l, out _);
        return config;
    }

    private static SiteLimit Limit(string site, int? minutes = 30, int? weekend = null) => new() { Site = site, DailyLimitMinutes = minutes, WeekendLimitMinutes = weekend };
    private static LimiterState Used(string site, int minutes, params Override[] overrides) =>
        new() { Usage = new() { Day = "2026-12-21", Seconds = new() { [SiteLimit.UsageKey(site)] = minutes * 60 } }, Overrides = overrides.ToList() };
    private static Override Unlock(string id, DateTimeOffset until) => new() { Kind = OverrideKind.UnlockItem, RuleId = id, Until = until };
    private static RuleEngine Engine(LimiterConfig config, LimiterState? state = null) => new(config, state ?? new(), TimeZoneInfo.Utc);

    [Fact]
    public void A_website_closes_for_the_day_when_its_time_is_used()
    {
        var config = Config(Limit("youtube.com"));
        Assert.True(Engine(config, Used("youtube.com", 29)).EvaluateSite("youtube.com", At(17)).Allowed);
        var used = Engine(config, Used("youtube.com", 30));
        var closed = used.EvaluateSite("m.youtube.com/watch", At(17));
        Assert.False(closed.Allowed);
        Assert.Equal("YouTube limit reached for today", closed.Reason);
        Assert.Equal(At(16, 0, 22), closed.NextAllowedAt);
        Assert.False(used.EvaluateSite("youtu.be", At(17)).Allowed); // The rule's other website too.
        Assert.True(used.EvaluateSite("music.youtube.com", At(17)).Allowed); // It has a rule of its own.
        Assert.True(used.EvaluateSite("youtube.com", At(17, 0, 22)).Allowed);
        // Outside its times it opens when tomorrow's start, not later today.
        Assert.Equal(At(16, 0, 22), used.EvaluateSite("youtube.com", At(12)).NextAllowedAt);
    }

    [Fact]
    public void It_counts_for_a_website_that_is_always_allowed_and_for_one_on_no_list()
    {
        var config = Config(Limit("https://www.bbc.co.uk/news"), Limit("play.example.com")) with { SiteDefaultGroup = Group.Always };
        Assert.Equal(new[] { "bbc.co.uk", "example.com" }, config.SiteLimits.Select(l => l.Site));
        Assert.Equal(At(0, 0, 22), Engine(config, Used("bbc.co.uk", 30)).EvaluateSite("bbc.co.uk/news", At(9)).NextAllowedAt);
        var used = Engine(config, Used("example.com", 30));
        Assert.False(used.EvaluateSite("www.example.com", At(9)).Allowed);
        Assert.True(used.EvaluateSite("example.org", At(9)).Allowed);
    }

    [Fact]
    public void Weekends_and_holidays_have_their_own_limit()
    {
        var config = Config(Limit("bbc.co.uk", 30, 60)) with { SpecialDays = new() { new() { Name = "Break", From = new(2026, 12, 22), To = new(2026, 12, 22) } } };
        var limit = config.SiteLimits[0];
        Assert.Equal(new int?[] { 30, 60, 60 }, new[] { 21, 22, 26 }.Select(d => Engine(config).LimitToday(limit, At(9, 0, d))));
        Assert.Null(Engine(config).LimitToday(limit with { WeekendLimitMinutes = 0 }, At(9, 0, 26)));
    }

    [Fact]
    public void A_parents_unlock_and_free_time_win_and_dont_use_the_time()
    {
        var config = Config(Limit("bbc.co.uk"), Limit("example.com")) with { SiteDefaultGroup = Group.Always };
        foreach (var o in new[] { Unlock("bbc", At(18)), new Override { Kind = OverrideKind.FreeTime, Until = At(18) } })
        {
            var engine = Engine(config, Used("bbc.co.uk", 30, o));
            var open = engine.EvaluateSite("bbc.co.uk", At(17));
            Assert.True(open.Allowed);
            Assert.Empty(engine.SiteLimitsUsing("bbc.co.uk", open, At(17)));
            Assert.False(engine.EvaluateSite("bbc.co.uk", At(18)).Allowed);
        }
        Assert.True(Engine(config, Used("example.com", 30, Unlock("site:example.com", At(18)))).EvaluateSite("www.example.com", At(17)).Allowed);
    }

    [Fact]
    public void Homework_mode_counts_the_time_but_doesnt_close_what_it_allows()
    {
        var config = Config(Limit("bbc.co.uk"));
        var engine = Engine(config, Used("bbc.co.uk", 30, new Override { Kind = OverrideKind.HomeworkMode, Until = At(18) }));
        var open = engine.EvaluateSite("bbc.co.uk", At(17));
        Assert.True(open.Allowed);
        Assert.Equal("site:bbc.co.uk", Assert.Single(engine.SiteLimitsUsing("bbc.co.uk", open, At(17))));
        Assert.Equal(At(18), engine.SiteAllowedUntil("bbc.co.uk", At(17, 58), TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void The_child_is_warned_before_it_is_used_up()
    {
        var engine = Engine(Config(Limit("bbc.co.uk")), Used("bbc.co.uk", 27));
        Assert.Equal(At(9, 3), engine.SiteAllowedUntil("bbc.co.uk", At(9), TimeSpan.FromMinutes(5)));
        var scan = new SiteWatch().Check(engine, new[] { "bbc.co.uk", "youtube.com" }, At(9), _ => null, (_, _) => false);
        Assert.Equal(new[] { "site:bbc.co.uk" }, scan.GroupsInUse);
        Assert.Equal("BBC", Assert.Single(scan.ClosingSoon).ItemName);
    }

    [Fact]
    public void The_browsers_are_told_to_block_it()
    {
        var config = Config(Limit("youtube.com"), Limit("example.com")) with { SiteDefaultGroup = Group.Always };
        SitePolicy Policy(string site, int minutes) => SitePolicy.Build(config, Used(site, minutes), At(17), TimeZoneInfo.Utc);
        Assert.DoesNotContain("youtube.com", Policy("youtube.com", 29).Blocklist);
        Assert.Contains("youtube.com", Policy("youtube.com", 30).Blocklist);
        Assert.Contains("youtu.be", Policy("youtube.com", 30).Blocklist);
        Assert.Contains("example.com", Policy("example.com", 30).Blocklist);
        Assert.DoesNotContain("example.com", Policy("example.com", 10).Blocklist);
    }

    [Fact]
    public void Nothing_is_limited_while_website_rules_are_off()
    {
        var engine = Engine(Config(Limit("bbc.co.uk")) with { WebsitesOn = false }, Used("bbc.co.uk", 30));
        Assert.True(engine.EvaluateSite("bbc.co.uk", At(17)).Allowed);
    }

    [Fact]
    public void Saving_again_changes_the_limit_and_removing_takes_it_out()
    {
        var config = SiteLimits.Save(Config(Limit("youtube.com")), Limit("youtu.be", 45), out var saved);
        Assert.Equal(("youtube.com", "YouTube"), (saved.Site, saved.Name));
        Assert.Equal(45, Assert.Single(config.SiteLimits).DailyLimitMinutes);
        Assert.Empty(SiteLimits.Remove(config, "youtube.com").SiteLimits);
        Assert.Throws<ArgumentException>(() => SiteLimits.Remove(config, "bbc.co.uk"));
        Assert.Throws<ArgumentException>(() => SiteLimits.Save(config, Limit("not a website"), out _));
        Assert.Throws<ArgumentException>(() => SiteLimits.Save(config, Limit("bbc.co.uk", null), out _));
        Assert.Throws<ArgumentException>(() => SiteLimits.Save(config, Limit("bbc.co.uk", 1441), out _));
    }

    [Fact]
    public void An_entry_in_Activity_leads_to_the_limit()
    {
        var status = new StatusInfo { SiteLimits = Config(Limit("youtube.com")).SiteLimits };
        var reached = new ActivityEntry(At(17), ActivityType.LimitReached, "YouTube", Site: true);
        Assert.Equal(SettingPage.WebsiteTime, Assert.Single(ActivityPlaces.For(reached, status)).Page);
        var closed = new ActivityEntry(At(17), ActivityType.Blocked, "YouTube", "YouTube limit reached for today. It's on the Parent panel's Websites page", Site: true);
        Assert.Equal(SettingPage.WebsiteTime, ActivityPlaces.For(closed, status)[0].Page);
    }

    [Fact]
    public void An_always_allowed_website_can_be_asked_for_once_it_has_a_limit()
    {
        var youTube = new SiteLimitToday("youtube.com", "YouTube", 30, 0) { RuleId = "yt" };
        var status = new StatusInfo { WebsitesOn = true, SiteLimitsToday = new() { youTube }, Rules = new() { new RuleSummary("yt", "YouTube", RuleKind.Site, Group.Always) } };
        Assert.Equal(youTube, Assert.Single(status.OnlyLimited()));
        Assert.Empty((status with { Rules = new() { new RuleSummary("yt", "YouTube", RuleKind.Site, Group.Blocked) } }).OnlyLimited()); // On the list already.
        Assert.Empty((status with { SiteLimitsToday = new() { youTube with { LimitMinutes = null } } }).OnlyLimited()); // No limit today.
        Assert.Empty((status with { WebsitesOn = false }).OnlyLimited());
    }

    [Fact]
    public void A_website_with_no_rule_is_limited_at_all_its_addresses()
    {
        var config = SiteLimits.Save(Config() with { Rules = new(), SiteLimits = new() }, Limit("youtu.be", 30), out var saved);
        Assert.Equal(("youtube.com", "YouTube"), (saved.Site, saved.Name));
        var engine = new RuleEngine(config with { SiteDefaultGroup = Group.Always }, new() { Usage = new() { Day = "2026-12-21", Seconds = new() { ["site:youtube.com"] = 1800 } } }, TimeZoneInfo.Utc);
        Assert.All(new[] { "youtube.com", "youtu.be/abc", "www.youtube-nocookie.com/embed/x" }, page => Assert.False(engine.EvaluateSite(page, At(17)).Allowed));
        Assert.True(engine.EvaluateSite("example.com", At(17)).Allowed);
    }
}
