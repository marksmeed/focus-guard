using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class StuckWarningsTests
{
    private const string Who = "S-1-5-21-child";
    private static long Ms(TimeSpan t) => (long)t.TotalMilliseconds;

    [Fact]
    public void TheFirstStickGetsTheWarning()
    {
        var w = new StuckWarnings();
        long now = 10_000;
        Assert.False(w.SkipWarning(Who, true, now)); // No earlier warning: don't skip.
        w.Note(Who, stuck: true, warningShown: true, now);
    }

    [Fact]
    public void AQuickReopenSkipsTheWarningButALaterOneDoesNot()
    {
        var w = new StuckWarnings();
        long now = 10_000;
        w.SkipWarning(Who, true, now);
        w.Note(Who, stuck: true, warningShown: true, now); // Warned during the episode.
        now += 5_000;
        w.Note(Who, stuck: false, warningShown: false, now); // App closed: episode ends now.

        var soon = now + Ms(TimeSpan.FromMinutes(5));
        Assert.True(w.SkipWarning(Who, true, soon)); // Reopened within 30 min: skip the warning.
        w.Note(Who, stuck: true, warningShown: false, soon);
        w.Note(Who, stuck: false, warningShown: true, soon + 1000); // warned again, ends again

        var later = soon + 1000 + Ms(TimeSpan.FromMinutes(31));
        Assert.False(w.SkipWarning(Who, true, later)); // More than 30 min on: warn again.
    }

    [Fact]
    public void AnEpisodeWithNoWarningStartsNoClock()
    {
        var w = new StuckWarnings();
        long now = 10_000;
        w.Note(Who, stuck: true, warningShown: false, now); // Stuck but never warned (e.g. reprieved throughout).
        now += 1000;
        w.Note(Who, stuck: false, warningShown: false, now); // Ends with no warning recorded.
        // A later stick still gets its warning, because the earlier episode never warned.
        Assert.False(w.SkipWarning(Who, true, now + Ms(TimeSpan.FromMinutes(1))));
    }

    [Fact]
    public void StayingStuckNeverSkips()
    {
        var w = new StuckWarnings();
        long now = 10_000;
        w.Note(Who, stuck: true, warningShown: true, now);
        now += 1000;
        // Still stuck (not a fresh stick), so SkipWarning is false even right after a warning.
        Assert.False(w.SkipWarning(Who, true, now));
    }

    [Fact]
    public void JustStuckIsTrueOnlyOnAFreshStick()
    {
        var w = new StuckWarnings();
        long now = 10_000;
        Assert.True(w.JustStuck(Who, true)); // First look it's stuck: fresh stick.
        w.Note(Who, stuck: true, warningShown: true, now);
        Assert.False(w.JustStuck(Who, true)); // Still stuck: not fresh.
        Assert.False(w.JustStuck(Who, false)); // Not stuck at all.
    }

    [Fact]
    public void ForgetDropsPeopleWhoLeft()
    {
        var w = new StuckWarnings();
        long now = 10_000;
        w.Note(Who, stuck: true, warningShown: true, now);
        w.Note(Who, stuck: false, warningShown: false, now + 1000);
        w.Forget(new[] { "someone-else" }); // Who is not in the list, so is dropped.
        var soon = now + 1000 + Ms(TimeSpan.FromMinutes(5));
        Assert.False(w.SkipWarning(Who, true, soon)); // Forgotten: back to a fresh start, no skip.
    }
}
