using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class SignInsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 16, 0, 0, TimeSpan.Zero);
    private static readonly SignedInPerson Sam = new(1, "Sam", Now.AddHours(-2));
    private static readonly SignedInPerson Mum = new(2, "Mum", Now.AddMinutes(1));

    private static List<ActivityEntry> Look(SignInTracker tracker, DateTimeOffset at, params SignedInPerson[] people) => tracker.Look(people, at, at);

    [Fact]
    public void Whoever_is_here_when_FocusGuard_first_runs_isnt_news() =>
        Assert.Empty(Look(new SignInTracker(null), Now, Sam));

    [Fact]
    public void Signing_in_and_out_are_noted_with_their_times()
    {
        var tracker = new SignInTracker(null);
        Look(tracker, Now, Sam);
        Assert.Equal(new[] { new ActivityEntry(Now.AddMinutes(1), ActivityType.SignedIn, "Mum") }, Look(tracker, Now.AddMinutes(1), Sam, Mum));
        Assert.Empty(Look(tracker, Now.AddMinutes(1).AddSeconds(2), Sam, Mum));
        Assert.Empty(Look(tracker, Now.AddMinutes(1).AddSeconds(4), Mum));
        // The time is when they were last seen.
        Assert.Equal(new[] { new ActivityEntry(Now.AddMinutes(1).AddSeconds(2).AddMilliseconds(1), ActivityType.SignedOut, "Sam") }, Look(tracker, Now.AddMinutes(1).AddSeconds(6), Mum));
        Assert.Empty(Look(tracker, Now.AddMinutes(1).AddSeconds(8), Mum));
    }

    [Fact]
    public void One_look_without_an_answer_isnt_signing_out()
    {
        var tracker = new SignInTracker(null);
        Look(tracker, Now, Sam);
        Assert.Empty(Look(tracker, Now.AddSeconds(2)));
        Assert.Empty(Look(tracker, Now.AddSeconds(4), Sam));
        Assert.Empty(Look(tracker, Now.AddSeconds(6)));
    }

    [Fact]
    public void Signing_out_and_straight_back_in_is_both()
    {
        var tracker = new SignInTracker(null);
        Look(tracker, Now, Sam);
        var again = Sam with { Since = Now.AddSeconds(1) };
        var news = Look(tracker, Now.AddSeconds(2), again).Concat(Look(tracker, Now.AddSeconds(4), again));
        Assert.Equal(new[] { ActivityType.SignedOut, ActivityType.SignedIn }, news.OrderBy(e => e.At).Select(e => e.Kind));
    }

    [Fact]
    public void Someone_seen_only_once_still_signed_out_after_signing_in()
    {
        var tracker = new SignInTracker(null);
        Look(tracker, Now);
        var signedIn = Assert.Single(Look(tracker, Now.AddSeconds(2), Sam));
        Look(tracker, Now.AddSeconds(4));
        Assert.True(Assert.Single(Look(tracker, Now.AddSeconds(6))).At > signedIn.At);
    }

    [Fact]
    public void A_restart_of_FocusGuard_isnt_signing_in_again() =>
        Assert.Empty(Look(new SignInTracker(new(Now, new() { Sam })), Now.AddMinutes(5), Sam));

    [Fact]
    public void After_the_PC_was_off_both_are_noted_with_the_best_times_known()
    {
        var tracker = new SignInTracker(new(Now, new() { Sam }));
        var morning = Now.AddHours(16);
        var again = new SignedInPerson(1, "Sam", morning.AddSeconds(-20));
        // Windows' clock is an hour ahead: how long ago it was still counts.
        var first = tracker.Look(new[] { again with { Since = again.Since.AddHours(1) } }, morning, morning.AddHours(1));
        Assert.Equal(new ActivityEntry(morning.AddSeconds(-20), ActivityType.SignedIn, "Sam"), Assert.Single(first));
        var second = tracker.Look(new[] { again with { Since = again.Since.AddHours(1) } }, morning.AddSeconds(2), morning.AddHours(1).AddSeconds(2));
        Assert.Equal(new ActivityEntry(Now.AddMilliseconds(1), ActivityType.SignedOut, "Sam", SignInTracker.AboutThen), Assert.Single(second));
    }

    [Fact]
    public void A_changed_clock_cant_put_signing_in_outside_the_time_nothing_was_looking()
    {
        SignInTracker After() => new(new(Now, new()));
        var back = Now.AddHours(1);
        Assert.Equal(Now, Assert.Single(After().Look(new[] { Sam }, back, back)).At);
        Assert.Equal(back, Assert.Single(After().Look(new[] { Sam with { Since = back.AddDays(3) } }, back, back)).At);
    }

    [Fact]
    public void Who_is_here_is_kept_in_a_file()
    {
        var path = Path.Combine(Path.GetTempPath(), $"signed-in-{Guid.NewGuid():N}.json");
        try
        {
            Assert.Null(SignInNotes.Load(path));
            var tracker = new SignInTracker(null);
            var sam = Sam with { Since = Sam.Since.AddTicks(1234567) };
            Look(tracker, Now, sam);
            tracker.Notes.Save(path);
            Assert.Empty(Look(new SignInTracker(SignInNotes.Load(path)), Now.AddMinutes(1), sam));
            File.WriteAllText(path, "{ dam");
            Assert.Null(SignInNotes.Load(path));
        }
        finally { File.Delete(path); }
    }
}
