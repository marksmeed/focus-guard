using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class RunningScanTests
{
    private const string Tool = @"C:\Program Files\Acme\Tray\acme.exe", Signer = "CN=Acme Ltd, O=Acme Ltd, C=GB";
    private static readonly SystemFolders Folders = new(@"C:\Windows", @"C:\Program Files\FocusGuard");

    private static LimiterConfig Blocking() => DefaultConfig.Create() with { Enabled = true };
    private static LimiterConfig Checked(params FoundProgram[] found) => RunningScan.LeaveOpen(Blocking(), found).Config;
    private static Rule? Match(LimiterConfig c, string path, string? signer = null) => new RuleEngine(c, new LimiterState()).MatchApp(new AppInfo(path, signer));
    private static bool Allowed(LimiterConfig c, string path, string? signer = null) =>
        new RuleEngine(c, new LimiterState()).EvaluateApp(new AppInfo(path, signer), DateTimeOffset.UnixEpoch).Allowed;

    [Fact]
    public void AnUnknownRunningProgramStaysOpenAndALaterOneDoesNot()
    {
        var (config, names) = RunningScan.LeaveOpen(Blocking(), new[] { new FoundProgram(Tool, "Acme Tray", Signer) });
        Assert.Equal(new[] { "Acme Tray" }, names);
        Assert.True(Match(config, Tool, Signer)!.Unchecked);
        Assert.True(Allowed(config, Tool, Signer));
        Assert.False(Allowed(config, Tool)); // Not the maker's any more.
        Assert.False(Allowed(config, @"C:\Games\acme.exe", Signer));
        Assert.False(Allowed(config, @"C:\Games\new-game.exe"));
    }

    [Fact]
    public void ProgramsWithARuleKeepIt()
    {
        var blocked = RuleEditor.SetAppGroup(Blocking(), Tool, Group.Blocked);
        var (config, names) = RunningScan.LeaveOpen(blocked, new[] { new FoundProgram(Tool, "Acme Tray", Signer) });
        Assert.Empty(names);
        Assert.False(Allowed(config, Tool, Signer));
    }

    [Fact]
    public void ItHappensOnceWhenUnlistedAppsStartBeingClosed()
    {
        var setup = DefaultConfig.Create();
        var allowing = Blocking() with { DefaultGroup = Group.Always };
        Assert.True(RunningScan.IsDue(setup, setup with { Enabled = true }));
        Assert.True(RunningScan.IsDue(allowing, allowing with { DefaultGroup = Group.Blocked }));
        Assert.False(RunningScan.IsDue(setup, setup with { Enabled = true, DefaultGroup = Group.Always }));
        Assert.False(RunningScan.IsDue(Blocking(), Blocking()));
        var done = Checked() with { Enabled = false };
        Assert.False(RunningScan.IsDue(done, done with { Enabled = true }));
    }

    [Theory]
    [InlineData(Tool, true)]
    [InlineData(@"C:\Windows\System32\mshta.exe", false)]
    [InlineData(@"C:\Program Files\PowerShell\7\pwsh.exe", false)]
    [InlineData(@"C:\Program Files\Mozilla Firefox\firefox.exe", false)]
    [InlineData(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", false)]
    [InlineData(@"D:\SteamLibrary\steamapps\common\Space Game\game.exe", false)]
    [InlineData(@"C:\Users\sam\AppData\Local\Discord\app-1.0\Discord.exe", false)]
    public void KnownAppsBrowsersAndWindowsToolsAreNotUnknown(string path, bool expected) =>
        Assert.Equal(expected, RunningScan.MayLeaveOpen(path, null, Folders, AppCategories.BuiltIn));

    [Fact]
    public void AParentsChoiceTakesTheMarkOff()
    {
        var config = Checked(new FoundProgram(Tool, "Acme Tray", Signer));
        var allowed = RuleEditor.SetAppGroup(config, Tool, Group.Always);
        Assert.False(Match(allowed, Tool, Signer)!.Unchecked);
        Assert.Equal(config.Rules.Count, allowed.Rules.Count);
        var blocked = RuleEditor.SetAppGroup(config, Tool, Group.Blocked);
        Assert.Equal(Group.Blocked, Match(blocked, Tool)?.Group); // Whoever signed it.
    }

    [Fact]
    public void AnUpdatedListDecides()
    {
        const string game = @"C:\Program Files\Acme\Fun\fun.exe";
        var config = Checked(new FoundProgram(game, "Fun", Signer), new FoundProgram(Tool, "Acme Tray", Signer));
        var list = AppCategories.BuiltIn with { Apps = AppCategories.BuiltIn.Apps.Append(new CategoryEntry { Group = "games", ExeNames = new() { "fun.exe" } }).ToList() };
        var (sorted, done) = AppCategories.AutoSort(config, new[] { new AppToSort(game, "Fun"), new AppToSort(Tool, "Acme Tray") }, list);
        Assert.Single(done);
        Assert.Equal("games", Match(sorted, game, Signer)?.GroupId);
        Assert.True(Match(sorted, Tool, Signer)!.Unchecked);
        Assert.Null(Match(RunningScan.Settle(sorted, new[] { Tool }), Tool, Signer));
        Assert.Same(sorted, RunningScan.Settle(sorted, new[] { @"C:\Other\thing.exe" }));
    }

    [Theory]
    [InlineData("\"C:\\App One\\app.exe\" /background", @"C:\App One\app.exe")]
    [InlineData(@"C:\App One\app.exe -silent", @"C:\App One\app.exe")]
    [InlineData("rundll32.exe thing.dll,Start", null)]
    [InlineData("\"", null)]
    [InlineData(null, null)]
    public void ReadsTheProgramFromAStartupCommand(string? command, string? expected) => Assert.Equal(expected, RunningScan.ProgramIn(command));

    [Fact]
    public void TheReportListsWhatIsWaiting()
    {
        var waiting = new SeenApp { ExeName = "acme.exe", DisplayName = "Acme Tray", Path = Tool, RuleId = "acme", Group = Group.Always, Unchecked = true };
        var text = AppReport.Build("1", "Windows", Blocking(), Array.Empty<AppReport.ClosedApp>(), DateTimeOffset.UnixEpoch, _ => Signer, _ => false,
            new SystemFolders(@"C:\Windows", @"C:\Program Files\FocusGuard", @"C:\Program Files"), Array.Empty<string>(), new[] { waiting });
        Assert.Contains("left open until they are sorted: 1", text);
        Assert.Contains("acme.exe (Acme Tray)", text);
        Assert.Contains("Acme Ltd", text);
    }
}
