using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class HomeworkGroupTests
{
    // Monday 21 Dec 2026, UTC. Videos allowed 16:00-20:00 with a 1 hour limit.
    private static DateTimeOffset At(int hour, int minute = 0) => new(2026, 12, 21, hour, minute, 0, TimeSpan.Zero);
    private static readonly Override Homework = new() { Kind = OverrideKind.HomeworkMode, Until = At(23) };

    private static (LimiterConfig Config, Rule Rule) Setup(bool? inHomework, bool always = false)
    {
        var config = AppGroups.Ensure(new LimiterConfig
        {
            Rules = new() { new Rule { Id = "yt", Name = "YouTube", Group = Group.Scheduled, ExeNames = new() { "yt.exe" }, GroupId = "games" } },
        });
        var group = config.Groups[0] with
        {
            Schedule = new() { new() { Days = Enum.GetValues<DayOfWeek>().ToList(), Start = new TimeOnly(16, 0), End = new TimeOnly(20, 0) } },
            DailyLimitMinutes = 60,
            AllowInHomework = inHomework,
            AlwaysAllowed = always,
        };
        config = AppGroups.Save(config, group).Config;
        return (config, config.Rules[0]);
    }

    private static LimiterState State(int usedMinutes, params Override[] overrides) => new()
    {
        Overrides = overrides.ToList(),
        Usage = new GroupUsage { Day = "2026-12-21", Seconds = new() { ["games"] = usedMinutes * 60 } },
    };

    [Fact]
    public void AGroupAllowedForHomeworkWorksInHomeworkModeOutsideItsTimes()
    {
        var (config, rule) = Setup(inHomework: true);
        var engine = new RuleEngine(config, State(0, Homework), TimeZoneInfo.Utc);
        Assert.True(engine.Evaluate(rule, At(10)).Allowed);
        // Without homework mode its times still apply.
        Assert.False(new RuleEngine(config, State(0), TimeZoneInfo.Utc).Evaluate(rule, At(10)).Allowed);
    }

    [Fact]
    public void HomeworkTimeCountsButDoesNotClose()
    {
        var (config, rule) = Setup(inHomework: true);
        var engine = new RuleEngine(config, State(90, Homework), TimeZoneInfo.Utc);
        Assert.True(engine.Evaluate(rule, At(17)).Allowed);
        Assert.Equal("games", engine.GroupUsingTime(rule, At(10))?.Id);
        Assert.False(new RuleEngine(config, State(90), TimeZoneInfo.Utc).Evaluate(rule, At(17)).Allowed);
    }

    [Fact]
    public void OtherGroupsStayClosedInHomeworkMode()
    {
        var (config, rule) = Setup(inHomework: false);
        Assert.False(new RuleEngine(config, State(0, Homework), TimeZoneInfo.Utc).Evaluate(rule, At(17)).Allowed);
        Assert.False(new RuleEngine(config, State(0, Homework), TimeZoneInfo.Utc).Evaluate(rule, At(17)).Allowed);
    }

    [Fact]
    public void AlwaysAllowedGroupsSavedBeforeThisWorkInHomeworkMode()
    {
        var (config, rule) = Setup(inHomework: null, always: true);
        Assert.True(config.Groups[0].InHomework);
        Assert.True(new RuleEngine(config, State(0, Homework), TimeZoneInfo.Utc).Evaluate(rule, At(10)).Allowed);
    }

    [Fact]
    public void AnAlwaysAllowedGroupCanBeClosedForHomework()
    {
        var (config, rule) = Setup(inHomework: false, always: true);
        Assert.True(new RuleEngine(config, State(0), TimeZoneInfo.Utc).Evaluate(rule, At(10)).Allowed);
        Assert.False(new RuleEngine(config, State(0, Homework), TimeZoneInfo.Utc).Evaluate(rule, At(10)).Allowed);
    }

    [Fact]
    public void FreeTimeDoesNotCount()
    {
        var (config, rule) = Setup(inHomework: true);
        var engine = new RuleEngine(config, State(0, new Override { Kind = OverrideKind.FreeTime, Until = At(23) }), TimeZoneInfo.Utc);
        Assert.Null(engine.GroupUsingTime(rule, At(17)));
    }
}
