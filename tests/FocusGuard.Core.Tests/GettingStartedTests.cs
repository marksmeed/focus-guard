using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class GettingStartedTests
{
    private static List<AppGroup> StarterGroups() =>
        AppGroups.AddUtilities(AppGroups.Ensure(DefaultConfig.Create())).Groups;

    [Fact]
    public void ANewPcHasEveryStepLeft()
    {
        var status = new StatusInfo { Groups = StarterGroups(), SeenApps = { new SeenApp { Path = @"C:\Games\game.exe" } } };
        var items = GettingStarted.For(status, timesSeen: false);
        Assert.All(items, i => Assert.False(i.Done));
        Assert.True(GettingStarted.Show(items, hidden: false));
        Assert.False(GettingStarted.Show(items, hidden: true));
    }

    [Fact]
    public void APcThatHasDoneItAllNeverSeesTheCard()
    {
        var groups = StarterGroups().Select(g => g.Id == "games" ? g with { DailyLimitMinutes = 60 } : g).ToList();
        var status = new StatusInfo { Enabled = true, Groups = groups, Phones = { new PhoneSummary("p", "iPhone", DateTimeOffset.Now, true) } };
        var items = GettingStarted.For(status, timesSeen: false);
        Assert.All(items, i => Assert.True(i.Done));
        Assert.False(GettingStarted.Show(items, hidden: false));
    }

    [Fact]
    public void LearningIsNotBlockingYet()
    {
        var status = new StatusInfo { Enabled = true, Learning = new LearningInfo() };
        Assert.False(GettingStarted.For(status, false).Single(i => i.Step == GettingStarted.Step.StartBlocking).Done);
    }

    [Fact]
    public void StarterTimesDontCountAsSetButOpeningThePageDoes()
    {
        Assert.False(GettingStarted.TimesChanged(StarterGroups()));
        var moved = StarterGroups().Select(g => g.Id == "videos" ? g with { Schedule = new() } : g);
        Assert.True(GettingStarted.TimesChanged(moved));
        Assert.True(GettingStarted.For(new StatusInfo { Groups = StarterGroups() }, timesSeen: true).Single(i => i.Step == GettingStarted.Step.AppTimes).Done);
    }
}
