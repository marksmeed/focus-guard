using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class ModeLineTests
{
    // Monday 21 Dec 2026, UTC.
    private static DateTimeOffset At(int hour, int minute = 0) => new(2026, 12, 21, hour, minute, 0, TimeSpan.Zero);
    private static readonly List<DayOfWeek> EveryDay = Enum.GetValues<DayOfWeek>().ToList();

    private static AppGroup Group(string name, int from, int to, bool always = false) => new()
    {
        Id = name.ToLowerInvariant(), Name = name, AlwaysAllowed = always,
        Schedule = new() { new() { Days = EveryDay, Start = new TimeOnly(from, 0), End = new TimeOnly(to, 0) } },
    };

    [Fact]
    public void HomeworkModeStartingByItselfCounts()
    {
        bool Homework(DateTimeOffset t) => t >= At(16) && t < At(18);
        var groups = new[] { Group("Games", 16, 20) };
        Assert.Equal(At(18), Assert.Single(ModeLine.Closed(groups, At(10), TimeZoneInfo.Utc, homework: Homework)).OpensAt);
        Assert.Equal("homework at 16:00", ModeLine.Next(groups, At(10), TimeZoneInfo.Utc, homework: Homework)!.Text("16:00"));
        Assert.Equal(new NextChange("Games", false, At(20)), ModeLine.Next(groups, At(19), TimeZoneInfo.Utc, homework: Homework));
    }

    [Fact]
    public void AClosedGroupSaysWhenItOpensToday()
    {
        var closed = ModeLine.Closed(new[] { Group("Games", 16, 20) }, At(10), TimeZoneInfo.Utc);
        Assert.Equal("Games", Assert.Single(closed).Name);
        Assert.Equal(At(16), closed[0].OpensAt);
    }

    [Fact]
    public void AfterItsTimesItIsClosedForTheRestOfToday()
    {
        var closed = ModeLine.Closed(new[] { Group("Games", 16, 20) }, At(21), TimeZoneInfo.Utc);
        Assert.Null(Assert.Single(closed).OpensAt);
    }

    [Fact]
    public void OpenAndAlwaysAllowedGroupsAreNotClosed()
    {
        Assert.Empty(ModeLine.Closed(new[] { Group("Games", 16, 20), Group("Utilities", 0, 1, always: true) }, At(17), TimeZoneInfo.Utc));
    }

    [Fact]
    public void AGroupWhoseLimitIsUsedUpIsClosedForTheRestOfTodayAndLeftOutOfNext()
    {
        var groups = new[] { Group("Games", 9, 20), Group("Videos", 16, 20) };
        bool usedUp(AppGroup g) => g.Name == "Games";
        var closed = ModeLine.Closed(groups, At(10), TimeZoneInfo.Utc, usedUp);
        Assert.Equal(new[] { "Games", "Videos" }, closed.Select(c => c.Name));
        Assert.Null(closed[0].OpensAt);
        Assert.Equal("Videos", ModeLine.Next(groups, At(10), TimeZoneInfo.Utc, usedUp)?.Name);
    }

    [Fact]
    public void NextIsTheFirstChangeLaterToday()
    {
        var groups = new[] { Group("Games", 16, 20), Group("Videos", 12, 18) };
        var next = ModeLine.Next(groups, At(10), TimeZoneInfo.Utc);
        Assert.Equal(new NextChange("Videos", true, At(12)), next);
        Assert.Equal("Videos times at 12:00", next!.Text("12:00"));
        Assert.Equal(new NextChange("Videos", false, At(18)), ModeLine.Next(groups, At(17), TimeZoneInfo.Utc));
        Assert.Null(ModeLine.Next(groups, At(21), TimeZoneInfo.Utc));
    }

    [Fact]
    public void ListsNamesTheWayTheyAreSaid()
    {
        Assert.Equal("Games", ModeLine.List(new[] { "Games" }));
        Assert.Equal("Games and Videos", ModeLine.List(new[] { "Games", "Videos" }));
        Assert.Equal("Games, Videos and Social", ModeLine.List(new[] { "Games", "Videos", "Social" }));
    }
}
