namespace FocusGuard.Core.Tests;

public class ClosingNoticeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 18, 0, 0, TimeSpan.Zero);
    private readonly CloseWarnings _warnings = new();

    private static ClosingSoon Ends(int seconds, bool grace = false, string name = "Minecraft") => new(name.ToLowerInvariant(), name, Now.AddSeconds(seconds), null, grace);

    /// <summary>What comes up at this second, and counts as told.</summary>
    private int Shown(int second, params ClosingSoon[] closing)
    {
        var now = Now.AddSeconds(second);
        var due = _warnings.Due(closing, now);
        foreach (var c in due) _warnings.Told(c, now);
        return due.Count;
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(5, 5)]
    [InlineData(15, 15)]
    [InlineData(999, 20)]
    public void The_notice_stays_within_the_choices(int saved, int minutes) =>
        Assert.Equal(TimeSpan.FromMinutes(minutes), ClosingNotice.Time(new LimiterConfig { ClosingNotice = saved }));

    [Fact]
    public void Settings_from_before_get_ten_minutes()
    {
        var old = System.Text.Json.JsonSerializer.Deserialize<LimiterConfig>("{\"Enabled\":true}")!;
        Assert.Equal(TimeSpan.FromMinutes(10), ClosingNotice.Time(old));
        Assert.Contains(ClosingNotice.Default, ClosingNotice.Choices);
    }

    [Fact]
    public void Each_warning_comes_once()
    {
        Assert.Equal(1, Shown(0, Ends(600)));
        Assert.Equal(0, Shown(100, Ends(600)));
        Assert.Equal(1, Shown(301, Ends(600)));
        Assert.Equal(0, Shown(400, Ends(600)));
        Assert.Equal(1, Shown(530, Ends(600)));
        Assert.Equal(0, Shown(590, Ends(600)));
        Assert.Equal(1, Shown(601, Ends(630, grace: true)));
        Assert.Equal(0, Shown(610, Ends(630, grace: true)));
    }

    [Fact]
    public void Five_minutes_of_notice_is_one_warning_before_the_last_minute()
    {
        Assert.Equal(1, Shown(0, Ends(300)));
        Assert.Equal(0, Shown(200, Ends(300)));
        Assert.Equal(1, Shown(230, Ends(300)));
    }

    [Fact]
    public void The_end_of_a_daily_limit_can_move_a_little()
    {
        Assert.Equal(1, Shown(0, Ends(600)));
        for (var second = 3; second < 290; second += 3)
            Assert.Equal(0, Shown(second, Ends(600) with { At = Now.AddSeconds(600 + second % 2).AddMilliseconds(second) }));
    }

    [Fact]
    public void More_time_is_warned_about_again()
    {
        Assert.Equal(1, Shown(0, Ends(600)));
        Assert.Equal(0, Shown(60));
        Assert.Equal(1, Shown(900, Ends(1500)));
    }

    [Fact]
    public void One_that_had_to_wait_comes_again()
    {
        Assert.Single(_warnings.Due(new[] { Ends(600) }, Now));
        Assert.Single(_warnings.Due(new[] { Ends(600) }, Now));
    }

    [Fact]
    public void Countdowns_come_first() =>
        Assert.True(_warnings.Due(new[] { Ends(200), Ends(300, true, "Steam") }, Now)[0].Grace);

    // ---------- What ends it ----------

    private static DateTimeOffset At(int hour, int minute = 0) => new(2026, 12, 21, hour, minute, 0, TimeSpan.Zero);
    private static readonly Rule Game = new() { Id = "mc", Name = "Minecraft", ExeNames = new() { "mc.exe" }, Group = Group.Scheduled, GroupId = "games" };

    private static RuleEngine Engine(int? limit, int usedMinutes)
    {
        var games = new AppGroup { Id = "games", Name = "Games", Schedule = new() { new() { Days = Enum.GetValues<DayOfWeek>().ToList(), Start = new TimeOnly(16, 0), End = new TimeOnly(18, 0) } }, DailyLimitMinutes = limit };
        var state = new LimiterState { Usage = new GroupUsage { Day = "2026-12-21", Seconds = new() { ["games"] = usedMinutes * 60 } } };
        return new RuleEngine(new LimiterConfig { Enabled = true, Rules = new() { Game }, Groups = new() { games } }, state, TimeZoneInfo.Utc);
    }

    [Fact]
    public void It_says_whether_a_daily_limit_ends_it()
    {
        var notice = TimeSpan.FromMinutes(10);
        Assert.Equal((At(18), false), Engine(null, 0).EndsSoon(Game, At(17, 52), notice));
        Assert.Equal((At(17, 7), true), Engine(60, 53).EndsSoon(Game, At(17), notice));
        Assert.Equal((At(18), false), Engine(60, 50).EndsSoon(Game, At(17, 55), notice));
        Assert.Equal((At(18), false), Engine(60, 55).EndsSoon(Game, At(17, 55), notice)); // Both at once.
        Assert.Null(Engine(null, 0).EndsSoon(Game, At(17, 49), notice));
    }

    [Theory]
    [InlineData(17, 52, 15, 18, 0)] // 8 minutes left, then 15 more.
    [InlineData(17, 52, 300, 17, 52)] // Long enough by itself.
    [InlineData(21, 52, 128, 21, 52)] // "All day" ends at midnight.
    [InlineData(21, 52, 127, 21, 52)] // The same, a minute on its way.
    [InlineData(21, 52, 60, 22, 0)]
    public void Extra_time_starts_after_what_is_left_but_all_day_ends_at_midnight(int hour, int minute, int minutes, int fromHour, int fromMinute)
    {
        var now = At(hour, minute);
        Assert.Equal(At(fromHour, fromMinute), ClosingNotice.ExtraFrom(now, minutes, now.AddMinutes(8), TimeZoneInfo.Utc));
        Assert.Equal(now, ClosingNotice.ExtraFrom(now, minutes, now.AddMinutes(-1), TimeZoneInfo.Utc));
        Assert.Equal(now, ClosingNotice.ExtraFrom(now, minutes, null, TimeZoneInfo.Utc));
    }

    // ---------- The pop-up ----------

    [Fact]
    public void The_warning_goes_when_a_parent_says_yes()
    {
        var group = new NoticeGroup();
        group.Add(NoticeItem.From(Ends(600)), Now);
        Assert.False(group.Update(new[] { Ends(600) }, Now.AddSeconds(5)));
        Assert.True(group.Update(Array.Empty<ClosingSoon>(), Now.AddSeconds(60)));
        Assert.Empty(group.Items);
    }

    [Fact]
    public void The_warning_stays_until_its_countdown_takes_over()
    {
        var group = new NoticeGroup();
        group.Add(NoticeItem.From(Ends(60)), Now);
        Assert.False(group.Update(Array.Empty<ClosingSoon>(), Now.AddSeconds(60)));
        Assert.Single(group.Items);
    }

    [Fact]
    public void A_website_left_for_a_moment_keeps_its_warning_until_it_is_allowed()
    {
        var group = new NoticeGroup();
        var site = new ClosingSoon("site:youtube.com", "YouTube", Now.AddSeconds(600));
        group.Add(NoticeItem.From(site), Now);
        Assert.False(group.Update(Array.Empty<ClosingSoon>(), Now.AddSeconds(20)));
        Assert.True(group.Update(Array.Empty<ClosingSoon>(), Now.AddSeconds(30), new[] { site.RuleId }));
    }
}
