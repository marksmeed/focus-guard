namespace FocusGuard.Core.Tests;

public class ListCheckTests
{
    private static List<ListInUse> Lists(int programs, int groups) => new() { new("Known programs", programs, null), new("App groups", groups, null) };

    [Theory]
    [InlineData(7, 2, "", "All lists are up to date.")]
    [InlineData(8, 2, "", "Updated just now: Known programs.")]
    [InlineData(8, 3, "", "Updated just now: Known programs, App groups.")]
    [InlineData(7, 2, "App groups", "Couldn't check: App groups. The other lists are up to date.")]
    [InlineData(8, 2, "App groups", "Updated just now: Known programs. Couldn't check: App groups.")]
    [InlineData(7, 2, "Known programs,App groups", "Couldn't check just now. Is this PC online?")]
    public void ItSaysWhatTheCheckFound(int programs, int groups, string missed, string said) =>
        Assert.Equal(said, ListCheck.Result(Lists(7, 2), Lists(programs, groups), missed.Split(',', StringSplitOptions.RemoveEmptyEntries)));
}
