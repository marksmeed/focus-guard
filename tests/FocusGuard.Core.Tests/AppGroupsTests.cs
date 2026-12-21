using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class AppGroupsTests
{
    // Monday 21 Dec 2026, UTC (tests use the UTC zone).
    private static DateTimeOffset At(int hour, int minute = 0, int day = 21) => new(2026, 12, day, hour, minute, 0, TimeSpan.Zero);

    private static Rule Game(string id, string? groupId = null, List<ScheduleWindow>? own = null) => new()
    {
        Id = id, Name = id, Group = Group.Scheduled, ExeNames = new() { id + ".exe" }, GroupId = groupId, Schedule = own ?? new(),
    };

    [Fact]
    public void OlderConfigGetsStarterGroupsAndKeepsItsGameTimes()
    {
        var own = new List<ScheduleWindow> { new() { Days = new() { DayOfWeek.Monday }, Start = new TimeOnly(18, 0), End = new TimeOnly(19, 0) } };
        var config = new LimiterConfig { Rules = new() { Game("mc", own: own) } };
        var next = AppGroups.Ensure(config);
        Assert.Equal(new[] { "games", "videos", "social" }, next.Groups.Select(g => g.Id));
        Assert.Equal("games", next.Rules[0].GroupId);
        Assert.Equal(new TimeOnly(18, 0), next.Groups[0].Schedule[0].Start);
        Assert.Same(next, AppGroups.Ensure(next)); // Nothing more to do the second time.
    }

    [Fact]
    public void AppsFollowTheirGroupsTimes()
    {
        var config = AppGroups.Ensure(new LimiterConfig { Rules = new() { Game("mc", "games") } });
        var games = config.Groups[0] with
        {
            Schedule = new() { new() { Days = new() { DayOfWeek.Monday }, Start = new TimeOnly(16, 0), End = new TimeOnly(17, 0) } },
        };
        config = AppGroups.Save(config, games).Config;
        var engine = new RuleEngine(config, new LimiterState(), TimeZoneInfo.Utc);
        var rule = config.Rules[0];
        Assert.True(engine.Evaluate(rule, At(16, 30)).Allowed);
        var blocked = engine.Evaluate(rule, At(17, 30));
        Assert.False(blocked.Allowed);
        Assert.Equal("Outside Games time", blocked.Reason);
        Assert.Equal(At(16, 0, 28), blocked.NextAllowedAt);
    }

    [Fact]
    public void MovingAnAppToSetTimesPutsItInTheChosenGroup()
    {
        var config = AppGroups.Ensure(new LimiterConfig());
        config = RuleEditor.SetAppGroup(config, @"C:\Games\Space.exe", Group.Scheduled, "Space Quest", "videos");
        Assert.Equal("videos", config.Rules[0].GroupId);
        config = RuleEditor.SetAppGroup(config, @"C:\Games\Space.exe", Group.Blocked);
        Assert.Null(config.Rules[0].GroupId);
        config = RuleEditor.SetAppGroup(config, @"C:\Games\Space.exe", Group.Scheduled);
        Assert.Equal("games", config.Rules[0].GroupId);
    }

    [Fact]
    public void NewGroupsGetAnIdAndNamesMustBeUnique()
    {
        var config = AppGroups.Ensure(new LimiterConfig());
        var (next, id) = AppGroups.Save(config, new AppGroup { Name = "Minecraft only", Schedule = AppGroups.StarterSchedule() });
        Assert.Equal("minecraft-only", id);
        Assert.Equal(4, next.Groups.Count);
        Assert.Throws<ArgumentException>(() => AppGroups.Save(next, new AppGroup { Name = "games" }));
    }

    [Fact]
    public void DeletingAGroupBlocksItsApps()
    {
        var config = AppGroups.Ensure(new LimiterConfig { Rules = new() { Game("yt", "videos") } });
        config = AppGroups.Delete(config, "videos");
        Assert.DoesNotContain(config.Groups, g => g.Id == "videos");
        Assert.Equal(Group.Blocked, config.Rules[0].Group);
        Assert.Null(config.Rules[0].GroupId);
    }
}
