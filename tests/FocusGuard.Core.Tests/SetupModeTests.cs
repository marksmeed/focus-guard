using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class SetupModeTests
{
    private const string Google = "CN=Google LLC, O=Google LLC, L=Mountain View, S=California, C=US";
    private const string Ms = "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";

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
        Assert.True(engine.EvaluateApp(new AppInfo(@"C:\Program Files\Spotify\spotify.exe"), Now).Allowed);
        // Only that program: a file with the same name somewhere else is not allowed with it.
        Assert.False(engine.EvaluateApp(new AppInfo(@"D:\Spotify\spotify.exe"), Now).Allowed);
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
        var spotify = RuleEditor.SetAppGroup(config, @"C:\Program Files\Spotify\Spotify.exe", Group.Always);
        var updated = RuleEditor.SetAppGroup(spotify, @"C:\Program Files\Spotify\Spotify.exe", Group.Blocked);
        Assert.Equal(spotify.Rules.Count, updated.Rules.Count);
        Assert.Equal(Group.Blocked, updated.Rules.Single(r => r.Id == "spotify").Group);
    }

    [Fact]
    public void SettingAGroupOnOneAppLeavesOthersInItsRule()
    {
        // steam.exe shares a rule with every Steam game: allowing Steam itself must not allow the games.
        var config = DefaultConfig.Create();
        var updated = RuleEditor.SetAppGroup(config, @"C:\Program Files (x86)\Steam\steam.exe", Group.Always);
        Assert.Equal(config.Rules.Count + 1, updated.Rules.Count);
        Assert.Equal(Group.Blocked, updated.Rules.Single(r => r.Id == "steam").Group);
        var engine = new RuleEngine(updated, new LimiterState(), TimeZoneInfo.Utc);
        Assert.True(engine.EvaluateApp(new AppInfo(@"C:\Program Files (x86)\Steam\steam.exe"), Now).Allowed);
        Assert.False(engine.EvaluateApp(new AppInfo(@"C:\Program Files (x86)\Steam\steamapps\common\Game\game.exe"), Now).Allowed);
        // Office: changing Word leaves Excel alone.
        var word = RuleEditor.SetAppGroup(config, @"C:\Program Files\Microsoft Office\root\Office16\WINWORD.EXE", Group.Blocked);
        var e2 = new RuleEngine(word, new LimiterState(), TimeZoneInfo.Utc);
        Assert.False(e2.EvaluateApp(new AppInfo(@"C:\Program Files\Microsoft Office\root\Office16\WINWORD.EXE"), Now).Allowed);
        Assert.True(e2.EvaluateApp(new AppInfo(@"C:\Program Files\Microsoft Office\root\Office16\EXCEL.EXE", Ms), Now).Allowed);
    }

    [Fact]
    public void RulesMatchTheAppAfterItUpdates()
    {
        var config = RuleEditor.SetAppGroup(DefaultConfig.Create(), @"C:\Users\sam\AppData\Local\Discord\app-1.0.9015\Discord.exe", Group.Always);
        var engine = new RuleEngine(config, new LimiterState(), TimeZoneInfo.Utc);
        Assert.True(engine.EvaluateApp(new AppInfo(@"C:\Users\sam\AppData\Local\Discord\app-1.0.9020\Discord.exe"), Now).Allowed);
        Assert.False(engine.EvaluateApp(new AppInfo(@"C:\Users\sam\Downloads\Discord.exe"), Now).Allowed);
    }

    [Fact]
    public void ChromeIsOnlyChromeInItsOwnFolder()
    {
        var engine = new RuleEngine(DefaultConfig.Create(), new LimiterState(), TimeZoneInfo.Utc);
        Assert.True(engine.EvaluateApp(new AppInfo(@"C:\Program Files\Google\Chrome\Application\chrome.exe", Google), Now).Allowed);
        Assert.True(engine.EvaluateApp(new AppInfo(@"C:\Users\sam\AppData\Local\Google\Chrome\Application\chrome.exe", Google), Now).Allowed);
        Assert.False(engine.EvaluateApp(new AppInfo(@"C:\Users\sam\Downloads\chrome.exe", Google), Now).Allowed);
        // Same folder names somewhere else, or no valid Google signature: not Chrome.
        Assert.False(engine.EvaluateApp(new AppInfo(@"C:\Users\sam\Program Files\Google\Chrome\Application\chrome.exe"), Now).Allowed);
        Assert.False(engine.EvaluateApp(new AppInfo(@"C:\Users\sam\AppData\Local\Google\Chrome\Application\chrome.exe"), Now).Allowed);
        Assert.False(engine.EvaluateApp(new AppInfo(@"D:\x\Program Files\Google\Chrome\Application\chrome.exe", null), Now).Allowed);
        // Word from the Microsoft Store.
        Assert.True(engine.EvaluateApp(new AppInfo(@"C:\Program Files\WindowsApps\Microsoft.Office.Desktop.Word_16051.17126.20132.0_x86__8wekyb3d8bbwe\Office16\WINWORD.EXE", Ms), Now).Allowed);
        // Older settings get the folders added.
        var old = DefaultConfig.Create() with { Rules = DefaultConfig.Create().Rules.Select(r => r with { Folders = new(), SignedBy = new() }).ToList() };
        var migrated = DefaultConfig.AddKnownFolders(old);
        Assert.NotEmpty(migrated.Rules.Single(r => r.Id == "chrome").Folders);
        Assert.NotEmpty(migrated.Rules.Single(r => r.Id == "office").Folders);
    }

    [Fact]
    public void ParentUnlockingOneUnlistedAppUnlocksOnlyThatApp()
    {
        var id = RuleEngine.UnlistedAppId(@"C:\Games\Foo\Foo.exe");
        Assert.Equal("*unlisted*:foo.exe", id);
        var state = new LimiterState { Overrides = new() { new Override { Kind = OverrideKind.UnlockItem, RuleId = id, Until = Now.AddHours(1) } } };
        var engine = new RuleEngine(DefaultConfig.Create(), state, TimeZoneInfo.Utc);
        Assert.True(engine.EvaluateApp(new AppInfo(@"C:\Games\Foo\Foo.exe"), Now).Allowed);
        Assert.False(engine.EvaluateApp(new AppInfo(@"C:\Games\Bar\Bar.exe"), Now).Allowed);
        Assert.True(RuleEngine.IsUnlisted(id));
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

public class InstalledAppsTests
{
    private static readonly Rule Chat = new() { Id = "chatgpt", Name = "ChatGPT", Kind = RuleKind.App, Group = Group.Blocked, ExeNames = new() { "ChatGPT.exe" } };

    [Fact]
    public void Installed_apps_are_listed_before_they_run_and_keep_their_names()
    {
        var t = new SeenAppsTracker();
        var changed = t.AddInstalled(
            new[] { new InstalledApp(@"C:\Program Files\WindowsApps\OpenAI.ChatGPT\app\ChatGPT.exe", "ChatGPT") },
            _ => (Chat, Group.Blocked), DateTimeOffset.Now);
        Assert.True(changed);
        var app = Assert.Single(t.Snapshot());
        Assert.Equal("ChatGPT", app.DisplayName);
        Assert.Equal(0, app.Starts);
        Assert.True(app.Installed);
        Assert.Equal(Group.Blocked, app.Group);

        Assert.False(t.AddInstalled(new[] { new InstalledApp(app.Path, "ChatGPT") }, _ => (Chat, Group.Blocked), DateTimeOffset.Now.AddDays(1)));
        Assert.NotNull(app.ListedAt); // From when a parent could see it, though it hasn't run.
    }

    [Fact]
    public void Running_app_found_later_in_the_start_menu_gets_its_proper_name()
    {
        var t = new SeenAppsTracker();
        t.Observe(1, @"C:\Games\game.exe", null, Group.Blocked, DateTimeOffset.Now);
        t.AddInstalled(new[] { new InstalledApp(@"C:\Games\game.exe", "Space Game") }, _ => (null, Group.Blocked), DateTimeOffset.Now);
        var app = Assert.Single(t.Snapshot());
        Assert.Equal("Space Game", app.DisplayName);
        Assert.Equal(1, app.Starts);
    }

    [Fact]
    public void Snapshot_uses_the_current_rules()
    {
        var t = new SeenAppsTracker();
        t.Observe(1, @"C:\x\ChatGPT.exe", null, Group.Blocked, DateTimeOffset.Now);
        var app = Assert.Single(t.Snapshot(_ => (Chat with { Group = Group.Always }, Group.Always)));
        Assert.Equal(Group.Always, app.Group);
        Assert.Equal("chatgpt", app.RuleId);
    }
}

public class SetTimesTests
{
    [Fact]
    public void Moving_an_app_to_set_times_gives_it_game_time()
    {
        var config = new LimiterConfig();
        var updated = RuleEditor.SetAppGroup(config, @"C:\Games\Roblox.exe", Group.Scheduled, "Roblox");
        var rule = Assert.Single(updated.Rules);
        Assert.Equal(Group.Scheduled, rule.Group);
        Assert.Equal("games", rule.GroupId);
        Assert.Equal(2, new RuleEngine(updated, new LimiterState()).ScheduleOf(rule).Count);
    }

    [Fact]
    public void Set_times_copies_the_existing_game_time()
    {
        var config = DefaultConfig.Create();
        var minecraft = config.Rules.First(r => r.Group == Group.Scheduled && r.Schedule.Count > 0);
        var updated = RuleEditor.SetAppGroup(config, @"C:\Games\Roblox.exe", Group.Scheduled, "Roblox");
        var engine = new RuleEngine(updated, new LimiterState());
        Assert.Equal(minecraft.Schedule, engine.ScheduleOf(updated.Rules.First(r => r.Name == "Roblox")));
        Assert.Equal(engine.ScheduleOf(updated.Rules.First(r => r.Id == minecraft.Id)), engine.ScheduleOf(updated.Rules.First(r => r.Name == "Roblox")));
    }

    [Fact]
    public void FocusGuardsOwnSetupIsTakenOffTheAppsListButNotAProgramWithItsName()
    {
        const string own = @"C:\Program Files\FocusGuard\FocusGuard-Setup.exe", deleted = @"C:\Users\sam\AppData\Local\Temp\FocusGuard-Setup.exe",
            other = @"C:\Games\FocusGuard-Setup.exe";
        var tracker = new SeenAppsTracker();
        foreach (var path in new[] { own, deleted, other }) tracker.Observe(-1, path, null, Group.Blocked, DateTimeOffset.UnixEpoch);
        Assert.True(tracker.Forget(SeenAppsTracker.Leftovers(tracker.Snapshot().Select(a => a.Path), p => p == own, p => p != deleted)));
        Assert.Equal(other, Assert.Single(tracker.Snapshot()).Path);
        Assert.False(tracker.Forget(SeenAppsTracker.Leftovers(new[] { other }, _ => false, _ => true)));
    }

    [Fact]
    public void AnAppThatMovedToANewVersionFolderIsListedOnce()
    {
        const string old = @"C:\Program Files\Acme\1.0.0\acme.exe", now = @"C:\Program Files\Acme\1.1.0\acme.exe", elsewhere = @"C:\Tools\acme.exe";
        var tracker = new SeenAppsTracker();
        tracker.Observe(1, old, null, Group.Blocked, DateTimeOffset.UnixEpoch);
        tracker.Observe(2, now, null, Group.Blocked, DateTimeOffset.UnixEpoch.AddDays(1));
        tracker.Observe(3, elsewhere, null, Group.Blocked, DateTimeOffset.UnixEpoch.AddDays(2));
        var paths = tracker.Snapshot().Select(a => a.Path).ToList();
        Assert.Empty(SeenAppsTracker.Leftovers(paths, _ => false, _ => true));
        Assert.Empty(SeenAppsTracker.Leftovers(paths, _ => false, _ => false)); // A drive that isn't connected.
        Assert.True(tracker.Forget(SeenAppsTracker.Leftovers(paths, _ => false, p => p != old)));
        Assert.Equal(2, tracker.Snapshot().Count);
        Assert.Null(tracker.Find(old));
        Assert.Equal(2, tracker.Find(now)!.Starts);
        Assert.Equal(DateTimeOffset.UnixEpoch, tracker.Find(now)!.FirstSeen);
    }
}
