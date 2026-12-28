namespace FocusGuard.Core.Tests;

public class AskAnswerTests
{
    private static readonly DateTimeOffset Now = new(new DateTime(2026, 12, 25, 15, 0, 0, DateTimeKind.Local));

    private static StatusInfo Waiting(params string[] rules) => new() { PendingRequests = rules.Select(r => new TimeRequest(Now.AddMinutes(-2), r, r, 60)).ToList() };

    private static StatusInfo Allowed(int minutes, string source, params string[] rules) => new()
    {
        ActiveOverrides = rules.Select(r => new Override { Kind = OverrideKind.UnlockItem, RuleId = r, Until = Now.AddMinutes(minutes), Source = source }).ToList(),
    };

    [Fact]
    public void Says_the_time_allowed_not_the_time_asked_for() =>
        Assert.Equal(new AskAnswer("Minecraft is allowed", "For 15 minutes, until 15:15."), Assert.Single(AskAnswer.Between(Waiting("Minecraft"), Allowed(15, "phone", "Minecraft"), Now)));

    [Fact]
    public void A_few_seconds_later_it_is_still_the_same_number_of_minutes() =>
        Assert.StartsWith("For 15 minutes,", Assert.Single(AskAnswer.Between(Waiting("Minecraft"), Allowed(15, "phone", "Minecraft"), Now.AddSeconds(5))).Text);

    [Fact]
    public void Several_apps_get_one_message_that_counts_only_the_allowed_ones()
    {
        Assert.Equal("2 apps are allowed", Assert.Single(AskAnswer.Between(Waiting("a", "b", "c"), Allowed(30, "phone", "a", "b"), Now)).Title);
        Assert.Equal("b is allowed", Assert.Single(AskAnswer.Between(Waiting("a", "b"), Allowed(30, "phone", "b"), Now)).Title);
    }

    [Fact]
    public void All_day_says_until_midnight() =>
        Assert.Equal("Until midnight.", Assert.Single(AskAnswer.Between(Waiting("a"), Allowed(9 * 60, "phone", "a"), Now)).Text);

    [Fact]
    public void Says_nothing_when_nothing_was_allowed_from_a_phone()
    {
        Assert.Empty(AskAnswer.Between(null, Allowed(15, "phone", "a"), Now)); // Just signed in.
        Assert.Empty(AskAnswer.Between(Waiting("a"), new StatusInfo(), Now)); // Turned down.
        Assert.Empty(AskAnswer.Between(Waiting("a"), Allowed(15, "pin", "a"), Now)); // The parent is at the PC.
        Assert.Empty(AskAnswer.Between(new StatusInfo(), Allowed(15, "phone", "a"), Now)); // Nobody asked.
        var running = Allowed(15, "phone", "a");
        Assert.Empty(AskAnswer.Between(running with { PendingRequests = Waiting("a").PendingRequests }, running, Now)); // Asked for more, and turned down.
    }

    [Fact]
    public void A_long_name_is_cut_to_fit() =>
        Assert.Equal("A program with a very l… is allowed", Assert.Single(AskAnswer.Between(Waiting("A program with a very long name"), Allowed(15, "phone", "A program with a very long name"), Now)).Title);

    [Fact]
    public void Extra_time_for_revision_says_where_to_start_it()
    {
        static StatusInfo Ready(int minutes) => new() { Day = new DaySummary { Reward = new RewardCard("Games", "GO 4 Schools", 60, 20, 0, 0, minutes, minutes > 0, false, null, "", "") } };
        Assert.Equal(new AskAnswer("You earned extra time", "20 minutes of Games. Click the FocusCollie shield by the clock to start it."), Assert.Single(AskAnswer.Between(Ready(0), Ready(20), Now)));
        Assert.Empty(AskAnswer.Between(Ready(20), Ready(0), Now)); // Started.
        Assert.Empty(AskAnswer.Between(null, Ready(20), Now));
    }
}
