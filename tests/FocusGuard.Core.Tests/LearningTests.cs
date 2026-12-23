using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class LearningTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 18, 0, 0, TimeSpan.Zero);
    private static readonly SystemFolders Folders = new(@"C:\Windows", @"C:\Program Files\FocusGuard");
    private const string Unknown = @"C:\Program Files\Example\example.exe";

    private static bool Allowed(LimiterConfig config, string path, DateTimeOffset? at = null) =>
        new RuleEngine(config, new LimiterState()).EvaluateApp(new AppInfo(path), at ?? Now).Allowed;

    [Fact]
    public void HomeworkModeClosesUnknownAppsWhileLearning()
    {
        var config = Learning.Fresh(DefaultConfig.Create(), Now);
        var homework = new LimiterState { Overrides = { new Override { Kind = OverrideKind.HomeworkMode, Until = Now.AddHours(1) } } };
        bool InHomework(LimiterConfig c) => new RuleEngine(c, homework).EvaluateApp(new AppInfo(Unknown), Now).Allowed;
        Assert.True(Allowed(config, Unknown));
        Assert.False(InHomework(config));
        Assert.True(InHomework(config with { DefaultGroup = Group.Always })); // The parent's own setting still counts.
        Assert.True(new RuleEngine(config, homework).EvaluateApp(new AppInfo(Unknown), Now.AddHours(2)).Allowed);
    }

    [Fact]
    public void AFreshInstallLearnsForSevenDaysWithBlockingOn()
    {
        var config = Learning.Fresh(DefaultConfig.Create(), Now);
        Assert.True(config.Enabled);
        Assert.Equal(Now.AddDays(7), config.Learning!.Until);
        Assert.True(Allowed(config, Unknown));
    }

    [Fact]
    public void BlockedAppsStayBlockedWhileLearning()
    {
        var config = RuleEditor.SetAppGroup(Learning.Fresh(DefaultConfig.Create(), Now), @"C:\Games\game.exe", Group.Blocked, "Game");
        Assert.False(Allowed(config, @"C:\Games\game.exe"));
        Assert.True(Allowed(config, Unknown));
    }

    [Fact]
    public void SteamFollowsTheGamesTimesOnAFreshInstall()
    {
        var steam = Learning.Fresh(DefaultConfig.Create(), Now).Rules.Single(r => r.Id == "steam");
        Assert.Equal((Group.Scheduled, "games"), (steam.Group, steam.GroupId));
    }

    [Fact]
    public void BlockingNeverStartsByItself()
    {
        var config = Learning.Fresh(DefaultConfig.Create(), Now);
        Assert.True(Learning.IsFinished(config, Now.AddDays(30)));
        Assert.True(Allowed(config, Unknown, Now.AddDays(30)));
    }

    [Fact]
    public void EndingItKeepsTheParentsSettingAndChecksRunningProgramsFirst()
    {
        var config = Learning.Start(DefaultConfig.Create() with { Enabled = true, ProgramsChecked = true, DefaultGroup = Group.Blocked }, Now);
        Assert.False(RunningScan.ClosesUnlisted(config));
        var ended = Learning.End(config);
        Assert.Null(ended.Learning);
        Assert.False(ended.ProgramsChecked);
        Assert.True(RunningScan.ClosesUnlisted(ended));
        Assert.False(Allowed(ended, Unknown));
    }

    [Fact]
    public void EndingItLeavesUnlistedAppsOpenWhenThatIsTheParentsSetting() =>
        Assert.True(Allowed(Learning.End(Learning.Start(DefaultConfig.Create() with { DefaultGroup = Group.Always }, Now)), Unknown));

    [Fact]
    public void SkippingItKeepsUnlistedAppsOpenOnlyUntilTheCheck()
    {
        var config = DefaultConfig.Create() with { Enabled = true, DefaultGroup = Group.Blocked, CheckFirst = true };
        Assert.True(Allowed(config, Unknown));
        Assert.False(Allowed(config with { CheckFirst = false }, Unknown));
    }

    [Fact]
    public void TheParentIsToldAtTheEndAndThenEveryThreeDays()
    {
        var config = Learning.Fresh(DefaultConfig.Create(), Now);
        var end = Now.AddDays(7);
        Assert.False(Learning.ShouldTell(config, null, end.AddMinutes(-1)));
        Assert.True(Learning.ShouldTell(config, null, end));
        Assert.False(Learning.ShouldTell(config, end, end.AddDays(2)));
        Assert.True(Learning.ShouldTell(config, end, end.AddDays(3)));
        Assert.False(Learning.ShouldTell(Learning.End(config), null, end));
        Assert.True(Learning.ShouldTell(config, Now.AddDays(-5), end)); // told about an earlier time
    }

    [Theory]
    [InlineData(3, "FocusGuard has finished learning. 3 suggestions are ready to accept, then you can start blocking.")]
    [InlineData(1, "FocusGuard has finished learning. 1 suggestion is ready to accept, then you can start blocking.")]
    [InlineData(0, "FocusGuard has finished learning. You can start blocking when you’re ready.")]
    public void TheMessageCounts(int suggestions, string text) => Assert.Equal(text, Learning.FinishedText(suggestions));

    [Fact]
    public void OnlySuggestionsWaitForAParent() => Assert.Equal(1, ProgramGuide.Waiting(new FoundItem[]
    {
        new() { Advice = Advice.LeaveOpen }, new() { Advice = Advice.LeaveOpen, Decided = true }, new() { Advice = Advice.LeaveOpen, AlwaysOpen = true }, new() { Advice = Advice.YouChoose },
        new() { Advice = Advice.SetTimes, GroupId = "deleted" }, // Its group is gone, so there is nothing to accept.
    }, AppGroups.Ensure(new LimiterConfig()).Groups));

    [Fact]
    public void AProgramOpenedLatelyIsAlwaysShown()
    {
        Assert.True(new SeenApp { Starts = 1, LastSeen = Now.AddDays(-6) }.OpenedLately(Now));
        Assert.False(new SeenApp { Starts = 1, LastSeen = Now.AddDays(-8) }.OpenedLately(Now));
        Assert.False(new SeenApp { LastSeen = Now }.OpenedLately(Now)); // Installed, but never opened.
    }

    [Fact]
    public void BlockingAfterAlwaysAllowingCoversEveryCopy()
    {
        var path = @"C:\Program Files\Acme\acme.exe";
        LimiterConfig Put(LimiterConfig c, Group group) => ProgramGuide.Accept(c, new[] { new FoundChoice(path, group) }, _ => "Acme", _ => "CN=Acme Ltd, O=Acme Ltd, C=GB", AppCategories.BuiltIn);
        var allowed = Put(new LimiterConfig(), Group.Always);
        Assert.Equal(new[] { "O=Acme Ltd" }, allowed.Rules.Single(r => r.ExeNames.Contains("acme.exe")).SignedBy);
        Assert.Empty(Put(allowed, Group.Blocked).Rules.Single(r => r.ExeNames.Contains("acme.exe")).SignedBy);
    }

    [Fact]
    public void LearningSurvivesSavingAndOldSettingsHaveNone()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var store = new Store(folder);
            store.SaveConfig(Learning.Fresh(DefaultConfig.Create(), Now) with { SendUnknown = false });
            var back = store.LoadConfig();
            Assert.Equal(Now.AddDays(7), back.Learning!.Until);
            Assert.False(back.SendUnknown);
            Assert.Null(DefaultConfig.Create().Learning);
            Assert.Null(DefaultConfig.Create().SendUnknown);
        }
        finally { Directory.Delete(folder, true); }
    }
}
