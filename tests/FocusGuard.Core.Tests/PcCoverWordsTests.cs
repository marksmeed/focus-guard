using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class PcCoverWordsTests
{
    private static DateTimeOffset At(int day, int hour, int minute, int second = 0) => new(2026, 12, day, hour, minute, second, TimeSpan.Zero);

    [Fact]
    public void Before_the_start_time_it_counts_down()
    {
        var words = PcCoverWords.For(At(23, 7, 42, 30), At(23, 9, 0), "Sam");
        Assert.Equal(new PcCoverWords("07:42", "Wednesday 23 December", "Good morning, Sam", "You can use your account from", "09:00", "1 hour 18 minutes to go", false), words);
    }

    [Fact]
    public void After_the_end_time_it_says_good_night()
    {
        var words = PcCoverWords.For(At(23, 21, 15), At(24, 9, 0), "Sam");
        Assert.Equal(("Good night, Sam", "09:00 tomorrow", "Sleep well", true), (words.Greeting, words.OpensAt, words.Note, words.Night));
        words = PcCoverWords.For(At(24, 2, 0), At(24, 9, 0), "Sam");
        Assert.Equal(("Good night, Sam", "09:00", "Sleep well", true), (words.Greeting, words.OpensAt, words.Note, words.Night));
    }

    [Theory]
    [InlineData(23, 5, 0, "Good morning", "")]
    [InlineData(23, 14, 0, "Good afternoon", "2 hours to go")]
    [InlineData(23, 14, 59, "Good afternoon", "1 hour 1 minute to go")]
    [InlineData(23, 15, 30, "Good afternoon", "30 minutes to go")]
    [InlineData(23, 16, 0, "Good afternoon", "Less than a minute to go")]
    public void The_greeting_and_the_wait_follow_the_clock(int day, int hour, int minute, string greeting, string note)
    {
        var words = PcCoverWords.For(At(day, hour, minute), At(day, 16, 0), " ");
        Assert.Equal(greeting, words.Greeting);
        if (note.Length > 0) Assert.Equal(note, words.Note);
    }

    [Fact]
    public void An_evening_that_opens_again_today_is_not_bedtime()
    {
        var words = PcCoverWords.For(At(23, 18, 30), At(23, 19, 0), null);
        Assert.Equal(("Good evening", "30 minutes to go"), (words.Greeting, words.Note));
    }

    [Fact]
    public void Later_days_are_named()
    {
        Assert.Equal("09:00 on Saturday", PcCoverWords.For(At(23, 12, 0), At(26, 9, 0), "Sam").OpensAt);
        Assert.Equal("09:00 on Wednesday 30 December", PcCoverWords.For(At(23, 12, 0), At(30, 9, 0), "Sam").OpensAt);
        var unknown = PcCoverWords.For(At(23, 12, 0), null, "Sam");
        Assert.Equal(("You can't use your account right now", "", ""), (unknown.Opens, unknown.OpensAt, unknown.Note));
    }

    [Fact]
    public void A_parents_own_lock_gives_no_time()
    {
        var words = PcCoverWords.For(At(23, 21, 0), null, "Sam", byParent: true);
        Assert.Equal(("A parent has locked your account", "", "Talk to them about when you can use it again"), (words.Opens, words.OpensAt, words.Note));
    }

    [Fact]
    public void The_opening_time_is_shown_in_the_same_time_zone_as_the_clock()
    {
        var now = new DateTimeOffset(2026, 7, 1, 7, 0, 0, TimeSpan.FromHours(1));
        Assert.Equal(("09:00", "2 hours to go"), (PcCoverWords.For(now, new DateTimeOffset(2026, 7, 1, 8, 0, 0, TimeSpan.Zero), null).OpensAt, PcCoverWords.For(now, new DateTimeOffset(2026, 7, 1, 8, 0, 0, TimeSpan.Zero), null).Note));
    }
}
