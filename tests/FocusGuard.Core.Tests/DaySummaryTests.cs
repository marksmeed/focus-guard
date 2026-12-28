using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

/// <summary>The page a child opens from the shield icon, and holidays, which both go by the day's times.</summary>
public class DaySummaryTests
{
    // Wednesday 23 Dec 2026, UTC.
    private static DateTimeOffset At(int hour, int minute = 0, int day = 23) => new(2026, 12, day, hour, minute, 0, TimeSpan.Zero);
    private static readonly List<DayOfWeek> EveryDay = Enum.GetValues<DayOfWeek>().ToList();
    private static readonly List<DayOfWeek> Weekdays = EveryDay.Where(d => d is not (DayOfWeek.Saturday or DayOfWeek.Sunday)).ToList();
    private static ScheduleWindow Window(List<DayOfWeek> days, int from, int to, int minute = 0) => new() { Days = days, Start = new(from, 0), End = new(to, minute) };

    private static LimiterConfig Config() => new()
    {
        Enabled = true,
        Groups = new()
        {
            new() { Id = "games", Name = "Games", DailyLimitMinutes = 90, WeekendLimitMinutes = 180, Schedule = new() { Window(Weekdays, 16, 19, 30), Window(new() { DayOfWeek.Saturday, DayOfWeek.Sunday }, 9, 20) } },
            new() { Id = "social", Name = "Social", Schedule = new() { Window(EveryDay, 16, 20) } },
            new() { Id = "tools", Name = "Utilities", AlwaysAllowed = true },
        },
        Homework = new() { On = true, Schedule = new() { Window(Weekdays, 17, 18) } },
        PcHours = new() { On = true, Schedule = new() { new() { Days = EveryDay, Start = new(7, 30), End = new(20, 30) } } },
        Rules = new() { new() { Id = "secret", Name = "Secret Game", Group = Group.Blocked }, new() { Id = "mine", Name = "Minecraft", Group = Group.Scheduled, GroupId = "games" } },
    };

    private static LimiterState Used(int minutes, params Override[] overrides) => new()
    {
        Usage = new() { Day = "2026-12-23", Seconds = new() { ["games"] = minutes * 60 } }, Overrides = overrides.ToList(),
    };

    private static DaySummary Day(DateTimeOffset now, LimiterConfig? config = null, LimiterState? state = null) => DaySummary.For(config ?? Config(), state ?? new(), now, TimeZoneInfo.Utc);
    private static string[] Coming(DaySummary day) => day.Coming.Select(c => $"{c.At} {c.Text}").ToArray();

    [Fact]
    public void AnUsualDaySaysWhatIsOpenAndWhatComesNext()
    {
        var day = Day(At(16, 45), state: Used(40));
        Assert.Equal("Your usual times", day.Title);
        Assert.Equal(new DayGroup("games", "Games", true, "Open until 17:00", 50, 90), day.Groups[0]);
        Assert.Equal(new DayGroup("social", "Social", true, "Open until 17:00", null, null), day.Groups[1]);
        Assert.Equal(2, day.Groups.Count);
        Assert.Equal(new[] { "17:00 Homework mode starts", "18:00 Games and Social open", "19:30 Games close for today", "20:00 Social closes for today", "20:30 This account locks until 07:30" }, Coming(day));
    }

    [Fact]
    public void ComingUpGoesByTheZoneTheRulesUse()
    {
        // Three hours ahead of UTC, so 13:45 UTC is 16:45 there, whatever Windows is set to.
        var ahead = TimeZoneInfo.CreateCustomTimeZone("ahead", TimeSpan.FromHours(3), "ahead", "ahead");
        var day = DaySummary.For(Config(), new(), At(13, 45), ahead);
        Assert.Equal("Open until 17:00", day.Groups[0].When);
        Assert.Equal("17:00 Homework mode starts", Coming(day)[0]);
    }

    [Fact]
    public void HomeworkModeSaysWhenTheRestOpens()
    {
        var day = Day(At(17, 20), state: Used(55));
        Assert.Equal("Homework mode until 18:00", day.Title);
        Assert.Equal("Closed until 18:00", day.Groups[0].When);
        Assert.False(day.Groups[0].Open);
        Assert.Equal("18:00 Games and Social open", Coming(day)[0]);
    }

    [Fact]
    public void FreeTimeEnds()
    {
        var day = Day(At(18, 30), state: Used(75, new Override { Kind = OverrideKind.FreeTime, Until = At(19, 30) }));
        Assert.Equal("Free time until 19:30", day.Title);
        Assert.Equal("Free time doesn’t use up your time for today.", day.Note);
        Assert.Equal("19:30 Free time ends. Games close for today", Coming(day)[0]);
    }

    [Fact]
    public void AUsedUpLimitClosesTheGroupForToday()
    {
        var games = Day(At(18, 30), state: Used(90)).Groups[0];
        Assert.Equal((false, "Used up for today", 0), (games.Open, games.When, games.LeftMinutes));
    }

    [Fact]
    public void ItNeverNamesBlockedAppsOrSaysWhatLearningLeavesOpen()
    {
        var config = Config() with { Learning = new() { StartedAt = At(9), Until = At(9, day: 30) } };
        foreach (var day in new[] { Day(At(16, 45)), Day(At(16, 45), config), Day(At(16, 45), Config() with { Enabled = false }) })
        {
            var all = System.Text.Json.JsonSerializer.Serialize(day);
            Assert.DoesNotContain("Secret", all);
            Assert.DoesNotContain("stay open", all);
        }
        Assert.Equal("Getting to know this PC", Day(At(16, 45), config).Title);
    }

    [Fact]
    public void LearningStillNamesTheHoliday()
    {
        var learning = new LearningPlan { StartedAt = At(9), Until = At(9, day: 30) };
        var withGroups = WithHoliday(At(9).Day, At(9).Day + 2) with { Learning = learning };
        var day = Day(At(16, 45), withGroups);
        Assert.Equal("Getting to know this PC", day.Title);
        Assert.Equal("FocusCollie is new here and still learning. Today: Christmas. Your weekend times apply.", day.Detail);

        var noGroups = withGroups with { Groups = new() };
        Assert.Equal("FocusCollie is new here and still learning. Today: Christmas.", Day(At(16, 45), noGroups).Detail);
        Assert.Equal("FocusCollie is new here and still learning. Your set times already count.", Day(At(16, 45), Config() with { Learning = learning }).Detail);
    }

    [Fact]
    public void ExtraTimeForOneAppIsListed()
    {
        var day = Day(At(18, 30), state: Used(0, new Override { Kind = OverrideKind.UnlockItem, RuleId = "mine", Until = At(18, 50) }));
        Assert.Equal("18:50 Extra time for Minecraft ends", Coming(day)[0]);
    }

    [Fact]
    public void WhatAParentSeesFollowsTheSettings()
    {
        Assert.Equal("Your parent can see which apps are on this PC, which apps were closed and what you ask for.", Day(At(9), Config() with { SiteHistoryOn = false }).ParentSees);
        Assert.Equal("Your parent can see which websites you visit, what you search for, which apps are on this PC, which apps were closed and what you ask for.", Day(At(9), Config() with { SiteHistoryOn = true, SearchWordsOn = true }).ParentSees);
    }

    private static LimiterConfig WithHoliday(int from, int to) =>
        SpecialDays.Add(Config(), new() { Name = "Christmas", From = new(2026, 12, from), To = new(2026, 12, to) }, At(8), TimeZoneInfo.Utc);

    [Fact]
    public void AHolidayUsesWeekendTimesWithoutHomework()
    {
        var day = Day(At(10), WithHoliday(23, 28));
        Assert.Equal("Christmas", day.Title);
        Assert.Equal(new DayGroup("games", "Games", true, "Open until 20:00", 180, 180), day.Groups[0]);
        Assert.DoesNotContain(day.Coming, c => c.Text.Contains("Homework"));
        // The day after it, the usual times are back.
        Assert.Contains("17:00 Homework mode starts", Coming(Day(At(10, day: 29), WithHoliday(23, 28))));
        Assert.Equal("Closed until 16:00", Day(At(10, day: 29), WithHoliday(23, 28)).Groups[0].When);
    }

    [Fact]
    public void HomeworkStartsAgainAfterTheHoliday()
    {
        var engine = new RuleEngine(WithHoliday(23, 24), new LimiterState(), TimeZoneInfo.Utc);
        Assert.Null(engine.HomeworkUntil(At(17, 30)));
        Assert.Equal(At(17, day: 25), engine.HomeworkStartsAt(At(12)));
        // Blocked stays blocked.
        Assert.False(engine.Evaluate(Config().Rules[0], At(12)).Allowed);
    }

    [Fact]
    public void ATimeThatRunsPastMidnightGoesByTheDayItStarted()
    {
        var late = Config() with { Groups = new() { new() { Id = "games", Name = "Games", Schedule = new() { Window(Weekdays, 22, 1) } } }, Homework = null, PcHours = null };
        var config = SpecialDays.Add(late, new() { From = new(2026, 12, 24), To = new(2026, 12, 24) }, At(8), TimeZoneInfo.Utc);
        var engine = new RuleEngine(config, new LimiterState(), TimeZoneInfo.Utc);
        Assert.True(engine.IsInSchedule(config.Groups[0].Schedule, At(0, 30, 24)));  // started on the 23rd
        Assert.False(engine.IsInSchedule(config.Groups[0].Schedule, At(22, 30, 24)));
        Assert.False(engine.IsInSchedule(config.Groups[0].Schedule, At(0, 30, 25)));
        Assert.True(engine.IsInSchedule(config.Groups[0].Schedule, At(22, 30, 25)));
    }

    [Fact]
    public void AHolidayIsCheckedBeforeItIsKept()
    {
        void Refused(int from, int to, LimiterConfig? config = null) =>
            Assert.Throws<ArgumentException>(() => SpecialDays.Add(config ?? Config(), new() { From = new(2026, 12, from), To = new(2026, 12, to) }, At(8), TimeZoneInfo.Utc));
        Refused(26, 24);
        Refused(20, 21);
        Refused(28, 30, WithHoliday(23, 28));
        Assert.Throws<ArgumentException>(() => SpecialDays.Add(Config(), new() { From = new(2026, 12, 24), To = new(2027, 12, 24) }, At(8), TimeZoneInfo.Utc));
        var day = Assert.Single(SpecialDays.Add(Config(), new() { From = new(2026, 12, 24), To = new(2026, 12, 24) }, At(8), TimeZoneInfo.Utc).SpecialDays);
        Assert.Equal("Day off", day.Name);
        Assert.Equal("Thursday 24 December", SpecialDays.Dates(day));
        Assert.Equal("23 December to 28 December", SpecialDays.Dates(WithHoliday(23, 28).SpecialDays[0]));
        var kept = WithHoliday(23, 28);
        Assert.Empty(SpecialDays.Remove(kept, kept.SpecialDays[0].Id).SpecialDays);
    }
}
