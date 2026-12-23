using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class FirstLookTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 14, 0, 0, TimeSpan.Zero);
    private static readonly List<AppGroup> Groups = AppGroups.AddUtilities(AppGroups.Ensure(new LimiterConfig())).Groups;

    private static SeenApp App(string name, string? group, bool kept = false) => new()
        { DisplayName = name, Path = $@"C:\{name}\{name}.exe", RuleId = group is null ? null : name, Group = group is null ? Group.Always : Group.Scheduled, GroupId = group, KeptOpen = kept };

    private static StatusInfo Status(DateTimeOffset? opens, params SeenApp[] apps) => new()
    {
        Enabled = true, AppsLookedAt = true, Groups = Groups, LimitedAccounts = { "Sam" }, SeenApps = apps.ToList(),
        ClosedNow = Groups.Where(g => !g.AlwaysAllowed).Select(g => new ClosedGroup(g.Name, opens)).ToList(),
        Learning = new LearningInfo { StartedAt = Now, Until = Now.AddDays(7), Checking = 12 },
    };

    private static readonly SeenApp[] Found = { App("Minecraft", "games"), App("Steam", "games"), App("Netflix", "videos"), App("Helper", "games", kept: true), App("7-Zip", "utilities"), App("Example", null) };
    private static List<FirstLook.Line> Look(StatusInfo status) => FirstLook.For(status, Now, TimeZoneInfo.Utc);

    [Fact]
    public void ItSaysWhatIsClosedNowWithRealCounts()
    {
        var lines = Look(Status(Now.AddHours(2), Found));
        Assert.Equal(new FirstLook.Line("closed", "Closed until 16:00 on Sam’s account", "2 games and 1 video app. You can change these times."), lines[0]);
        Assert.Equal("Still checking 12 other apps", lines[1].Title);
        Assert.Equal(2, lines.Count);
    }

    [Fact]
    public void ItNamesNobodyWhenEveryoneIsLimited()
    {
        Assert.Equal("Closed for the rest of today", Look(Status(null, Found) with { LimitedAccounts = new() { "Sam", "Alex" } })[0].Title);
        Assert.Equal("Closed until midnight on James’ account", Look(Status(Now.Date.AddDays(1), Found) with { LimitedAccounts = new() { "James" } })[0].Title);
    }

    [Fact]
    public void DuringTheirTimesItSaysWhenTheyClose()
    {
        var open = Status(null, Found) with { ClosedNow = new(), Next = new NextChange("Games", false, Now.AddHours(5)) };
        Assert.Equal(new FirstLook.Line("open", "Open until 19:00 on Sam’s account", "2 games and 1 video app, which close outside their set times. You can change these times."), Look(open)[0]);
        Assert.Equal("1 game, which closes outside its set times. You can change these times.", Look(open with { SeenApps = new() { App("Steam", "games") } })[0].Text);
        // One group closing doesn't say when the others do.
        var different = Groups.Select(g => g.Id == "videos" ? g with { Schedule = new() } : g).ToList();
        Assert.Equal("Open now on Sam’s account", Look(open with { Groups = different })[0].Title);
    }

    [Fact]
    public void NothingFoundIsNotCalledClosed()
    {
        var lines = Look(Status(Now.AddHours(2), App("Example", null)));
        Assert.Equal("No games or video apps found yet", lines[0].Title);
        Assert.DoesNotContain(lines, l => l.Kind == "closed");
    }

    [Fact]
    public void ItSaysNothingBeforeItHasLooked()
    {
        Assert.Equal("Looking at the apps on this PC", Assert.Single(Look(Status(Now.AddHours(2), Found) with { AppsLookedAt = false })).Title);
        Assert.Equal("off", Assert.Single(Look(Status(Now.AddHours(2), Found) with { Enabled = false })).Kind);
    }

    [Fact]
    public void WithNothingLeftToCheckItPointsAtTheSuggestions()
    {
        var status = Status(Now.AddHours(2), Found);
        FirstLook.Line Second(LearningInfo? learning) => Look(status with { Learning = learning })[1];
        Assert.Equal("Still checking the other apps", Second(status.Learning! with { Checking = null }).Title);
        Assert.Equal("Still checking 1 other app", Second(status.Learning! with { Checking = 1 }).Title);
        Assert.Equal("14 suggestions are ready for you", Second(status.Learning! with { Checking = 0, NeedYou = 14 }).Title);
        Assert.Equal("Other apps stay open", Second(status.Learning! with { Checking = 0, NeedYou = 0 }).Title);
        Assert.Equal("Apps FocusCollie doesn’t know", Second(null).Title); // The parent skipped learning.
    }

    [Fact]
    public void AMessageIsOnlyPromisedToAPhoneThatTakesThem()
    {
        var phone = new PhoneSummary("1", "Alex’s iPhone", Now, Alerts: true);
        var status = Status(Now.AddHours(2), Found) with { Phones = new() { phone } };
        Assert.Equal(new FirstLook.Line("phone", "Alex’s iPhone is connected", "We’ll send a message to it when FocusCollie is ready."), Look(status)[^1]);
        Assert.StartsWith("Turn on alerts", Look(status with { Phones = new() { phone with { Alerts = false } } })[^1].Text);
        Assert.Equal("2 phones are connected", Look(status with { Phones = new() { phone, phone with { Id = "2" } } })[^1].Title);
    }

    [Fact]
    public void TheExampleIsARealGameOnThisPc()
    {
        var item = FirstLook.Example(Status(Now.AddHours(2), Found));
        Assert.Equal(("Minecraft", "Outside Games time", Now.AddHours(2)), (item.Name, item.Reason, item.NextAllowedAt!.Value));
        Assert.Equal("Steam", FirstLook.Example(Status(null, App("Steam", "games"), App("A tool", null))).Name);
        Assert.Equal("Minecraft", FirstLook.Example(null).Name);
    }
}
