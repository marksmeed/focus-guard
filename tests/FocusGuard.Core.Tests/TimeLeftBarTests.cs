namespace FocusGuard.Core.Tests;

public class TimeLeftBarTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 22, 18, 0, 0, TimeSpan.Zero);
    private readonly TimeLeftBar _bar = new();

    private static ClosingSoon Ends(string name, int seconds, bool grace = false) => new(name.ToLowerInvariant(), name, Start.AddSeconds(seconds), null, grace);

    private TimeLeftNotice? At(int second, DateTimeOffset? pc, bool full, params ClosingSoon[] closing) => _bar.Update(closing, pc, full, Start.AddSeconds(second));

    [Fact]
    public void The_first_warning_goes_away_and_the_last_minute_stays()
    {
        var game = Ends("Minecraft", 300);
        Assert.Equal(new TimeLeftNotice("Minecraft closes in 5 minutes", true, false), At(0, null, false, game));
        Assert.False(At(10, null, false, game)!.Announce);
        Assert.Null(At(16, null, false, game));
        Assert.Null(At(200, null, false, game));
        Assert.Equal(new TimeLeftNotice("Minecraft closes in 75 seconds", true, true), At(225, null, false, game));
        Assert.Equal(new TimeLeftNotice("Minecraft closes in 1 second", false, true), At(299, null, false, game));
        Assert.Equal("Minecraft closes now", At(301, null, false, game)!.Title);
        Assert.Null(At(302, null, false));
    }

    [Fact]
    public void A_countdown_shows_only_over_a_full_screen_window()
    {
        var game = Ends("Minecraft", 30, grace: true);
        Assert.Null(At(0, null, false, game));
        Assert.True(At(1, null, true, game)!.Announce);
    }

    [Fact]
    public void The_end_of_the_time_is_announced_again_when_the_countdown_starts()
    {
        At(230, null, true, Ends("Minecraft", 300));
        Assert.Equal(new TimeLeftNotice("Minecraft closes in 29 seconds", true, true), At(301, null, true, Ends("Minecraft", 330, grace: true)));
    }

    [Fact]
    public void More_time_takes_the_bar_away_and_it_comes_back_later()
    {
        Assert.NotNull(At(250, null, true, Ends("Minecraft", 300)));
        Assert.Null(At(260, null, true));
        Assert.True(At(1800, null, true, Ends("Minecraft", 2100))!.Announce);
    }

    [Fact]
    public void A_second_more_or_less_does_not_announce_it_again()
    {
        Assert.True(At(0, Start.AddSeconds(75), false)!.Announce);
        Assert.False(At(1, Start.AddSeconds(77), false)!.Announce);
        Assert.False(At(2, Start.AddSeconds(76), false)!.Announce);
    }

    [Fact]
    public void Only_what_closes_next_is_named()
    {
        Assert.Equal("Steam and Minecraft close in 60 seconds", At(0, null, true, Ends("Steam", 60), Ends("Minecraft", 61), Ends("Roblox", 70))!.Title);
        Assert.Equal("Steam and 2 more close in 59 seconds", At(1, null, true, Ends("Steam", 60), Ends("Minecraft", 60), Ends("Roblox", 60))!.Title);
    }

    [Fact]
    public void The_same_name_is_said_once()
    {
        var two = new[] { Ends("Minecraft", 60), new ClosingSoon("other", "Minecraft", Start.AddSeconds(60)) };
        Assert.Equal("Minecraft closes in 60 seconds", At(0, null, true, two)!.Title);
    }

    [Fact]
    public void The_PC_locking_comes_first_when_both_end_together()
    {
        Assert.Equal("This PC locks in 60 seconds", At(0, Start.AddSeconds(60), true, Ends("Minecraft", 60))!.Title);
        Assert.Equal("Minecraft closes in 59 seconds", At(1, Start.AddSeconds(600), true, Ends("Minecraft", 60))!.Title);
    }
}
