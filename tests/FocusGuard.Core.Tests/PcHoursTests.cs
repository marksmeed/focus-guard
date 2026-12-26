using System.Text.Json;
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
        // More time on the account doesn't unlock any app.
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

    private const long Second = 1000, Minute = 60 * Second;

    [Fact]
    public void AfterTheWarningItLocksOnTime()
    {
        var t = new PcLockTracker();
        Assert.Equal(PcLockStep.None, t.Check("sam", true, true, null, 0).Step);
        var warn = t.Check("sam", true, true, TimeSpan.FromMinutes(10), Minute);
        Assert.Equal((PcLockStep.Warn, TimeSpan.FromMinutes(10)), (warn.Step, warn.Left));
        var locked = t.Check("sam", true, false, null, 11 * Minute);
        Assert.Equal((PcLockStep.Lock, true), (locked.Step, locked.Changed));
        Assert.False(t.Check("sam", true, false, null, 11 * Minute + Second).Changed); // still on the screen, so it tries again
    }

    [Fact]
    public void EndingWithoutNoticeGivesAMinuteToSave()
    {
        var t = new PcLockTracker();
        t.Check("sam", true, true, null, 0);
        var warn = t.Check("sam", true, false, null, Second); // a parent ended free time
        Assert.Equal((PcLockStep.Warn, TimeSpan.FromMinutes(1)), (warn.Step, warn.Left));
        Assert.Equal(PcLockStep.Warn, t.Check("sam", true, false, null, Minute).Step);
        Assert.Equal(PcLockStep.Lock, t.Check("sam", true, false, null, Minute + Second).Step);
    }

    [Fact]
    public void AParentsOwnLockHoldsWhateverElseIsAllowed()
    {
        var locked = new LimiterConfig { Enabled = false, ParentLock = new ParentLock(At(3), "Mark's phone") };
        Assert.False(new RuleEngine(locked, new LimiterState()).PcAllowed(At(12)));
        var free = new LimiterState { Overrides = new() { new Override { Kind = OverrideKind.FreeTime, Until = At(20) }, new Override { Kind = OverrideKind.UnlockItem, RuleId = PcHours.RuleId, Until = At(20) } } };
        var engine = new RuleEngine(locked with { Enabled = true, PcHours = NineToEight }, free);
        Assert.False(engine.PcAllowed(At(12)));
        Assert.Null(engine.PcAllowedUntil(At(12), TimeSpan.FromMinutes(10)));
        Assert.Null(engine.PcOpensAt(At(12))); // It has no end of its own.
        Assert.Equal(locked.ParentLock, JsonSerializer.Deserialize<LimiterConfig>(Store.ToJson(locked), Store.JsonOptions)!.ParentLock); // Kept over a restart.
    }

    [Fact]
    public void AParentsOwnLockGivesNoNoticeButStillRoomForThePin()
    {
        var t = new PcLockTracker();
        t.Check("sam", true, true, null, 0);
        Assert.Equal(PcLockStep.Lock, t.Check("sam", true, false, null, Second, atOnce: true).Step);
        t.Check("sam", false, false, null, 2 * Second, atOnce: true);
        var cover = t.Check("sam", true, false, null, 3 * Second, atOnce: true); // signed straight back in
        Assert.Equal((PcLockStep.Cover, PcLockTracker.CoverTime), (cover.Step, cover.Left));
        Assert.Equal(PcLockStep.Lock, t.Check("sam", true, false, null, 3 * Second + Minute, 3 * Second + Minute, atOnce: true).Step);
    }

    [Fact]
    public void AParentsOwnLockCutsAWarningShort()
    {
        var t = new PcLockTracker();
        t.Check("sam", true, true, null, 0);
        Assert.Equal(PcLockStep.Warn, t.Check("sam", true, false, null, Second).Step); // free time ended early
        Assert.Equal(PcLockStep.Lock, t.Check("sam", true, false, null, 2 * Second, atOnce: true).Step);
    }

    /// <summary>Signs in, uses up the cover, and signs out or locks. Returns when it ended.</summary>
    private static long Cover(PcLockTracker t, long now, TimeSpan time)
    {
        var state = t.Check("sam", true, false, null, now);
        Assert.Equal((PcLockStep.Cover, time), (state.Step, state.Left));
        var end = now + (long)time.TotalMilliseconds;
        Assert.Equal(PcLockStep.Cover, t.Check("sam", true, false, null, end - Second, coverSeen: end - Second).Step);
        Assert.Equal(PcLockStep.Lock, t.Check("sam", true, false, null, end, coverSeen: end).Step);
        t.SignedIn(Array.Empty<string>()); // signing out doesn't start afresh
        return end;
    }

    [Fact]
    public void SigningBackInCoversTheScreenAFewTimesThenOnlyBrieflyEveryFiveMinutes()
    {
        var t = new PcLockTracker();
        long now = 0;
        for (var i = 0; i < PcLockTracker.MaxCovers; i++) now = Cover(t, now, PcLockTracker.CoverTime);
        // Then only long enough to read when it opens again, however often. That doesn't put off the longer one.
        for (var i = 0; i < 5; i++) Cover(t, now + i * 20 * Second, PcLockTracker.GlanceTime);
        Assert.True(t.Check("sam", true, false, null, now + 3 * Minute).TooMany);
        t.Check("sam", false, false, null, now + 3 * Minute);
        now = Cover(t, now + 4 * Minute, PcLockTracker.ShortCoverTime); // room for a parent's PIN
        now = Cover(t, now + Minute, PcLockTracker.GlanceTime);
        Cover(t, now + 31 * Minute, PcLockTracker.CoverTime);
    }

    [Fact]
    public void WithoutTheCoverThereAreNoGlances()
    {
        var t = new PcLockTracker();
        long now = 0;
        for (var i = 0; i < PcLockTracker.MaxCovers; i++) now = Cover(t, now, PcLockTracker.CoverTime);
        now += 10 * Second;
        Assert.Equal(PcLockStep.Cover, t.Check("sam", true, false, null, now).Step);
        Assert.Equal(PcLockStep.Cover, t.Check("sam", true, false, null, now + 4 * Second).Step);
        Assert.Equal(PcLockStep.Lock, t.Check("sam", true, false, null, now + 5 * Second).Step); // its program was ended
        t.Check("sam", false, false, null, now + 6 * Second);
        Assert.Equal(PcLockStep.Lock, t.Check("sam", true, false, null, now + 7 * Second).Step); // so from now on it locks at once
        t.Check("sam", false, false, null, now + 8 * Second);
        now = Cover(t, now + 5 * Minute, PcLockTracker.ShortCoverTime); // it was up this time
        Cover(t, now + Second, PcLockTracker.GlanceTime);
    }

    [Fact]
    public void GlancesAreLimited()
    {
        var t = new PcLockTracker();
        long now = 0;
        for (var i = 0; i < PcLockTracker.MaxCovers; i++) now = Cover(t, now, PcLockTracker.CoverTime);
        var first = now + Second;
        for (var i = 0; i < PcLockTracker.MaxGlances; i++) now = Cover(t, now + Second, PcLockTracker.GlanceTime);
        Assert.Equal(PcLockStep.Lock, t.Check("sam", true, false, null, now + Second).Step);
        t.Check("sam", false, false, null, now + 2 * Second);
        now = Cover(t, now + 4 * Minute, PcLockTracker.ShortCoverTime);
        Cover(t, Math.Max(now + Second, first + 5 * Minute), PcLockTracker.GlanceTime); // the first is long enough ago
    }

    [Fact]
    public void AGlanceNeedsTheCoverUntilItEnds()
    {
        var t = new PcLockTracker();
        long now = 0;
        for (var i = 0; i < PcLockTracker.MaxCovers; i++) now = Cover(t, now, PcLockTracker.CoverTime);
        now += Second;
        PcLockStep At(int second, int seen) => t.Check("sam", true, false, null, now + second * Second, now + seen * Second).Step;
        Assert.Equal(PcLockStep.Cover, At(0, -1));
        Assert.Equal(PcLockStep.Cover, At(1, 1));
        Assert.Equal(PcLockStep.Cover, At(4, 1));
        Assert.Equal(PcLockStep.Lock, At(5, 1));
        t.Check("sam", false, false, null, now + 6 * Second);
        Assert.Equal(PcLockStep.Lock, At(7, 1)); // no glance until a cover has been up again
    }

    [Fact]
    public void AParentsLockCanEndByItself()
    {
        var set = new ParentLock(At(14), "Mark's phone").EndingIn(90, At(14).AddSeconds(20));
        Assert.Equal(At(15).AddMinutes(30), set.Until); // on the minute the child is shown
        Assert.Null(set.EndingIn(0, At(15)).Until);
        Assert.Throws<ArgumentException>(() => set.EndingIn(-1, At(15)));
        Assert.Throws<ArgumentException>(() => set.EndingIn(ParentLock.MaxMinutes + 1, At(15)));
        Assert.True(set.EndingIn(1, At(15).AddSeconds(59)).Until > At(15).AddSeconds(59));

        var engine = new RuleEngine(new LimiterConfig { ParentLock = set }, new LimiterState());
        Assert.False(engine.PcAllowed(At(15)));
        Assert.Equal(set.Until, engine.PcOpensAt(At(15)));
        Assert.True(engine.PcAllowed(set.Until!.Value));
        // Kept by a version before there was an end time.
        Assert.Null(JsonSerializer.Deserialize<ParentLock>("""{"at":"2026-12-21T14:00:00Z"}""", Store.JsonOptions)!.Until);
    }

    [Fact]
    public void AParentsLockThatEndsOutsideTheHoursOpensWhenTheyStart()
    {
        RuleEngine Until(double hour) => new(new LimiterConfig { Enabled = true, PcHours = NineToEight, ParentLock = new ParentLock(At(12), null, At(0).AddHours(hour)) }, new LimiterState());
        Assert.Equal(At(18), Until(18).PcOpensAt(At(12)));
        Assert.Equal(Until(18).PcOpensAt(At(21)), Until(22).PcOpensAt(At(12)));
        Assert.True(Until(22).PcOpensAt(At(12)) > At(22));
    }

    [Fact]
    public void WithoutTheCoverOnTheScreenItLocksEarly()
    {
        var t = new PcLockTracker();
        t.Check("sam", true, false, null, 100 * Second, coverSeen: 90 * Second);
        Assert.Equal(PcLockStep.Cover, t.Check("sam", true, false, null, 119 * Second).Step);
        Assert.Equal(PcLockStep.Lock, t.Check("sam", true, false, null, 120 * Second, coverSeen: 90 * Second).Step); // that was an earlier cover

        t = new PcLockTracker();
        t.Check("sam", true, false, null, 0);
        Assert.Equal(PcLockStep.Cover, t.Check("sam", true, false, null, 30 * Second, coverSeen: 25 * Second).Step);
        Assert.Equal(PcLockStep.Lock, t.Check("sam", true, false, null, 37 * Second, coverSeen: 25 * Second).Step); // its program was ended
    }

    [Fact]
    public void EndingFocusGuardGivesNoFreshTime()
    {
        var usable = 0;
        var covers = new Dictionary<string, List<TimeSpan>>();
        for (long start = 0; start < 30 * Minute; start += 50 * Second)
        {
            var t = new PcLockTracker(); // a new service, with the saved covers
            foreach (var (who, ages) in covers) t.RestoreCovers(who, ages.Select(a => a + TimeSpan.FromSeconds(1)), start);
            t.AlreadyHere("sam", start);
            var first = t.Check("sam", true, false, null, start);
            Assert.Equal((PcLockStep.Lock, true), (first.Step, first.Changed));
            t.Check("sam", false, false, null, start + Second);
            for (var now = start + 2 * Second; now < start + 49 * Second; now += Second)
            {
                var state = t.Check("sam", true, false, null, now, coverSeen: now);
                if (state.Step != PcLockStep.Lock) usable++;
                else t.Check("sam", false, false, null, now);
            }
            covers = t.CoverAges(start + 49 * Second);
        }
        Assert.InRange(usable, 1, 7 * 60); // all of it with the screen covered, and part of it only glances
    }

    [Fact]
    public void LocksThatDontHoldAreCounted()
    {
        var tries = new LockTries();
        for (var i = 1; i <= 15; i++) Assert.Equal(i, tries.Add(2, i * 2 * Second));
        Assert.Equal(1, tries.Add(3, 30 * Second));
        Assert.Equal(new[] { 2 }, tries.AtLeast(15, 31 * Second));
        Assert.Empty(tries.AtLeast(15, 62 * Second)); // the first is a minute old
        Assert.Equal(1, tries.Add(2, 10 * Minute));
        tries.Forget(2);
        Assert.Equal(1, tries.Add(2, 10 * Minute));
    }

    [Fact]
    public void OnlyARealChangeToTheHoursGivesNotice()
    {
        var w = new PcHoursWatch();
        Assert.Equal(PcHoursStart.Started, w.Start);
        Assert.Equal(PcHoursStart.Started, w.Start); // the first look failed
        w.InForce();
        Assert.Equal(PcHoursStart.Running, w.Start);
        Assert.True(w.NotInForce(paused: true));
        Assert.False(w.NotInForce(paused: true));
        Assert.Equal(PcHoursStart.TurnedOn, w.Start); // a parent's pause ended

        w = new PcHoursWatch(); // started by an update, which keeps it paused at first
        Assert.False(w.NotInForce(paused: true));
        Assert.Equal(PcHoursStart.Started, w.Start);

        w = new PcHoursWatch();
        Assert.False(w.NotInForce(paused: false));
        Assert.Equal(PcHoursStart.TurnedOn, w.Start); // the hours were off, and a parent turned them on
    }

    [Fact]
    public void StartingInsideTheHoursLocksNobody()
    {
        var t = new PcLockTracker();
        t.AlreadyHere("sam", 0);
        Assert.Equal(PcLockStep.None, t.Check("sam", true, true, null, 0).Step);
    }

    [Fact]
    public void SavedCoversFromTheFutureCountAsJustNow()
    {
        var t = new PcLockTracker();
        t.RestoreCovers("sam", Enumerable.Repeat(TimeSpan.FromHours(-1), 3), 0);
        Assert.Equal(PcLockStep.Lock, t.Check("sam", true, false, null, Second).Step);
    }

    [Fact]
    public void AParentAllowingTimeStopsTheLock()
    {
        var t = new PcLockTracker();
        t.Check("sam", true, false, null, 0);
        Assert.Equal(PcLockStep.None, t.Check("sam", true, true, null, 30 * Second).Step);
        Assert.Equal(PcLockStep.None, t.Check("sam", true, true, null, 5 * Minute).Step);
    }

    [Fact]
    public void AnotherAccountHasItsOwnCount()
    {
        var t = new PcLockTracker();
        for (var i = 0; i < 3; i++)
        {
            t.Check("sam", true, false, null, i * Minute);
            t.Check("sam", false, false, null, i * Minute + 30 * Second);
        }
        Assert.True(t.Check("sam", true, false, null, 3 * Minute).TooMany);
        var alex = t.Check("alex", true, false, null, 3 * Minute);
        Assert.Equal((PcLockStep.Cover, false), (alex.Step, alex.TooMany));
    }

    [Theory]
    [InlineData("When your child's account can be used.", false)]
    [InlineData("When Sam's account can be used. Yours isn't affected.", true, "Sam")]
    [InlineData("When Sam's and Alex's accounts can be used. Yours isn't affected.", true, "Sam", "Alex")]
    [InlineData("When your children's accounts can be used.", false, "Sam", "Alex", "Jo")]
    public void ThePageSaysWhoseAccountItIsAbout(string line, bool others, params string[] limited) => Assert.Equal(line, PcHours.About(limited, others));
}
