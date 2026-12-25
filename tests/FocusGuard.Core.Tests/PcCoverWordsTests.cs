using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class PcCoverWordsTests
{
    private static DateTimeOffset At(int day, int hour, int minute, int second = 0) => new(2026, 12, day, hour, minute, second, TimeSpan.Zero);

    [Fact]
    public void Before_the_start_time_it_counts_down()
    {
        var words = PcCoverWords.For(At(23, 7, 42, 30).AddMilliseconds(400), At(23, 9, 0), "Sam");
        Assert.Equal(new PcCoverWords("07:42", "Wednesday 23 December", "Good morning, Sam", "You can use this account again at", "09:00", "today", "1 hour 18 minutes to go", true, false), words);
        Assert.Equal("09:00 today", words.OpensAt);
    }

    [Fact]
    public void After_the_end_time_it_says_good_night_and_when()
    {
        var words = PcCoverWords.For(At(23, 21, 15), At(24, 9, 0), "Sam");
        Assert.Equal(("Good night, Sam", "09:00", "tomorrow, Thursday", "11 hours 45 minutes to go", true), (words.Greeting, words.Big, words.Day, words.ToGo, words.Night));
        words = PcCoverWords.For(At(24, 2, 0), At(24, 9, 0), "Sam");
        Assert.Equal(("Good night, Sam", "09:00", "today", "7 hours to go", true), (words.Greeting, words.Big, words.Day, words.ToGo, words.Night));
    }

    [Theory]
    [InlineData(5, 0, "Good morning", "11 hours to go")]
    [InlineData(14, 0, "Good afternoon", "2 hours to go")]
    [InlineData(14, 59, "Good afternoon", "1 hour 1 minute to go")]
    [InlineData(15, 30, "Good afternoon", "30 minutes to go")]
    [InlineData(16, 0, "Good afternoon", "Less than a minute to go")]
    public void The_greeting_and_the_wait_follow_the_clock(int hour, int minute, string greeting, string wait)
    {
        var words = PcCoverWords.For(At(23, hour, minute), At(23, 16, 0), " ");
        Assert.Equal((greeting, wait), (words.Greeting, words.ToGo));
    }

    [Fact]
    public void An_evening_that_opens_again_today_is_not_bedtime()
    {
        var words = PcCoverWords.For(At(23, 18, 30), At(23, 19, 0), null);
        Assert.Equal(("Good evening", "30 minutes to go"), (words.Greeting, words.ToGo));
    }

    [Fact]
    public void Later_days_are_named()
    {
        Assert.Equal(("on Saturday", ""), (PcCoverWords.For(At(23, 12, 0), At(26, 9, 0), "Sam").Day, PcCoverWords.For(At(23, 12, 0), At(26, 9, 0), "Sam").ToGo));
        Assert.Equal("09:00 on Wednesday 30 December", PcCoverWords.For(At(23, 12, 0), At(30, 9, 0), "Sam").OpensAt);
        var unknown = PcCoverWords.For(At(23, 12, 0), null, "Sam");
        Assert.Equal(("You can't use this account right now", "No time set yet", "", false), (unknown.Say, unknown.Big, unknown.OpensAt, unknown.HasTime));
    }

    [Fact]
    public void A_parents_own_lock_says_when_it_ends_or_that_nobody_has_said()
    {
        var words = PcCoverWords.For(At(23, 21, 0), null, "Sam", byParent: true);
        Assert.Equal(("A parent has locked this account", "No end time yet", "Ask them when it opens again", ""), (words.Say, words.Big, words.Day, words.ToGo));
        words = PcCoverWords.For(At(23, 14, 5), At(23, 15, 30), "Sam", byParent: true);
        Assert.Equal(("A parent has locked this account until", "15:30", "today", "1 hour 25 minutes to go"), (words.Say, words.Big, words.Day, words.ToGo));
    }

    [Fact]
    public void The_opening_time_is_shown_in_the_same_time_zone_as_the_clock()
    {
        var words = PcCoverWords.For(new DateTimeOffset(2026, 7, 1, 7, 0, 0, TimeSpan.FromHours(1)), new DateTimeOffset(2026, 7, 1, 8, 0, 0, TimeSpan.Zero), null);
        Assert.Equal(("09:00", "2 hours to go"), (words.Big, words.ToGo));
    }
}
