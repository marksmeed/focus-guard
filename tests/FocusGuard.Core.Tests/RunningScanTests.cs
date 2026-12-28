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
        Assert.Equal(expected, May(path));

    private static bool May(string path, string? name = null, string details = "", bool browserEngine = false, string? store = null) =>
        RunningScan.MayLeaveOpen(path, name, new ProgramFacts(null, details, browserEngine), Folders, AppCategories.BuiltIn, store);

    [Theory]
    [InlineData(@"D:\SteamLibrary\steamapps\common\Space Tool\update.exe")]
    [InlineData(@"D:\SteamLibrary\steamapps\common\Space Tool\crash-helper.exe")]
    [InlineData(@"C:\Program Files\dotnet\dotnet.exe")]
    [InlineData(@"C:\Tools\python3.12.exe")]
    [InlineData(@"C:\Program Files\Git\usr\bin\bash.exe")]
    [InlineData(@"C:\Program Files\BlueStacks_nxt\HD-Player.exe")]
    [InlineData(@"C:\Program Files\Oracle\VirtualBox\VBoxSVC.exe")]
    [InlineData(@"C:\RetroArch-Win64\retroarch.exe")]
    [InlineData(@"C:\Program Files\Moonlight Game Streaming\Moonlight.exe")]
    [InlineData(@"C:\Program Files (x86)\AnyDesk\AnyDesk.exe")]
    [InlineData(@"C:\Program Files\Proton\VPN\v3.1\ProtonVPN.Client.exe")]
    [InlineData(@"C:\Users\sam\AppData\Local\NVIDIA Corporation\GeForceNOW\CEF\GeForceNOW.exe")]
    [InlineData(@"C:\Program Files\Parsec\parsecd.exe")]
    public void OnesThatRunOrShowOtherThingsWaitForAParent(string path) => Assert.False(May(path));

    [Fact]
    public void ItLooksAtMoreThanTheFileName()
    {
        Assert.True(May(Tool, "Acme Tray", "Acme Tray | Acme | acme.exe | acme"));
        Assert.True(May(@"C:\Users\gamer\AppData\Local\Acme\acme.exe"));
        Assert.False(May(Tool, "Firefox", "Firefox | Firefox | firefox.exe | firefox"));
        Assert.False(May(Tool, "Python", "Python | Python | python.exe | Python Application"));
        Assert.False(May(Tool, null, "OpenJDK Platform binary | OpenJDK Platform 21 | java.exe | java"));
        Assert.False(May(Tool, null, ".NET Host | .NET | dotnet.dll | .NET Host"));
        Assert.False(May(Tool, browserEngine: true));
    }

    [Fact]
    public void AStoreAppIsOnlyLeftOpenOnceTheStoreHasSaidItIsNoGame()
    {
        const string app = @"C:\Program Files\WindowsApps\Acme.Fun_1.0.0.0_x64__abcdefghjkmnp\Fun.exe";
        Assert.False(May(app));
        Assert.False(May(app, store: "Games"));
        Assert.True(May(app, store: ""));
    }

    [Fact]
    public void AnUnsignedProgramIsKnownByItsFile()
    {
        var config = Checked(new FoundProgram(Tool, "Acme Tray", null, "AA"));
        Rule? With(LimiterConfig c, string? print) => new RuleEngine(c, new LimiterState()).MatchApp(new AppInfo(Tool, null, print));
        Assert.True(With(config, "aa")!.Unchecked);
        Assert.Null(With(config, "BB"));
        Assert.Null(With(config, null));
        Assert.Empty(RunningScan.LeaveOpen(Blocking(), new[] { new FoundProgram(Tool) }).Names); // Couldn't be read.

        var again = RunningScan.LeaveOpen(config, new[] { new FoundProgram(Tool, "Acme Tray", null, "BB") }).Config;
        Assert.Equal(config.Rules.Count, again.Rules.Count);
        Assert.NotNull(With(again, "BB"));
        Assert.Null(With(again, "AA"));
        Assert.NotNull(With(RuleEditor.SetAppGroup(config, Tool, Group.Always), "BB")); // A parent's own choice holds.
    }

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
    public void AToolIsSortedOnceTheListKnowsIt()
    {
        var config = AppGroups.AddUtilities(AppGroups.Ensure(Checked(new FoundProgram(Tool, "Acme Tray", Signer))));
        var app = new AppToSort(Tool, "Acme Tray", null, Signer);
        Assert.Empty(AppCategories.AutoSort(config, new[] { app }, AppCategories.BuiltIn).Sorted);
        Assert.True(Match(config, Tool, Signer)!.Unchecked);
        var list = AppCategories.BuiltIn with { Tools = AppCategories.BuiltIn.Tools.Append(new ToolEntry { Name = "Acme Tray", ExeNames = new() { "acme.exe" }, SignedBy = new() { "O=Acme Ltd" } }).ToList() };
        var rule = Match(AppCategories.AutoSort(config, new[] { app }, list).Config, Tool, Signer)!;
        Assert.Equal(AppGroups.UtilitiesId, rule.GroupId);
        Assert.False(rule.Unchecked);
    }

    [Theory]
    [InlineData(1, 1, true, "Found 1 program that needs sorting. It stays open until you choose.")]
    [InlineData(3, 5, true, "Found 3 programs that need sorting. They stay open until you choose.")]
    [InlineData(0, 1, true, "Nothing new. 1 program from before still needs sorting.")]
    [InlineData(0, 2, true, "Nothing new. 2 programs from before still need sorting.")]
    [InlineData(0, 0, true, "Nothing new. Every program that is running is already sorted.")]
    [InlineData(0, 0, false, "Nothing new. Your child isn't signed in, so sign in to their account and check again.")]
    public void TheCheckSaysWhatItFound(int found, int waiting, bool signedIn, string expected) => Assert.Equal(expected, RunningScan.Answer(found, waiting, signedIn));

    [Fact]
    public void TheReportListsWhatIsWaiting()
    {
        var waiting = new SeenApp { ExeName = "acme.exe", DisplayName = "Acme Tray", Path = Tool, RuleId = "acme", Group = Group.Always, Unchecked = true };
        var text = AppReport.Build("1", "Windows", "ESET", Blocking(), Array.Empty<AppReport.ClosedApp>(), DateTimeOffset.UnixEpoch, _ => Signer, _ => false,
            new SystemFolders(@"C:\Windows", @"C:\Program Files\FocusGuard", @"C:\Program Files"), Array.Empty<string>(), new[] { waiting });
        Assert.Contains("left open until they are sorted: 1", text);
        Assert.Contains("acme.exe (Acme Tray)", text);
        Assert.Contains("Acme Ltd", text);
    }
}
