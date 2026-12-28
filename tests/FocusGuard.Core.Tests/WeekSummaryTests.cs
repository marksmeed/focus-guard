using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class WeekSummaryTests
{
    private static readonly TimeZoneInfo London = TimeZoneInfo.FindSystemTimeZoneById("Europe/London");
    private static readonly DateOnly Monday = new(2027, 1, 4);
    private static DateTimeOffset At(int day, int hour, int minute = 0) => new(2027, 1, day, hour, minute, 0, TimeSpan.Zero);

    private static readonly LimiterConfig Config = new()
    {
        Groups = new() { new AppGroup { Id = "games", Name = "Games" }, new AppGroup { Id = "videos", Name = "Videos" }, new AppGroup { Id = "tools", Name = "Utilities", AlwaysAllowed = true } },
    };

    private static ActivityEntry E(DateTimeOffset at, ActivityType kind, string name, string? detail = null, bool site = false) => new(at, kind, name, detail, site);
    private static WeekSummary Of(params ActivityEntry[] entries) => WeekSummary.Of(Monday, new LimiterState { OpenTimeSince = "2026-12-01" }, Config, entries, London);

    [Fact]
    public void Adds_up_each_groups_time_from_monday_to_sunday()
    {
        var state = new LimiterState { OpenTimeSince = "2026-12-26" };
        foreach (var (day, games) in new[] { ("2027-01-03", 6000), ("2027-01-04", 3600), ("2027-01-10", 1800), ("2027-01-11", 60) })
            state = OpenTime.Add(state, day, new[] { "games" }, games);
        state = OpenTime.Add(state, "2027-01-06", new[] { "videos", "videos", "gone" }, 7200);
        var week = WeekSummary.Of(Monday, state, Config, Array.Empty<ActivityEntry>(), London);
        Assert.Equal(new[] { ("Groups you’ve removed", 120), ("Videos", 120), ("Games", 90) }, week.Groups.Select(g => (g.Name, g.Minutes)));
        Assert.Null(week.TimeFrom);
        Assert.Equal(new DateOnly(2027, 1, 10), week.To);
    }

    [Fact]
    public void Says_when_counting_began_part_way_through()
    {
        var state = OpenTime.Add(new LimiterState(), "2027-01-07", new[] { "games" }, 600);
        Assert.Equal(new DateOnly(2027, 1, 7), WeekSummary.Of(Monday, state, Config, Array.Empty<ActivityEntry>(), London).TimeFrom);
        Assert.Null(WeekSummary.Of(Monday.AddDays(7), state, Config, Array.Empty<ActivityEntry>(), London).TimeFrom);
    }

    [Fact]
    public void Keeps_two_weeks_and_the_day_counting_began()
    {
        var state = new LimiterState();
        for (var i = 0; i < 40; i++) state = OpenTime.Add(state, new DateOnly(2027, 1, 1).AddDays(i).ToString("yyyy-MM-dd"), new[] { "games" }, 5);
        Assert.Equal(OpenTime.KeepDays, state.OpenTime.Count);
        Assert.Equal("2027-01-01", state.OpenTimeSince);
        Assert.Equal("2027-01-05", OpenTime.Add(new(), "2027-01-05", Array.Empty<string>(), 5).OpenTimeSince);
        Assert.Same(state, OpenTime.Add(state, "2027-02-10", Array.Empty<string>(), 5));
    }

    [Fact]
    public void Time_counts_however_it_was_allowed_but_not_for_a_group_that_is_always_allowed()
    {
        var engine = new RuleEngine(Config, new LimiterState { Overrides = new() { new Override { Kind = OverrideKind.FreeTime, Until = At(4, 20) } } }, London);
        var game = new Rule { Id = "a", Group = Group.Scheduled, GroupId = "games" };
        Assert.Null(engine.GroupUsingTime(game, At(4, 12))); // The daily limit leaves free time out.
        Assert.Equal("games", engine.GroupOpen(game)?.Id);
        Assert.Null(engine.GroupOpen(game with { GroupId = "tools" }));
        Assert.Null(engine.GroupOpen(game with { Group = Group.Blocked }));
        Assert.Null(engine.GroupOpen(null));
    }

    [Fact]
    public void Counts_what_was_closed_and_never_names_websites()
    {
        var week = Of(E(At(4, 0), ActivityType.Blocked, "Roblox"), E(At(5, 9), ActivityType.Blocked, "Steam"), E(At(10, 23, 59), ActivityType.Blocked, "Roblox"),
            E(At(6, 9), ActivityType.Blocked, "poki.com", "x", site: true), E(At(6, 10), ActivityType.Blocked, "ESET", AppReport.CouldNotClose),
            E(At(3, 23, 59), ActivityType.Blocked, "Before"), E(At(11, 0), ActivityType.Blocked, "After"));
        Assert.Equal((3, 1), (week.AppsClosed, week.SitesClosed));
        Assert.Equal(new[] { new WeekApp("Roblox", 2), new WeekApp("Steam", 1) }, week.Apps);
    }

    [Fact]
    public void Puts_answers_with_what_was_asked()
    {
        var week = Of(
            // Two apps in one go, one of them allowed.
            E(At(4, 16), ActivityType.Asked, "Roblox"), E(At(4, 16), ActivityType.Asked, "Steam"),
            E(At(4, 16, 5), ActivityType.Allowed, "Roblox"), E(At(4, 16, 5), ActivityType.Declined, "Steam"),
            // Asked twice, then turned down.
            E(At(5, 16), ActivityType.Asked, "Roblox"), E(At(5, 16, 10), ActivityType.Asked, "Roblox"), E(At(5, 16, 20), ActivityType.Declined, "Roblox"),
            // A parent allowed everything instead.
            E(At(6, 16), ActivityType.Asked, "Roblox"), E(At(6, 16, 1), ActivityType.Allowed, "Everything"),
            // Never answered: what was allowed the next day wasn't about this.
            E(At(7, 9), ActivityType.Asked, "Roblox"), E(At(8, 9), ActivityType.Allowed, "Roblox"),
            // Homework mode answers nothing.
            E(At(9, 9), ActivityType.Asked, "Roblox"), E(At(9, 9, 1), ActivityType.Allowed, "Homework mode"),
            // Answered after the week ended.
            E(At(10, 23, 50), ActivityType.Asked, "Roblox"), E(At(11, 0, 5), ActivityType.Allowed, "Roblox"),
            E(At(11, 9), ActivityType.Asked, "Steam"));
        Assert.Equal((6, 3, 1), (week.Asked, week.Allowed, week.Declined));
    }

    [Theory]
    [InlineData(10, 17, 59, null)]
    [InlineData(10, 18, 0, "2027-01-04")]
    [InlineData(10, 20, 59, "2027-01-04")]
    [InlineData(10, 21, 0, null)]
    [InlineData(11, 8, 59, null)]
    [InlineData(11, 9, 0, "2027-01-04")]
    [InlineData(13, 20, 0, "2027-01-04")]
    [InlineData(14, 12, 0, null)]
    [InlineData(16, 19, 0, null)]
    public void Goes_out_on_sunday_evening_or_when_the_pc_is_next_on(int day, int hour, int minute, string? expected)
    {
        var now = At(day, hour, minute);
        var weeks = Weeks.Of(new LimiterState { OpenTimeSince = "2026-12-01" }, Config, new[] { E(At(6, 9), ActivityType.Blocked, "Roblox") }, London, now);
        Assert.Equal(expected, weeks.ToTell(null, At(1, 9))?.From.ToString("yyyy-MM-dd"));
        Assert.Null(weeks.ToTell(Monday, At(1, 9))); // Told already.
        Assert.Equal(expected, weeks.ToTell(Monday.AddDays(-7), At(1, 9))?.From.ToString("yyyy-MM-dd"));
    }

    [Fact]
    public void Leaves_out_a_week_that_was_over_before_the_phone_or_the_counting_began()
    {
        var closed = new[] { E(At(6, 9), ActivityType.Blocked, "Roblox") };
        var counted = new LimiterState { OpenTimeSince = "2026-12-01" };
        Assert.NotNull(Weeks.Of(counted, Config, closed, London, At(11, 12)).ToTell(null, At(10, 23)));
        Assert.Null(Weeks.Of(counted, Config, closed, London, At(11, 12)).ToTell(null, At(11, 9)));
        Assert.Null(Weeks.Of(new() { OpenTimeSince = "2027-01-11" }, Config, closed, London, At(11, 12)).ToTell(null, At(1, 9)));
        Assert.Null(Weeks.Of(counted, Config, Array.Empty<ActivityEntry>(), London, At(10, 19)).ToTell(null, At(1, 9))); // Nothing to say.
    }

    [Fact]
    public void Goes_by_the_rules_time_zone()
    {
        // 23:30 UTC on Sunday 4 July is already Monday in London.
        var now = new DateTimeOffset(2027, 7, 4, 23, 30, 0, TimeSpan.Zero);
        Assert.Equal(new DateOnly(2027, 7, 5), Weeks.Monday(now, London));
        Assert.Equal(new DateOnly(2027, 6, 28), Weeks.Monday(now, TimeZoneInfo.Utc));
        Assert.Equal(new DateOnly(2027, 1, 4), Weeks.Monday(At(4, 0), London));
    }

    [Fact]
    public void The_notification_fits_in_a_few_words()
    {
        var week = new WeekSummary { From = Monday, Groups = { new("Games", 380), new("Videos", 180), new("Social", 45), new("Music", 1) }, AppsClosed = 12, SitesClosed = 1, Asked = 5, Allowed = 3 };
        Assert.Equal(("Sam’s week on the PC", "Games 6h 20m, Videos 3h, Social 45 min and 1 more. 12 apps and 1 website closed. 5 requests for more time, 3 allowed."), Weeks.Notification(week, "Sam", "SAM-PC"));
        Assert.Equal(("The week on SAM-PC", "1 request for more time, none allowed."), Weeks.Notification(new() { Asked = 1 }, null, "SAM-PC"));
    }
}
