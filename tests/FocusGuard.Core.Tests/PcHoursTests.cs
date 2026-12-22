using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class PcHoursTests
{
    private static readonly DateTimeOffset Monday = new(2026, 12, 21, 0, 0, 0, TimeSpan.Zero);
    private static DateTimeOffset At(int hour, int minute = 0, int second = 0) => Monday.AddHours(hour).AddMinutes(minute).AddSeconds(second);
    private static readonly List<DayOfWeek> EveryDay = Enum.GetValues<DayOfWeek>().ToList();
    private static ScheduleWindow Window(int start, int end) => new() { Days = EveryDay, Start = new(start, 0), End = new(end, 0) };

    private static RuleEngine Engine(PcHours? hours, params Override[] overrides) => Engine(hours, true, overrides);
    private static RuleEngine Engine(PcHours? hours, bool enabled, params Override[] overrides) =>
        new(new LimiterConfig { Enabled = enabled, PcHours = hours }, new LimiterState { Overrides = overrides.ToList() }, TimeZoneInfo.Utc);
    private static readonly PcHours NineToEight = new() { On = true, Schedule = new() { Window(9, 20) } };

    [Fact]
    public void AnyTimeIsFineUntilAParentTurnsHoursOn()
    {
        Assert.True(Engine(null).PcAllowed(At(3)));
        Assert.True(Engine(NineToEight with { On = false }).PcAllowed(At(3)));
        Assert.False(PcHours.Starter.On);
        Assert.True(Engine(NineToEight, enabled: false).PcAllowed(At(3))); // setup mode does nothing
    }

    [Fact]
    public void OutsideTheHoursThePcIsNotAllowed()
    {
        var engine = Engine(NineToEight);
        Assert.False(engine.PcAllowed(At(8, 59, 59)));
        Assert.True(engine.PcAllowed(At(9)));
        Assert.True(engine.PcAllowed(At(19, 59, 59)));
        Assert.False(engine.PcAllowed(At(20)));
        Assert.Equal(At(9), engine.PcOpensAt(At(3)));
        Assert.Equal(At(33), engine.PcOpensAt(At(20)));
    }

    [Fact]
    public void FreeTimeAndExtraPcTimeCountButOtherOverridesDoNot()
    {
        Assert.True(Engine(NineToEight, new Override { Kind = OverrideKind.FreeTime, Until = At(4) }).PcAllowed(At(3)));
        Assert.True(Engine(NineToEight, new Override { Kind = OverrideKind.UnlockItem, RuleId = PcHours.RuleId, Until = At(4) }).PcAllowed(At(3)));
        Assert.False(Engine(NineToEight, new Override { Kind = OverrideKind.UnlockItem, RuleId = "minecraft", Until = At(4) }).PcAllowed(At(3)));
        Assert.False(Engine(NineToEight, new Override { Kind = OverrideKind.HomeworkMode, Until = At(4) }).PcAllowed(At(3)));
        // More PC time doesn't unlock any app.
        Assert.False(Engine(NineToEight, new Override { Kind = OverrideKind.UnlockItem, RuleId = PcHours.RuleId, Until = At(4) })
            .EvaluateApp(new AppInfo(@"C:\Games\game.exe"), At(3)).Allowed);
    }

    [Fact]
    public void TheEndIsFoundAcrossTimesThatMeet()
    {
        var ten = TimeSpan.FromMinutes(10);
        Assert.Equal(At(20), Engine(NineToEight).PcAllowedUntil(At(19, 50), ten));
        Assert.Null(Engine(NineToEight).PcAllowedUntil(At(19, 49), ten));
        Assert.Null(Engine(NineToEight).PcAllowedUntil(At(21), ten));
        Assert.Null(Engine(new PcHours { On = true, Schedule = new() { Window(9, 20), Window(20, 22) } }).PcAllowedUntil(At(19, 55), ten));
        Assert.Null(Engine(new PcHours { On = true, Schedule = new() { Window(0, 0) } }).PcAllowedUntil(At(23, 55), ten)); // all day, every day
        var extra = new Override { Kind = OverrideKind.UnlockItem, RuleId = PcHours.RuleId, Until = At(20, 5) };
        Assert.Equal(At(20, 5), Engine(NineToEight, extra).PcAllowedUntil(At(19, 58), ten));
    }

    [Fact]
    public void HoursWithNoTimesCannotBeTurnedOn()
    {
        Assert.Throws<ArgumentException>(() => PcHours.Save(new LimiterConfig(), new PcHours { On = true }));
        Assert.NotNull(PcHours.Save(new LimiterConfig(), new PcHours()).PcHours);
        var saved = Store.ToJson(PcHours.Save(new LimiterConfig(), NineToEight));
        Assert.Contains("pcHours", saved);
    }

    [Fact]
    public void AfterTheWarningItLocksOnTime()
    {
        var t = new PcLockTracker();
        Assert.Equal(PcLockStep.None, t.Check("sam", true, true, null, At(19, 49)).Step);
        var warn = t.Check("sam", true, true, At(20), At(19, 50));
        Assert.Equal((PcLockStep.Warn, At(20)), (warn.Step, warn.At));
        var locked = t.Check("sam", true, false, null, At(20));
        Assert.Equal(PcLockStep.Lock, locked.Step);
        Assert.True(locked.Changed);
        Assert.False(t.Check("sam", true, false, null, At(20, 0, 1)).Changed); // still on the screen, so it tries again
    }

    [Fact]
    public void EndingWithoutNoticeGivesAMinuteToSave()
    {
        var t = new PcLockTracker();
        t.Check("sam", true, true, null, At(21));
        var warn = t.Check("sam", true, false, null, At(21, 0, 1)); // a parent ended free time
        Assert.Equal((PcLockStep.Warn, At(21, 1, 1)), (warn.Step, warn.At));
        Assert.Equal(PcLockStep.Warn, t.Check("sam", true, false, null, At(21, 1)).Step);
        Assert.Equal(PcLockStep.Lock, t.Check("sam", true, false, null, At(21, 1, 1)).Step);
    }

    [Fact]
    public void SigningBackInCoversTheScreenAFewTimesThenLocksAtOnce()
    {
        var t = new PcLockTracker();
        var now = At(6);
        for (var i = 0; i < PcLockTracker.MaxCovers; i++)
        {
            Assert.Equal(PcLockStep.Cover, t.Check("sam", true, false, null, now).Step);
            now = now.AddMinutes(1);
            Assert.Equal(PcLockStep.Lock, t.Check("sam", true, false, null, now).Step);
            if (i == 0) t.SignedIn(Array.Empty<string>()); // signing out doesn't start afresh
            else t.Check("sam", false, false, null, now);
        }
        var state = t.Check("sam", true, false, null, now);
        Assert.Equal((PcLockStep.Lock, true), (state.Step, state.TooMany));
        t.Check("sam", false, false, null, now);
        Assert.Equal(PcLockStep.Cover, t.Check("sam", true, false, null, now.AddMinutes(30)).Step); // so a parent can get in later
    }

    [Fact]
    public void AParentAllowingTimeStopsTheLock()
    {
        var t = new PcLockTracker();
        t.Check("sam", true, false, null, At(6));
        Assert.Equal(PcLockStep.None, t.Check("sam", true, true, null, At(6, 0, 30)).Step);
        Assert.Equal(PcLockStep.None, t.Check("sam", true, true, null, At(6, 5)).Step);
    }

    [Fact]
    public void AnotherAccountHasItsOwnCount()
    {
        var t = new PcLockTracker();
        for (var i = 0; i < 4; i++)
        {
            t.Check("sam", true, false, null, At(6, i));
            t.Check("sam", false, false, null, At(6, i, 30));
        }
        Assert.True(t.Check("sam", true, false, null, At(6, 5)).TooMany);
        Assert.Equal(PcLockStep.Cover, t.Check("alex", true, false, null, At(6, 5)).Step);
    }
}
