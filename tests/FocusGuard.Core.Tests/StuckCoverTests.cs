using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class StuckCoverTests
{
    // ---------- PD13: the stuck app never shortens or lifts a real lock ----------

    [Fact]
    public void AStuckAppCoversOnlyWhereTheHoursWouldOtherwiseAllow()
    {
        Assert.Equal((false, PcLockReason.Stuck), StuckCover.Combine(hoursAllow: true, byParent: false, stuck: true, reprieved: false));
        // Nothing stuck: allowed, and the reason is the hours (SC1 — not Stuck, or everyone gets the stuck cover at their 10-minute warning).
        Assert.Equal((true, PcLockReason.Hours), StuckCover.Combine(hoursAllow: true, byParent: false, stuck: false, reprieved: false));
        Assert.Equal((true, PcLockReason.Hours), StuckCover.Combine(hoursAllow: true, byParent: false, stuck: true, reprieved: true));
    }

    [Fact]
    public void AStuckAppNeverLiftsAnHoursLock()
    {
        // Outside the hours it stays locked whether or not an app is stuck, and whatever the reprieve says.
        foreach (var stuck in new[] { true, false })
        foreach (var reprieved in new[] { true, false })
            Assert.Equal((false, PcLockReason.Hours), StuckCover.Combine(hoursAllow: false, byParent: false, stuck, reprieved));
    }

    [Fact]
    public void AStuckAppAndItsReprieveNeverLiftAParentLock()
    {
        foreach (var stuck in new[] { true, false })
        foreach (var reprieved in new[] { true, false })
            Assert.Equal((false, PcLockReason.Parent), StuckCover.Combine(hoursAllow: false, byParent: true, stuck, reprieved));
    }

    [Fact]
    public void TheReprieveOnlyRemovesTheStuckAppsOwnCover()
    {
        // With the hours allowing, a reprieve puts back the "allowed" the stuck app took away — and nothing more.
        Assert.True(StuckCover.Combine(hoursAllow: true, byParent: false, stuck: true, reprieved: true).Allowed);
        Assert.False(StuckCover.Combine(hoursAllow: true, byParent: false, stuck: true, reprieved: false).Allowed);
    }

    // ---------- The cover's life: warn -> lock -> cover -> lock, driven like PcHoursService does ----------

    private const string Who = "S-1-5-21-child";

    private static PcLockState Step(PcLockTracker t, long now, bool stuck, bool reprieved = false, long? coverSeen = null)
    {
        var (allowed, _) = StuckCover.Combine(hoursAllow: true, byParent: false, stuck, reprieved);
        return t.Check(Who, inUse: true, allowed, endsIn: null, now, coverSeen);
    }

    [Fact]
    public void WarnsThenLocksThenCoversThenLocksAgain()
    {
        var t = new PcLockTracker();
        long now = 10_000;
        Assert.Equal(PcLockStep.None, Step(t, now, stuck: false).Step); // Using the PC, nothing stuck.

        now += 1000;
        Assert.Equal(PcLockStep.Warn, Step(t, now, stuck: true).Step); // App sticks: a minute's warning first (PD1a).

        now += (long)PcLockTracker.ShortNotice.TotalMilliseconds;
        Assert.Equal(PcLockStep.Lock, Step(t, now, stuck: true).Step); // Then Windows' lock.

        t.Check(Who, inUse: false, allowed: false, endsIn: null, now); // The service notes the screen is locked.
        now += 1000;
        Assert.Equal(PcLockStep.Cover, Step(t, now, stuck: true).Step); // Signs back in: the cover goes up.

        now += (long)PcLockTracker.CoverDueIn.TotalMilliseconds + 1000;
        Assert.Equal(PcLockStep.Lock, Step(t, now, stuck: true, coverSeen: null).Step); // Cover never seen (closed): back to the lock.
    }

    [Fact]
    public void ClosingTheAppAtTheWarningClearsItWithNoLock()
    {
        var t = new PcLockTracker();
        long now = 10_000;
        Step(t, now, stuck: false);
        now += 1000;
        Assert.Equal(PcLockStep.Warn, Step(t, now, stuck: true).Step);
        now += 1000;
        // The child closes the app: the session is allowed again and nothing locks.
        Assert.Equal(PcLockStep.None, Step(t, now, stuck: false).Step);
    }

    [Fact]
    public void AReprievedPersonIsNotCoveredWhileTheAppStaysStuck()
    {
        var t = new PcLockTracker();
        long now = 10_000;
        Step(t, now, stuck: false);
        now += 1000;
        // App is stuck but a parent just typed the PIN: no warning, no cover.
        Assert.Equal(PcLockStep.None, Step(t, now, stuck: true, reprieved: true).Step);
    }

    [Fact]
    public void OnePersonsStuckAppDoesNotCoverAnother()
    {
        var t = new PcLockTracker();
        long now = 10_000;
        t.Check("A", inUse: true, allowed: true, endsIn: null, now);
        t.Check("B", inUse: true, allowed: true, endsIn: null, now);
        now += 1000;
        // A has a stuck app, B does not.
        Assert.Equal(PcLockStep.Warn, t.Check("A", true, StuckCover.Combine(true, false, true, false).Allowed, null, now).Step);
        Assert.Equal(PcLockStep.None, t.Check("B", true, StuckCover.Combine(true, false, false, false).Allowed, null, now).Step);
    }

    // ---------- SD5: one person's whole look through StuckCover.Look, the exact path PcHoursService takes, hours on AND off ----------

    private static (PcLockState State, PcLockReason Reason, bool Allowed) Look(
        PcLockTracker t, StuckWarnings w, long now, bool hoursAllow, bool stuck, bool reprieved = false, long? coverSeen = null) =>
        StuckCover.Look(t, w, Who, present: true, hoursAllow, byParent: false, stuck, reprieved, endsIn: null, now, coverSeen);

    [Fact]
    public void HoursOffThenAStickWarnsFirstNotCovers() // SD1
    {
        var t = new PcLockTracker();
        var w = new StuckWarnings();
        long now = 1000;
        // Account hours off: the loop still runs every second with allowed = true, so the tracker hears the person is allowed.
        for (var i = 0; i < 5; i++, now += 1000)
        {
            var ok = Look(t, w, now, hoursAllow: true, stuck: false);
            Assert.Equal(PcLockStep.None, ok.State.Step);
            Assert.Equal(PcLockReason.Hours, ok.Reason);
            Assert.True(ok.Allowed);
        }
        // Now a blocked app sticks: a one-minute WARNING comes first, not the full cover at once.
        var look = Look(t, w, now, hoursAllow: true, stuck: true);
        Assert.Equal(PcLockStep.Warn, look.State.Step);
        Assert.Equal(PcLockReason.Stuck, look.Reason);
        Assert.False(look.Allowed);
    }

    [Fact]
    public void HoursOffAStuckWarningLastsAMinuteNotTwoSeconds() // SC2 through Look
    {
        var t = new PcLockTracker();
        var w = new StuckWarnings();
        long now = 1000;
        Look(t, w, now, hoursAllow: true, stuck: false); // allowed
        now += 1000;
        Assert.Equal(PcLockStep.Warn, Look(t, w, now, hoursAllow: true, stuck: true).State.Step); // sticks -> warning
        now += 2000; // two seconds on
        Assert.Equal(PcLockStep.Warn, Look(t, w, now, hoursAllow: true, stuck: true).State.Step); // still a warning, not locked
        now += (long)PcLockTracker.ShortNotice.TotalMilliseconds;
        Assert.Equal(PcLockStep.Lock, Look(t, w, now, hoursAllow: true, stuck: true).State.Step); // after the minute, the lock
    }

    [Fact]
    public void HoursOnOutsideTheHoursWinsOverAStuckApp() // hours-on path through Look (PD13)
    {
        var t = new PcLockTracker();
        var w = new StuckWarnings();
        long now = 1000;
        Assert.Equal(PcLockStep.None, Look(t, w, now, hoursAllow: true, stuck: false).State.Step);
        now += 1000;
        // Outside the hours AND an app is stuck: the hours own it, so the reason is Hours, not Stuck.
        var outside = Look(t, w, now, hoursAllow: false, stuck: true);
        Assert.Equal(PcLockReason.Hours, outside.Reason);
        Assert.False(outside.Allowed);
    }

    [Fact]
    public void HoursOffAQuickReopenSkipsTheRepeatWarning() // SC2/SD1 join: reopen within 30 min goes straight to the cover
    {
        var t = new PcLockTracker();
        var w = new StuckWarnings();
        long now = 1000;
        Look(t, w, now, hoursAllow: true, stuck: false); // allowed
        now += 1000;
        Look(t, w, now, hoursAllow: true, stuck: true); // sticks -> warning (warned recorded)
        now += 1000;
        Look(t, w, now, hoursAllow: true, stuck: false); // app closed within the episode
        now += 60_000; // a minute later, well within 30 minutes
        // Reopened: the minute's warning is skipped (atOnce), so it locks at once instead of warning again...
        Assert.Equal(PcLockStep.Lock, Look(t, w, now, hoursAllow: true, stuck: true).State.Step);
        t.Check(Who, inUse: false, allowed: false, endsIn: null, now); // screen locked
        now += 1000;
        // ...and signing back in brings the cover straight up.
        Assert.Equal(PcLockStep.Cover, Look(t, w, now, hoursAllow: true, stuck: true).State.Step);
    }
}
