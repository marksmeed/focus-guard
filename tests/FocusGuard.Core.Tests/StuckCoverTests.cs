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
}
