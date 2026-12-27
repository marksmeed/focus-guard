using System.Xml.Linq;
using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class AppRulesTests
{
    private const string Child = "S-1-5-21-1326781838-1725453237-3268527573-1002";
    private const string Other = "S-1-5-21-1326781838-1725453237-3268527573-1003";
    private const string Game = @"C:\Games\Blocks\Blocks.exe";
    private static readonly SystemFolders Folders = new(@"C:\Windows", @"C:\Program Files\FocusGuard");
    private static bool Never(string path) => AppRules.NeverRefuse(path, Folders);
    private static string? Build(IEnumerable<string> paths, IEnumerable<string> sids) => AppRules.Build(paths, sids, Never, out _);

    [Fact]
    public void AListLetsEverythingRunAndRefusesOnlyTheNamedFileForTheChild()
    {
        var rules = XElement.Parse(Build(new[] { Game }, new[] { Child })!).Elements().ToList();
        Assert.Equal(2, rules.Count);
        Assert.Equal(("S-1-1-0", "Allow", "*"), Parts(rules[0]));
        Assert.Equal((Child, "Deny", Game), Parts(rules[1]));
    }

    private static (string, string, string) Parts(XElement rule) =>
        ((string)rule.Attribute("UserOrGroupSid")!, (string)rule.Attribute("Action")!, (string)rule.Descendants("FilePathCondition").Single().Attribute("Path")!);

    [Fact]
    public void NothingToRefuseOrNobodyLimitedMeansNoListAtAll()
    {
        Assert.Null(AppRules.Build(Array.Empty<string>(), new[] { Child }, Never, out var why));
        Assert.Null(why);
        Assert.Null(AppRules.Build(new[] { Game }, Array.Empty<string>(), Never, out why));
        Assert.Null(why);
    }

    [Fact]
    public void TheSameListIsWrittenTheSameWayWhateverTheOrder()
    {
        var a = Build(new[] { Game, @"D:\Play\Race.exe" }, new[] { Child, Other });
        var b = Build(new[] { @"d:\play\race.exe".ToUpperInvariant().Replace("D:\\PLAY\\RACE.EXE", @"D:\Play\Race.exe"), Game, Game }, new[] { Other, Child });
        Assert.Equal(a, b);
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\cmd.exe")]
    [InlineData(@"C:\Windows\explorer.exe")]
    [InlineData(@"c:\windows\Temp\game.exe")]
    [InlineData(@"C:\Program Files\FocusGuard\FocusGuard.Tray.exe")]
    [InlineData(@"C:\Program Files\FocusGuard\Other.exe")]
    [InlineData(@"C:\ProgramData\Microsoft\Windows Defender\Platform\4.18\MsMpEng.exe")]
    [InlineData(@"C:\Program Files\Windows Defender\MsMpEng.exe")]
    [InlineData(@"C:\Program Files (x86)\Microsoft\EdgeWebView\msedgewebview2.exe")]
    [InlineData(@"C:\Program Files\Java\bin\javaw.exe")]
    [InlineData(@"C:\Program Files\dotnet\dotnet.exe")]
    [InlineData(@"C:\Program Files\Blocks\unins000.exe")]
    [InlineData(@"C:\Games\*\Blocks.exe")]
    [InlineData(@"*")]
    [InlineData(@"C:\Games\*")]
    [InlineData(@"%PROGRAMFILES%\Blocks\Blocks.exe")]
    [InlineData(@"\\server\share\Blocks.exe")]
    [InlineData(@"C:\Games\..\Windows\System32\cmd.exe")]
    [InlineData(@"C:\Games\Blocks")]
    [InlineData(@"C:\Games\Blocks.dll")]
    [InlineData(@"Blocks.exe")]
    [InlineData("")]
    public void TheseAreNeverRefused(string path)
    {
        Assert.True(Never(path));
        Assert.Null(Build(new[] { path }, new[] { Child }));
        var mixed = Build(new[] { path, Game }, new[] { Child })!;
        Assert.Equal(new[] { Game }, XElement.Parse(mixed).Elements().Where(r => (string)r.Attribute("Action")! == "Deny").Select(r => Parts(r).Item3));
    }

    [Theory]
    [InlineData("S-1-1-0")]            // Everyone
    [InlineData("S-1-5-18")]           // SYSTEM
    [InlineData("S-1-5-32-544")]       // Administrators
    [InlineData("S-1-5-32-545")]       // Users
    [InlineData("S-1-5-11")]           // Authenticated users
    [InlineData("S-1-5-21-")]
    [InlineData("S-1-5-21-1\" Action=\"Allow")]
    [InlineData("")]
    public void OnlyAPersonsAccountCanBeNamed(string sid)
    {
        Assert.False(AppRules.IsPersonSid(sid));
        Assert.Null(Build(new[] { Game }, new[] { sid }));
    }

    [Fact]
    public void AnAmpersandInAFolderNameSurvives()
    {
        const string path = @"C:\Games\Cops & Robbers\Play.exe";
        var xml = Build(new[] { path }, new[] { Child })!;
        Assert.Contains("&amp;", xml);
        Assert.Equal(path, (string)XElement.Parse(xml).Descendants("FilePathCondition").Last().Attribute("Path")!);
    }

    [Fact]
    public void AListIsCutOffAtItsLimit()
    {
        var many = Enumerable.Range(0, AppRules.MostApps + 50).Select(i => $@"C:\Games\G{i:0000}\Play.exe");
        Assert.Equal(1 + AppRules.MostApps, XElement.Parse(Build(many, new[] { Child })!).Elements().Count());
    }

    private static string Good => AppRules.Build(new[] { Game }, new[] { Child }, Never, out _)!;
    private static string? Problem(string xml) => AppRules.Problem(xml, new[] { Child }, Never);

    [Fact]
    public void AGoodListHasNoProblem() => Assert.Null(Problem(Good));

    [Fact]
    public void AListWithoutTheLineThatLetsEverythingRunIsRefused()
    {
        var rules = XElement.Parse(Good);
        rules.Elements().First().Remove();
        Assert.NotNull(Problem(rules.ToString()));
    }

    [Fact]
    public void AListThatOnlyAllowsSomePlacesIsRefused() =>
        Assert.NotNull(Problem(Good.Replace("Path=\"*\"", "Path=\"%WINDIR%\\*\"")));

    [Fact]
    public void AllowingOnlySomePeopleIsRefused() =>
        Assert.NotNull(Problem(Good.Replace("S-1-1-0", "S-1-5-32-544")));

    [Fact]
    public void RefusingForAnAccountThatIsNotLimitedIsRefused() =>
        Assert.NotNull(Problem(Good.Replace(Child, Other)));

    [Fact]
    public void RefusingForEveryoneIsRefused()
    {
        var rules = XElement.Parse(Good);
        rules.Elements().Last().SetAttributeValue("UserOrGroupSid", "S-1-1-0");
        Assert.NotNull(Problem(rules.ToString()));
    }

    [Theory]
    [InlineData(@"C:\Windows\explorer.exe")]
    [InlineData(@"*")]
    [InlineData(@"C:\Games\*")]
    [InlineData(@"C:\Program Files\FocusGuard\FocusGuard.Tray.exe")]
    public void RefusingSomethingThatMustRunIsRefused(string path) =>
        Assert.NotNull(Problem(Good.Replace(Game, path)));

    [Fact]
    public void ARuleByMakerIsRefused()
    {
        var rules = XElement.Parse(Good);
        rules.Add(XElement.Parse("<FilePublisherRule Id=\"x\" Name=\"n\" Description=\"\" UserOrGroupSid=\"" + Child + "\" Action=\"Deny\"><Conditions><FilePublisherCondition PublisherName=\"O=SOMEONE\" ProductName=\"*\" BinaryName=\"*\" /></Conditions></FilePublisherRule>"));
        Assert.NotNull(Problem(rules.ToString()));
    }

    [Fact]
    public void ARuleWithExceptionsOrTwoPlacesIsRefused()
    {
        var rules = XElement.Parse(Good);
        rules.Elements().Last().Element("Conditions")!.Add(new XElement("FilePathCondition", new XAttribute("Path", @"C:\Games\Two.exe")));
        Assert.NotNull(Problem(rules.ToString()));
        rules = XElement.Parse(Good);
        rules.Elements().First().Add(new XElement("Exceptions", new XElement("FilePathCondition", new XAttribute("Path", @"C:\Windows\*"))));
        Assert.NotNull(Problem(rules.ToString()));
    }

    [Theory]
    [InlineData("AuditOnly")]
    [InlineData("NotConfigured")]
    public void AListThatIsNotSwitchedOnIsRefused(string mode) =>
        Assert.NotNull(Problem(Good.Replace("Enabled", mode)));

    [Fact]
    public void RubbishIsRefused()
    {
        Assert.NotNull(Problem("not xml"));
        Assert.NotNull(Problem("<RuleCollection Type=\"Dll\" EnforcementMode=\"Enabled\" />"));
        Assert.NotNull(Problem("<RuleCollection Type=\"Exe\" EnforcementMode=\"Enabled\" />"));
    }

    // ---- The programs to refuse

    [Fact]
    public void AClosedAppIsRefusedUntilItsRuleAllowsIt()
    {
        var apps = new RefusedApps();
        apps.Refuse(Game, "blocks", "Blocks");
        apps.Refuse(@"C:\Games\Race\Race.exe", "race", "Race");
        var before = apps.Version;
        Assert.False(apps.Review(_ => true));
        Assert.Equal(before, apps.Version);
        Assert.True(apps.Review(id => id != "blocks"));
        Assert.Equal(new[] { "race" }, apps.All.Select(a => a.RuleId));
        Assert.True(apps.Version > before);
    }

    [Fact]
    public void TheSameAppTwiceChangesNothing()
    {
        var apps = new RefusedApps();
        apps.Refuse(Game, "blocks", "Blocks");
        var version = apps.Version;
        apps.Refuse(Game.ToUpperInvariant(), "blocks", "Blocks");
        Assert.Equal(version, apps.Version);
        Assert.Equal(1, apps.Count);
    }

    [Fact]
    public void AnAppOnNoListIsNeverNoted()
    {
        var apps = new RefusedApps();
        apps.Refuse(Game, RuleEngine.UnlistedAppId(Game), "Blocks");
        apps.Refuse(Game, RuleEngine.UnlistedRuleId, "Blocks");
        apps.Refuse(Game, "", "Blocks");
        Assert.Equal(0, apps.Count);
    }

    [Fact]
    public void TwoFilesOfOneRuleComeOffTogetherAndTheRuleIsAskedOnce()
    {
        var apps = new RefusedApps();
        apps.Refuse(Game, "blocks", "Blocks");
        apps.Refuse(@"C:\Games\Blocks\Launcher.exe", "blocks", "Blocks");
        var asked = 0;
        Assert.True(apps.Review(_ => { asked++; return false; }));
        Assert.Equal(1, asked);
        Assert.Equal(0, apps.Count);
    }

    [Fact]
    public void TheListSurvivesARestart_AndRubbishGivesAnEmptyOne()
    {
        var apps = new RefusedApps();
        apps.Refuse(Game, "blocks", "Blocks");
        var again = new RefusedApps();
        again.Load(apps.ToJson());
        Assert.Equal(apps.All, again.All);
        var empty = new RefusedApps();
        empty.Load("{ not json");
        empty.Load(null);
        empty.Load("[null,{\"Path\":null}]");
        Assert.Equal(0, empty.Count);
    }

    [Fact]
    public void AtItsLimitTheNewestPushesOutTheOldest()
    {
        var apps = new RefusedApps();
        for (var i = 0; i < AppRules.MostApps + 20; i++) apps.Refuse($@"C:\Games\G{i}\Play.exe", "g" + i, "G");
        Assert.Equal(AppRules.MostApps, apps.Count);
        Assert.Null(apps.Find(@"C:\Games\G0\Play.exe"));
        Assert.Null(apps.Find(@"C:\Games\G19\Play.exe"));
        Assert.NotNull(apps.Find(@"C:\Games\G20\Play.exe"));
        Assert.NotNull(apps.Find($@"C:\Games\G{AppRules.MostApps + 19}\Play.exe"));
    }

    [Fact]
    public void ASavedListKeepsItsOrder()
    {
        var apps = new RefusedApps();
        apps.Refuse(@"D:\Z.exe", "r", "Z");
        apps.Refuse(@"C:\A.exe", "r", "A");
        var again = new RefusedApps();
        again.Load(apps.ToJson());
        Assert.Equal(new[] { @"D:\Z.exe", @"C:\A.exe" }, again.All.Select(a => a.Path));
    }

    [Fact]
    public void FilesThatHaveGoneComeOff()
    {
        var apps = new RefusedApps();
        apps.Refuse(Game, "r", "Blocks");
        apps.Refuse(@"C:\Games\Gone.exe", "r", "Gone");
        var before = apps.Version;
        Assert.True(apps.DropGone(p => p == Game));
        Assert.Equal(new[] { Game }, apps.All.Select(a => a.Path));
        Assert.True(apps.Version > before);
        Assert.False(apps.DropGone(_ => true));
    }

    [Fact]
    public void AShorterListIsKnownAsShorter()
    {
        var both = Build(new[] { Game, @"D:\Play\Race.exe" }, new[] { Child, Other })!;
        var one = Build(new[] { Game }, new[] { Child, Other })!;
        var oneChild = Build(new[] { Game, @"D:\Play\Race.exe" }, new[] { Child })!;
        var another = Build(new[] { Game, @"D:\Play\Jump.exe" }, new[] { Child, Other })!;
        Assert.True(AppRules.OnlyShorter(both, one));
        Assert.True(AppRules.OnlyShorter(both, oneChild));
        Assert.True(AppRules.OnlyShorter(both, both));
        Assert.False(AppRules.OnlyShorter(one, both));
        Assert.False(AppRules.OnlyShorter(oneChild, both));
        Assert.False(AppRules.OnlyShorter(both, another));
        Assert.True(AppRules.OnlyShorter(both, one.Replace(@"C:\Games\Blocks\Blocks.exe", @"c:\games\blocks\BLOCKS.EXE")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a list")]
    [InlineData("<RuleCollection><FilePublisherRule Action=\"Deny\" UserOrGroupSid=\"S-1-1-0\" /></RuleCollection>")]
    public void AnUnreadableListIsNeverShorter(string odd)
    {
        Assert.False(AppRules.OnlyShorter(Good, odd));
        Assert.False(AppRules.OnlyShorter(odd, Good));
    }

    [Fact]
    public void OneProgramSeenAgainAndAgainIsOneStart()
    {
        var started = new StartedAnyway();
        var at = new DateTime(2026, 12, 26, 10, 0, 0, DateTimeKind.Utc);
        for (var look = 0; look < 50; look++) Assert.False(started.Note(4120, at));
        Assert.True(started.Note(5200, at.AddMinutes(3)));
    }

    [Fact]
    public void AfterAResetTheCountBeginsAgain()
    {
        var started = new StartedAnyway();
        var at = new DateTime(2026, 12, 26, 10, 0, 0, DateTimeKind.Utc);
        started.Note(1, at);
        started.Reset();
        Assert.False(started.Note(2, at));
        Assert.True(started.Note(2, at.AddSeconds(1))); // The same number given to a later program is another program.
    }

    [Theory]
    [InlineData(@"C:\Games\Blocks\msedgewebview2.exe")]
    [InlineData(@"C:\Users\Sam\Downloads\setup.exe")]
    [InlineData(@"D:\Play\node.exe")]
    public void ASharedNameAloneDoesNotKeepAFileOffTheList(string path) => Assert.False(Never(path));

    [Fact]
    public void APcThatGetsBetaVersionsHasItTurnedOnOnceUnlessAParentChose()
    {
        Assert.False(new LimiterConfig().StopsAppsOpening);
        Assert.False(AppRules.TurnsOnWithBeta(new LimiterConfig()));
        Assert.True(AppRules.TurnsOnWithBeta(new LimiterConfig { BetaUpdates = true }));
        Assert.False(new LimiterConfig { BetaUpdates = true }.StopsAppsOpening); // Not before it is turned on and said.
        Assert.False(AppRules.TurnsOnWithBeta(new LimiterConfig { BetaUpdates = true, StopAppsOpening = false }));
        Assert.False(AppRules.TurnsOnWithBeta(new LimiterConfig { BetaUpdates = true, StopAppsOpening = true }));
        Assert.True(new LimiterConfig { StopAppsOpening = true }.StopsAppsOpening);
    }

    [Fact]
    public void AChoiceSavedByAnEarlierVersionIsKept()
    {
        var options = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        Assert.Null(System.Text.Json.JsonSerializer.Deserialize<LimiterConfig>("{}", options)!.StopAppsOpening);
        Assert.False(AppRules.TurnsOnWithBeta(System.Text.Json.JsonSerializer.Deserialize<LimiterConfig>("{\"stopAppsOpening\":false,\"betaUpdates\":true}", options)!));
        Assert.True(System.Text.Json.JsonSerializer.Deserialize<LimiterConfig>("{\"stopAppsOpening\":true}", options)!.StopsAppsOpening);
    }

    [Theory]
    [InlineData(@"C:\Program Files\WindowsApps\Microsoft.WindowsCalculator_11.2502.2.0_x64__8wekyb3d8bbwe\CalculatorApp.exe")]
    [InlineData(@"D:\WindowsApps\Some.Game_1.0.0.0_x64__abc\game.exe")]
    [InlineData(@"C:\program files\windowsapps\Some.Game_1.0.0.0_x64__abc\bin\game.exe")]
    [InlineData(@"C:\XboxGames\Minecraft Launcher\Content\Minecraft.exe")]
    [InlineData(@"E:\xboxgames\Forza Horizon 5\Content\ForzaHorizon5.exe")]
    [InlineData(@"C:\Program Files\ModifiableWindowsApps\Halo\halo.exe")]
    public void AppsFromTheStoreStayOffTheList(string path)
    {
        Assert.True(Never(path));
        Assert.Null(Build(new[] { path }, new[] { "S-1-5-21-1-2-3-1001" }));
    }
}
