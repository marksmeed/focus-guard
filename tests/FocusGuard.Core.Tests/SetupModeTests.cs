using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class SetupModeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void FreshConfigStartsInSetupMode()
    {
        Assert.False(DefaultConfig.Create().Enabled);
    }

    [Fact]
    public void TrackerCountsStartsPerProcessNotPerScan()
    {
        var tracker = new SeenAppsTracker();
        const string path = @"C:\Games\game.exe";
        Assert.True(tracker.Observe(10, path, null, Group.Blocked, Now));
        Assert.False(tracker.Observe(10, path, null, Group.Blocked, Now.AddSeconds(1))); // same process, next scan
        tracker.Observe(11, path, null, Group.Blocked, Now.AddSeconds(2));               // second copy started

        var app = Assert.Single(tracker.Snapshot());
        Assert.Equal("game.exe", app.ExeName);
        Assert.Equal(2, app.Starts);
        Assert.Null(app.RuleId);
    }

    [Fact]
    public void ReusedProcessIdCountsAsANewStartAfterTheOldOneEnds()
    {
        var tracker = new SeenAppsTracker();
        const string path = @"C:\Games\game.exe";
        tracker.Observe(10, path, null, Group.Blocked, Now);
        tracker.KeepOnly(new HashSet<int>());
        tracker.Observe(10, path, null, Group.Blocked, Now.AddMinutes(5));
        Assert.Equal(2, tracker.Snapshot().Single().Starts);
    }

    [Fact]
    public void TrackerUpdatesTheGroupWhenRulesChange()
    {
        var tracker = new SeenAppsTracker();
        const string path = @"C:\Apps\tool.exe";
        tracker.Observe(1, path, null, Group.Blocked, Now);
        var rule = new Rule { Id = "tool", Name = "tool", Group = Group.Always };
        Assert.True(tracker.Observe(1, path, rule, Group.Always, Now.AddSeconds(1)));
        Assert.Equal(Group.Always, tracker.Snapshot().Single().Group);
    }

    [Fact]
    public void SettingAGroupAddsANewRuleFirst()
    {
        var config = DefaultConfig.Create();
        var updated = RuleEditor.SetAppGroup(config, @"C:\Program Files\Spotify\Spotify.exe", Group.Always);

        var rule = updated.Rules[0];
        Assert.Equal("spotify", rule.Id);
        Assert.Equal(Group.Always, rule.Group);
        Assert.Equal(new[] { "Spotify.exe" }, rule.ExeNames);
        Assert.Equal(config.Rules.Count + 1, updated.Rules.Count);

        var engine = new RuleEngine(updated, new LimiterState(), TimeZoneInfo.Utc);
        Assert.True(engine.EvaluateApp(new AppInfo(@"D:\Spotify\spotify.exe"), Now).Allowed);
    }

    [Fact]
    public void SeenAppsUseTheProgramsOwnName()
    {
        var tracker = new SeenAppsTracker();
        tracker.Observe(1, @"C:\Program Files\Google\Chrome\chrome.exe", null, Group.Blocked, Now, "Google Chrome");
        tracker.Observe(2, @"C:\Tools\nodetails.exe", null, Group.Blocked, Now, null);
        var apps = tracker.Snapshot();
        Assert.Equal("Google Chrome", apps.Single(a => a.ExeName == "chrome.exe").DisplayName);
        Assert.Equal("nodetails", apps.Single(a => a.ExeName == "nodetails.exe").DisplayName);
    }

    [Fact]
    public void NewRulesAreNamedAfterTheProgram()
    {
        var updated = RuleEditor.SetAppGroup(DefaultConfig.Create(), @"C:\x\Discord.exe", Group.Blocked, "Discord");
        Assert.Equal("Discord", updated.Rules[0].Name);
    }

    [Fact]
    public void SettingAGroupOnAListedAppChangesItsRule()
    {
        var config = DefaultConfig.Create();
        var updated = RuleEditor.SetAppGroup(config, @"C:\Steam\steam.exe", Group.Always);
        Assert.Equal(config.Rules.Count, updated.Rules.Count);
        Assert.Equal(Group.Always, updated.Rules.Single(r => r.Id == "steam").Group);
    }

    [Fact]
    public void NewRuleIdsStayUnique()
    {
        var config = DefaultConfig.Create() with
        {
            Rules = new() { new Rule { Id = "game", Kind = RuleKind.Site, Domains = new() { "game.com" } } },
        };
        var updated = RuleEditor.SetAppGroup(config, @"C:\x\Game.exe", Group.Blocked);
        Assert.Equal("game-2", updated.Rules[0].Id);
    }

    [Fact]
    public void SeenAppsRoundTripThroughJson()
    {
        var store = new Store(Path.Combine(Path.GetTempPath(), "fg-seen-" + Guid.NewGuid()));
        try
        {
            var tracker = new SeenAppsTracker();
            tracker.Observe(1, @"C:\a\b.exe", null, Group.Blocked, Now);
            store.SaveSeenApps(tracker.Snapshot());
            Assert.Equal("b.exe", Assert.Single(store.LoadSeenApps()).ExeName);
        }
        finally
        {
            if (Directory.Exists(store.Directory)) Directory.Delete(store.Directory, true);
        }
    }
}
