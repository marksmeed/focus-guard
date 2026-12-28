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
        Assert.Empty(Look(tracker, Now.AddMinutes(1).AddSeconds(-10), Sam, Mum));
        // Noted a little later, with its own time.
        Assert.Equal(new[] { new ActivityEntry(Now.AddMinutes(1).AddSeconds(-10), ActivityType.SignedIn, "Mum") }, Look(tracker, Now.AddMinutes(1), Sam, Mum));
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
        var news = Look(tracker, Now.AddSeconds(2), again).Concat(Look(tracker, Now.AddSeconds(4), again)).Concat(Look(tracker, Now.AddSeconds(12), again));
        Assert.Equal(new[] { ActivityType.SignedOut, ActivityType.SignedIn }, news.OrderBy(e => e.At).Select(e => e.Kind));
    }

    [Fact]
    public void Someone_seen_only_once_still_signed_out_after_signing_in()
    {
        var tracker = new SignInTracker(null);
        Look(tracker, Now);
        Look(tracker, Now.AddSeconds(2), Sam);
        Look(tracker, Now.AddSeconds(4));
        var news = Look(tracker, Now.AddSeconds(6));
        Assert.Equal(new[] { ActivityType.SignedIn, ActivityType.SignedOut }, news.Select(e => e.Kind));
        Assert.True(news[1].At > news[0].At);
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
        List<ActivityEntry> After(int seconds) => tracker.Look(new[] { again with { Since = again.Since.AddHours(1) } }, morning.AddSeconds(seconds), morning.AddHours(1).AddSeconds(seconds));
        Assert.Empty(After(0));
        Assert.Equal(new ActivityEntry(Now.AddMilliseconds(1), ActivityType.SignedOut, "Sam", SignInTracker.AboutThen), Assert.Single(After(2)));
        Assert.Equal(new ActivityEntry(morning.AddSeconds(-20), ActivityType.SignedIn, "Sam"), Assert.Single(After(10)));
    }

    [Fact]
    public void A_changed_clock_cant_put_signing_in_outside_the_time_nothing_was_looking()
    {
        DateTimeOffset NotedAt(DateTimeOffset since, DateTimeOffset at)
        {
            var tracker = new SignInTracker(new(Now, new()));
            Look(tracker, at, Sam with { Since = since });
            return Assert.Single(Look(tracker, at.AddSeconds(10), Sam with { Since = since })).At;
        }
        var back = Now.AddHours(1);
        Assert.Equal(Now, NotedAt(Sam.Since, back));
        Assert.Equal(back, NotedAt(back.AddDays(3), back));
    }

    [Theory]
    [InlineData(0, 20, true)]     // Locked from the start.
    [InlineData(6, 20, true)]     // The lock came a moment after signing in.
    [InlineData(null, 20, false)] // Never locked.
    [InlineData(0, 600, false)]   // Signed in long before FocusGuard could look, so they may have locked it themselves.
    public void Signing_in_that_Windows_may_have_done_by_itself_says_so(int? lockedAfter, int signedInAgo, bool says)
    {
        var start = Now.AddHours(11);
        var tracker = new SignInTracker(new(Now, new()));
        var sam = Sam with { Since = start.AddSeconds(-signedInAgo) };
        var news = new List<ActivityEntry>();
        for (var s = 0; s <= 20; s += 2)
            news.AddRange(tracker.Look(new[] { sam with { Locked = s >= lockedAfter } }, start.AddSeconds(s), start.AddSeconds(s), justStarted: true));
        Assert.Equal(new ActivityEntry(sam.Since, ActivityType.SignedIn, "Sam", says ? SignInTracker.ByWindows : null), Assert.Single(news, e => e.Kind == ActivityType.SignedIn));
        // A lock that the entry already tells about isn't noted again.
        Assert.Equal(lockedAfter is not null && !says, news.Any(e => e.Kind == ActivityType.ScreenLocked));
    }

    private static readonly SignedInPerson Away = Sam with { Locked = true };

    [Fact]
    public void Locking_and_unlocking_are_noted_with_their_times()
    {
        var tracker = new SignInTracker(null);
        Look(tracker, Now, Sam);
        Assert.Empty(Look(tracker, Now.AddSeconds(2), Away));
        Assert.Equal(new ActivityEntry(Now.AddSeconds(2), ActivityType.ScreenLocked, "Sam"), Assert.Single(Look(tracker, Now.AddSeconds(4), Away)));
        Assert.Empty(Look(tracker, Now.AddSeconds(6), Away));
        Assert.Empty(Look(tracker, Now.AddSeconds(8), Sam));
        Assert.Equal(new ActivityEntry(Now.AddSeconds(8), ActivityType.ScreenUnlocked, "Sam"), Assert.Single(Look(tracker, Now.AddSeconds(10), Sam)));
    }

    [Fact]
    public void One_look_with_a_wrong_answer_isnt_a_lock()
    {
        var tracker = new SignInTracker(null);
        Look(tracker, Now, Sam);
        Look(tracker, Now.AddSeconds(2), Away);
        Assert.Empty(Look(tracker, Now.AddSeconds(4), Sam));
        Assert.Empty(Look(tracker, Now.AddSeconds(6), Away));
    }

    [Fact]
    public void A_screen_locked_when_FocusGuard_first_runs_isnt_news()
    {
        var tracker = new SignInTracker(null);
        Look(tracker, Now, Away);
        Assert.Empty(Look(tracker, Now.AddSeconds(2), Away));
    }

    [Fact]
    public void A_PC_that_slept_was_locked_when_it_was_last_awake()
    {
        var tracker = new SignInTracker(null);
        Look(tracker, Now, Sam);
        var woke = Now.AddHours(9);
        Look(tracker, woke, Away);
        Assert.Equal(new ActivityEntry(Now.AddMilliseconds(1), ActivityType.ScreenLocked, "Sam", SignInTracker.BeforeSleep), Assert.Single(Look(tracker, woke.AddSeconds(2), Away)));
    }

    [Fact]
    public void The_lock_is_kept_over_a_restart_of_FocusGuard()
    {
        var tracker = new SignInTracker(null);
        Look(tracker, Now, Away);
        var same = new SignInTracker(tracker.Notes);
        Look(same, Now.AddMinutes(5), Away);
        Assert.Empty(Look(same, Now.AddMinutes(5).AddSeconds(2), Away));
        var back = new SignInTracker(tracker.Notes);
        Look(back, Now.AddMinutes(5), Sam);
        Assert.Equal(new ActivityEntry(Now.AddMinutes(5), ActivityType.ScreenUnlocked, "Sam", SignInTracker.UnlockedBefore), Assert.Single(Look(back, Now.AddMinutes(5).AddSeconds(2), Sam)));
    }

    [Theory]
    [InlineData(10, true)] // Turned on with Fast Startup: the PC seems to have been on all along.
    [InlineData(0, false)]
    public void A_long_gap_counts_as_the_PC_starting(int hoursOff, bool says)
    {
        var tracker = new SignInTracker(null);
        Look(tracker, Now);
        var on = Now.AddHours(hoursOff).AddSeconds(2);
        Look(tracker, on);
        var sam = Away with { Since = on.AddSeconds(3) };
        Look(tracker, on.AddSeconds(4), sam);
        Assert.Equal(says ? SignInTracker.ByWindows : null, Assert.Single(Look(tracker, on.AddSeconds(14), sam)).Detail);
    }

    [Fact]
    public void Unlocking_after_Windows_signed_in_by_itself_is_noted()
    {
        var tracker = new SignInTracker(null);
        Look(tracker, Now);
        var sam = Away with { Since = Now.AddSeconds(1) };
        for (var s = 2; s <= 12; s += 2) tracker.Look(new[] { sam }, Now.AddSeconds(s), Now.AddSeconds(s), justStarted: true);
        Look(tracker, Now.AddSeconds(14), sam with { Locked = false });
        Assert.Equal(ActivityType.ScreenUnlocked, Assert.Single(Look(tracker, Now.AddSeconds(16), sam with { Locked = false })).Kind);
    }

    [Fact]
    public void Someone_not_noted_yet_is_found_again_after_a_restart()
    {
        var tracker = new SignInTracker(null);
        Look(tracker, Now);
        var sam = Sam with { Since = Now.AddSeconds(1) };
        Look(tracker, Now.AddSeconds(2), sam);
        var after = new SignInTracker(tracker.Notes);
        Look(after, Now.AddSeconds(20), sam);
        Assert.Equal(ActivityType.SignedIn, Assert.Single(Look(after, Now.AddSeconds(30), sam)).Kind);
    }

    [Fact]
    public void Locking_doesnt_push_the_rest_off_a_list()
    {
        var entries = Enumerable.Range(0, 100).Select(i => new ActivityEntry(Now.AddMinutes(-i), i % 10 == 9 ? ActivityType.Blocked : ActivityType.ScreenLocked, $"{i}")).ToList();
        var sent = SignInTracker.Newest(entries, 15, screens: 5);
        Assert.Equal(new[] { "0", "1", "2", "3", "4", "9", "19", "29", "39", "49", "59", "69", "79", "89", "99" }, sent.Select(e => e.ItemName));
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
