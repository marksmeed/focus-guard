using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class DailyLimitTests
{
    // Monday 21 Dec 2026, UTC. Games allowed every day 16:00-20:00 with a 1 hour daily limit.
    private static DateTimeOffset At(int hour, int minute = 0, int day = 21) => new(2026, 12, day, hour, minute, 0, TimeSpan.Zero);

    private static readonly List<DayOfWeek> EveryDay = Enum.GetValues<DayOfWeek>().ToList();

    private static (LimiterConfig Config, Rule Rule) Setup(int? limit = 60)
    {
        var config = AppGroups.Ensure(new LimiterConfig
        {
            Rules = new() { new Rule { Id = "mc", Name = "Minecraft", Group = Group.Scheduled, ExeNames = new() { "mc.exe" }, GroupId = "games" } },
        });
        var games = config.Groups[0] with
        {
            Schedule = new() { new() { Days = EveryDay, Start = new TimeOnly(16, 0), End = new TimeOnly(20, 0) } },
            DailyLimitMinutes = limit,
        };
        config = AppGroups.Save(config, games).Config;
        return (config, config.Rules[0]);
    }

    private static LimiterState Used(int minutes, string day = "2026-12-21") =>
        new() { Usage = new GroupUsage { Day = day, Seconds = new() { ["games"] = minutes * 60 } } };

    [Fact]
    public void AllowedUntilTheLimitIsUsed()
    {
        var (config, rule) = Setup();
        Assert.True(new RuleEngine(config, Used(59), TimeZoneInfo.Utc).Evaluate(rule, At(17)).Allowed);
        var blocked = new RuleEngine(config, Used(60), TimeZoneInfo.Utc).Evaluate(rule, At(17));
        Assert.False(blocked.Allowed);
        Assert.Equal("Games limit reached for today", blocked.Reason);
        Assert.Equal(At(16, 0, 22), blocked.NextAllowedAt); // Tomorrow's times, not later today.
    }

    [Fact]
    public void YesterdaysUsageDoesNotCount()
    {
        var (config, rule) = Setup();
        var engine = new RuleEngine(config, Used(120, "2026-12-20"), TimeZoneInfo.Utc);
        Assert.True(engine.Evaluate(rule, At(17)).Allowed);
        Assert.Equal(0, engine.UsedSeconds("games", At(17)));
    }

    [Fact]
    public void NoLimitMeansOnlyTheTimesMatter()
    {
        var (config, rule) = Setup(limit: null);
        Assert.True(new RuleEngine(config, Used(500), TimeZoneInfo.Utc).Evaluate(rule, At(19)).Allowed);
    }

    [Fact]
    public void WarnsBeforeTheLimitRunsOut()
    {
        var (config, rule) = Setup();
        var engine = new RuleEngine(config, Used(57), TimeZoneInfo.Utc);
        Assert.Equal(At(17, 3), engine.AllowedUntil(rule, At(17), TimeSpan.FromMinutes(5)));
        Assert.Null(new RuleEngine(config, Used(10), TimeZoneInfo.Utc).AllowedUntil(rule, At(17), TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void FreeTimeAndUnlocksDoNotCountOrStopAtTheLimit()
    {
        var (config, rule) = Setup();
        var state = Used(60) with { Overrides = new() { new Override { Kind = OverrideKind.UnlockItem, RuleId = "mc", Until = At(18) } } };
        var engine = new RuleEngine(config, state, TimeZoneInfo.Utc);
        Assert.True(engine.Evaluate(rule, At(17)).Allowed);
        Assert.Null(engine.GroupUsingTime(rule, At(17)));
        Assert.False(engine.Evaluate(rule, At(18, 1)).Allowed); // Limit applies again when the unlock ends.

        var normal = new RuleEngine(config, Used(10), TimeZoneInfo.Utc);
        Assert.Equal("games", normal.GroupUsingTime(rule, At(17))?.Id);
        Assert.Null(normal.GroupUsingTime(rule, At(21))); // Outside its times nothing counts.
    }

    [Fact]
    public void LimitMustBeWithinADay()
    {
        var (config, _) = Setup();
        Assert.Throws<ArgumentException>(() => AppGroups.Save(config, config.Groups[0] with { DailyLimitMinutes = 2000 }));
    }
}
