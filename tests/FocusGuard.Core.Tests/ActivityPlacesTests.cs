namespace FocusGuard.Core.Tests;

public class ActivityPlacesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 17, 13, 0, TimeSpan.Zero);

    private static StatusInfo Status(Group group = Group.Scheduled, string? groupId = "social") => new()
    {
        Groups = new() { new AppGroup { Id = "social", Name = "Social" }, new AppGroup { Id = "games", Name = "Games" } },
        SeenApps = new() { new() { ExeName = "WhatsApp.Root.exe", DisplayName = "WhatsApp", RuleId = "w", RuleName = "WhatsApp.Root", Group = group, GroupId = groupId } },
        Sites = new() { new() { Site = "youtube.com", Name = "YouTube", Group = Group.Scheduled, GroupId = "games" } },
    };

    private static List<(SettingPage, string?)> Places(ActivityEntry entry, StatusInfo? status = null) =>
        ActivityPlaces.For(entry, status ?? Status()).Select(p => (p.Page, p.Target)).ToList();

    private static ActivityEntry Closed(string name, string reason, bool site = false) => new(Now, ActivityType.Blocked, name, reason, site);

    [Theory]
    [InlineData("Social limit reached for today")]
    [InlineData("Outside Social time")]
    public void AnAppClosedByItsGroupLeadsToTheGroupsTimesAndTheApp(string reason) =>
        Assert.Equal(new[] { (SettingPage.GroupTimes, "social"), (SettingPage.App, (string?)"WhatsApp.Root") }, Places(Closed("WhatsApp.Root", reason)));

    [Fact]
    public void AWebsitePutInAGroupLeadsToItsRow() =>
        Assert.Equal(new[] { (SettingPage.Website, (string?)"YouTube") }, Places(new(Now, ActivityType.Sorted, "YouTube", "Put in Games")));

    [Fact]
    public void TheWordsAreTheOnesTheRulesUse()
    {
        // A group with no times is always outside them.
        var config = new LimiterConfig { Enabled = true, Groups = { new AppGroup { Id = "social", Name = "Social" } } };
        var rule = new Rule { Id = "w", Name = "WhatsApp.Root", Group = Group.Scheduled, GroupId = "social" };
        var reason = new RuleEngine(config, new LimiterState(), TimeZoneInfo.Utc).Evaluate(rule, Now).Reason;
        Assert.Equal(SettingPage.GroupTimes, Places(Closed("WhatsApp.Root", reason))[0].Item1);
    }

    [Fact]
    public void AnAppMovedSinceGoesByWhereItIsNow()
    {
        var entry = Closed("WhatsApp.Root", "Social limit reached for today");
        Assert.Equal((SettingPage.GroupTimes, "games"), Places(entry, Status(groupId: "games"))[0]);
        Assert.Equal(new[] { (SettingPage.App, (string?)"WhatsApp.Root") }, Places(entry, Status(Group.Blocked, null)));
    }

    [Fact]
    public void AClosedWebsiteLeadsToTheWebsitesPage() =>
        Assert.Equal(new[] { (SettingPage.GroupTimes, "games"), (SettingPage.Website, (string?)"YouTube") },
            Places(Closed("YouTube", "Outside Games time. It's on the Parent panel's Websites page", site: true)));

    [Fact]
    public void HomeworkModeAndUnlistedApps()
    {
        Assert.Equal(new[] { (SettingPage.Homework, null), (SettingPage.App, (string?)"WhatsApp.Root") }, Places(Closed("WhatsApp.Root", "Homework mode is on")));
        Assert.Equal(new[] { (SettingPage.App, (string?)"whatsapp.root") }, Places(Closed("whatsapp.root", "Not on the allowed list")));
    }

    [Fact]
    public void OtherEntries()
    {
        Assert.Equal((SettingPage.GroupTimes, "social"), Assert.Single(Places(new(Now, ActivityType.LimitReached, "Social", "Used today's 1 hour"))));
        Assert.Equal((SettingPage.AccountHours, null), Assert.Single(Places(new(Now, ActivityType.Locked, "Sam's account", "Outside the account hours"))));
        Assert.Equal((SettingPage.AccountHours, null), Assert.Single(Places(new(Now, ActivityType.Asked, PcHours.MoreTime, "Asked for 30 minutes"))));
        Assert.Equal((SettingPage.App, "WhatsApp"), Assert.Single(Places(new(Now, ActivityType.Asked, "WhatsApp", "Asked for 30 minutes"))));
        Assert.Equal((SettingPage.Website, "YouTube"), Assert.Single(Places(new(Now, ActivityType.Visited, "YouTube"))));
    }

    [Fact]
    public void NothingToChangeMeansNowhereToGo()
    {
        Assert.Empty(Places(new(Now, ActivityType.Alert, "Safe Mode", "Windows was started in Safe Mode.")));
        Assert.Empty(Places(new(Now, ActivityType.Locked, "Sam's account", "A parent has locked it")));
        Assert.Empty(Places(new(Now, ActivityType.Setting, "Parent panel", "Opened with the PIN at this PC")));
        Assert.Empty(Places(Closed("gone", "Not on the allowed list")));
    }
}
