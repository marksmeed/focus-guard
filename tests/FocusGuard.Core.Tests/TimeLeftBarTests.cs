namespace FocusGuard.Core.Tests;

public class TimeLeftBarTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 22, 18, 0, 0, TimeSpan.Zero);
    private readonly TimeLeftBar _bar = new();

    private static ClosingSoon Ends(string name, int seconds, bool grace = false) => new(name.ToLowerInvariant(), name, Start.AddSeconds(seconds), null, grace);

    private TimeLeftNotice? At(int second, DateTimeOffset? pc, params ClosingSoon[] closing) => _bar.Update(closing, pc, Start.AddSeconds(second));

    [Fact]
    public void The_first_warning_goes_away_and_the_last_minute_stays()
    {
        var game = Ends("Minecraft", 300);
        Assert.Equal(new TimeLeftNotice("Minecraft closes in 5 minutes", true, false), At(0, null, game));
        Assert.False(At(10, null, game)!.Announce);
        Assert.Null(At(16, null, game));
        Assert.Null(At(200, null, game));
        Assert.Equal(new TimeLeftNotice("Minecraft closes in 75 seconds", true, true), At(225, null, game));
        Assert.Equal(new TimeLeftNotice("Minecraft closes in 1 second", false, true), At(299, null, game));
        Assert.Equal("Minecraft closes now", At(301, null, game)!.Title);
        Assert.Null(At(302, null));
    }

    [Fact]
    public void A_longer_notice_shows_again_with_five_minutes_left()
    {
        var game = Ends("Minecraft", 600);
        Assert.Equal(new TimeLeftNotice("Minecraft closes in 10 minutes", true, false), At(0, null, game));
        Assert.Null(At(20, null, game));
        Assert.Equal(new TimeLeftNotice("Minecraft closes in 5 minutes", true, false), At(301, null, game));
        Assert.Null(At(320, null, game));
        Assert.True(At(530, null, game)!.Announce);
    }

    [Fact]
    public void The_PC_locking_has_no_warning_in_between()
    {
        Assert.NotNull(At(0, Start.AddSeconds(600)));
        Assert.Null(At(301, Start.AddSeconds(600)));
        Assert.NotNull(At(530, Start.AddSeconds(600)));
    }

    [Fact]
    public void A_countdown_shows_all_the_way()
    {
        var game = Ends("Minecraft", 120, grace: true);
        Assert.Equal(new TimeLeftNotice("Minecraft closes in 2 minutes", true, false), At(0, null, game));
        Assert.Equal(new TimeLeftNotice("Minecraft closes in 80 seconds", false, false), At(40, null, game));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Going_away_and_coming_back_is_announced_once(bool grace)
    {
        var site = Ends("YouTube", 60, grace);
        Assert.True(At(0, null, site)!.Announce);
        for (var second = 2; second < 50; second += 4)
        {
            Assert.Null(At(second, null));
            Assert.False(At(second + 2, null, site)!.Announce);
        }
    }

    [Fact]
    public void The_first_warning_does_not_come_back_with_the_tab()
    {
        var site = Ends("YouTube", 300);
        Assert.NotNull(At(0, null, site));
        Assert.Null(At(20, null));
        Assert.Null(At(30, null, site));
    }

    [Fact]
    public void The_end_of_the_time_is_announced_again_when_the_countdown_starts()
    {
        At(230, null, Ends("Minecraft", 300));
        Assert.Equal(new TimeLeftNotice("Minecraft closes in 29 seconds", true, true), At(301, null, Ends("Minecraft", 330, grace: true)));
    }

    [Fact]
    public void More_time_takes_the_bar_away_and_it_comes_back_later()
    {
        Assert.NotNull(At(250, null, Ends("Minecraft", 300)));
        Assert.Null(At(260, null));
        Assert.True(At(1800, null, Ends("Minecraft", 2100))!.Announce);
    }

    [Fact]
    public void A_second_more_or_less_does_not_announce_it_again()
    {
        Assert.True(At(0, Start.AddSeconds(75))!.Announce);
        Assert.False(At(1, Start.AddSeconds(77))!.Announce);
        Assert.False(At(2, Start.AddSeconds(76))!.Announce);
    }

    [Fact]
    public void Only_what_closes_next_is_named()
    {
        Assert.Equal("Steam and Minecraft close in 60 seconds", At(0, null, Ends("Steam", 60), Ends("Minecraft", 61), Ends("Roblox", 70))!.Title);
        Assert.Equal("Steam and 2 more close in 59 seconds", At(1, null, Ends("Steam", 60), Ends("Minecraft", 60), Ends("Roblox", 60))!.Title);
    }

    [Fact]
    public void The_same_name_is_said_once()
    {
        var two = new[] { Ends("Minecraft", 60), new ClosingSoon("other", "Minecraft", Start.AddSeconds(60)) };
        Assert.Equal("Minecraft closes in 60 seconds", At(0, null, two)!.Title);
    }

    [Fact]
    public void The_PC_locking_comes_first_when_both_end_together()
    {
        Assert.Equal("Your account locks in 60 seconds", At(0, Start.AddSeconds(60), Ends("Minecraft", 60))!.Title);
        Assert.Equal("Minecraft closes in 59 seconds", At(1, Start.AddSeconds(600), Ends("Minecraft", 60))!.Title);
    }
}
