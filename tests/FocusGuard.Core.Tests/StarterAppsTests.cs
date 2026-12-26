using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class StarterAppsTests
{
    private const string Zoom = @"C:\Users\kid\AppData\Roaming\Zoom\bin\Zoom.exe", ZoomSigner = "CN=\"Zoom Communications, Inc.\", O=\"Zoom Communications, Inc.\", C=US";
    private const string Google = "CN=Google LLC, O=Google LLC, C=US", Microsoft = "CN=Microsoft Corporation, O=Microsoft Corporation, C=US";

    private static Group? GroupOf(LimiterConfig config, string path, string? signer) => new RuleEngine(config, new LimiterState()).MatchApp(new AppInfo(path, signer))?.Group;

    [Theory]
    [InlineData(Zoom, ZoomSigner)]
    [InlineData(@"C:\Program Files\Zoom\bin\Zoom.exe", "O=\"Zoom Video Communications, Inc.\"")]
    [InlineData(@"C:\Users\kid\AppData\Roaming\Zoom\bin\ZoomHybridConf.exe", ZoomSigner)]
    [InlineData(@"C:\Users\kid\AppData\Roaming\Zoom\bin\zUpdater.exe", ZoomSigner)]
    [InlineData(@"C:\Users\kid\AppData\Roaming\Zoom\uninstall\Installer.exe", ZoomSigner)]
    [InlineData(@"C:\Program Files\Google\Drive File Stream\135.0.1.0\GoogleDriveFS.exe", Google)]
    [InlineData(@"C:\Program Files\WindowsApps\MSTeams_26334.1703.5459.7547_x64__8wekyb3d8bbwe\ms-teams.exe", Microsoft)]
    public void SchoolAppsAreAllowedFromTheStart(string path, string signer)
    {
        Assert.Equal(Group.Always, GroupOf(DefaultConfig.Create(), path, signer));
        Assert.Equal(Group.Always, GroupOf(DefaultConfig.AddKnownFolders(new LimiterConfig()), path, signer));
        Assert.Null(GroupOf(DefaultConfig.Create(), path, null));
        Assert.Null(GroupOf(DefaultConfig.Create(), @"C:\Games\" + path.Split('\\').Last(), signer));
    }

    [Theory]
    [InlineData(Zoom, ZoomSigner)]
    [InlineData(@"C:\Program Files\Google\Drive File Stream\135.0.1.0\GoogleDriveFS.exe", Google)]
    [InlineData(@"C:\Program Files\WindowsApps\MSTeams_26334.1703.5459.7547_x64__8wekyb3d8bbwe\ms-teams.exe", Microsoft)]
    public void BlockedAndThenAllowedAgainItIsStillTiedToItsMaker(string path, string signer)
    {
        LimiterConfig Put(LimiterConfig c, Group group) => ProgramGuide.Accept(c, new[] { new FoundChoice(path, group) }, _ => null, _ => signer, AppCategories.BuiltIn);
        var start = DefaultConfig.Create();
        var blocked = Put(start, Group.Blocked);
        Assert.Equal(Group.Blocked, GroupOf(blocked, path, null)); // Every copy, whoever made it.
        var allowed = Put(blocked, Group.Always);
        Assert.Equal(Group.Always, GroupOf(allowed, path, signer));
        Assert.Null(GroupOf(allowed, path, null));
        Assert.Equal(start.Rules.Count, allowed.Rules.Count);
    }

    [Fact]
    public void AParentsChoiceStaysAndARemovedAppDoesNotComeBack()
    {
        var old = RuleEditor.SetAppGroup(new LimiterConfig(), Zoom, Group.Blocked, "Zoom Meetings");
        var updated = DefaultConfig.AddKnownFolders(old);
        Assert.Equal(Group.Blocked, GroupOf(updated, Zoom, ZoomSigner));
        Assert.Equal(Group.Blocked, GroupOf(RuleEditor.SetAppGroup(DefaultConfig.Create(), Zoom, Group.Blocked), Zoom, ZoomSigner));

        var removed = DefaultConfig.Create() with { Rules = new() };
        Assert.Null(GroupOf(DefaultConfig.AddKnownFolders(removed), Zoom, ZoomSigner));
    }

    [Theory]
    [InlineData("ms-teams.exe")]
    [InlineData("ms-teamsupdate.exe")]
    public void AnAppsHelpersFollowTheParentsChoice(string chosen)
    {
        const string folder = @"C:\Program Files\WindowsApps\MSTeams_26334.1703.5459.7547_x64__8wekyb3d8bbwe\";
        var blocked = RuleEditor.SetAppGroup(DefaultConfig.Create(), folder + chosen, Group.Blocked);
        foreach (var exe in new[] { "ms-teams.exe", "ms-teamsupdate.exe", "msteams_autostarter.exe" })
            Assert.Equal(Group.Blocked, GroupOf(blocked, folder + exe, Microsoft));
        Assert.Equal(DefaultConfig.Create().Rules.Count, blocked.Rules.Count);
    }

    [Fact]
    public void SortingLeavesTheSchoolAppsAlone()
    {
        var apps = new[] { new AppToSort(Zoom, "Zoom Workplace"), new AppToSort(@"C:\Program Files\WindowsApps\MSTeams_1.2.3.4_x64__8wekyb3d8bbwe\ms-teams.exe", "Microsoft Teams") };
        Assert.Empty(AppCategories.AutoSort(DefaultConfig.Create(), apps, AppCategories.BuiltIn).Sorted);
    }

    [Fact]
    public void SnippingToolIsAHelperThatStaysOnTheList()
    {
        var folders = new SystemFolders(@"C:\Windows", @"C:\Program Files\FocusGuard");
        const string package = "Microsoft.ScreenSketch_10.2008.3001.0_x64__8wekyb3d8bbwe", path = @"C:\Program Files\WindowsApps\" + package + @"\ScreenSketch.exe";
        Assert.Equal(package, PcHelpers.PackageOf(path, folders));
        Assert.True(PcHelpers.IsShown(path, folders, new ProgramLookup(_ => new ProgramFacts(null, ""), _ => null)));
        Assert.False(PcHelpers.IsShown(@"C:\Program Files\WindowsApps\Microsoft.SecHealthUI_1.0.0.0_x64__8wekyb3d8bbwe\SecHealthUI.exe", folders, new ProgramLookup(_ => new ProgramFacts(null, ""), _ => null)));
        Assert.False(PcHelpers.IsHelper(path, folders, new ProgramLookup(_ => new ProgramFacts(null, ""), _ => null)));
    }

    [Fact]
    public void AProgramThatStayedOpenIsInTheReport()
    {
        var at = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        var app = new SeenApp { ExeName = "eguiProxy.exe", DisplayName = "ESET Proxy GUI", Path = @"C:\Program Files\ESET\ESET Security\eguiProxy.exe", Starts = 1 };
        var closed = AppReport.Closed(new[] { app }, new[] { new ActivityEntry(at, ActivityType.Blocked, "eguiProxy", AppReport.CouldNotClose) });
        var text = AppReport.Build("1", "Windows", "ESET", new LimiterConfig(), closed, at, _ => null, _ => true, new SystemFolders(@"C:\Windows", @"C:\Program Files\FocusGuard"), Array.Empty<string>());
        Assert.Contains("Tried to close (it stayed open) 1 time", text);
    }
}
