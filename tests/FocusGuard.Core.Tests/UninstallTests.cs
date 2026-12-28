using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class UninstallTests
{
    private const string System32 = @"C:\Windows\System32";
    private const string Code = "{12345678-ABCD-1234-ABCD-1234567890AB}";
    private static readonly DateTimeOffset Now = new(2027, 2, 1, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(@"""C:\Program Files\App\unins000.exe"" /LOG", @"C:\Program Files\App\unins000.exe", "/LOG")]
    [InlineData(@"C:\Program Files\App\unins000.exe /x", @"C:\Program Files\App\unins000.exe", "/x")]
    [InlineData(@"C:\Program Files\App\unins000.exe", @"C:\Program Files\App\unins000.exe", "")]
    [InlineData("MsiExec.exe /I" + Code, @"C:\Windows\System32\msiexec.exe", "/X" + Code)]
    [InlineData(@"""C:\Users\Sam\msiexec.exe"" /X" + Code + " EVIL=1", @"C:\Windows\System32\msiexec.exe", "/X" + Code)]
    public void AnUninstallCommandIsRead(string text, string file, string arguments) =>
        Assert.Equal((file, arguments), Uninstall.Command(text, false, "App", System32, _ => _ == @"C:\Program Files\App\unins000.exe"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("MsiExec.exe /I something")]
    [InlineData(@"C:\Windows\System32\cmd.exe /c del x")]
    [InlineData(@"""C:\Windows\System32\rundll32.exe"" x.dll,Remove")]
    [InlineData(@"\\server\share\remove.exe")]
    [InlineData(@"remove.exe /S")]
    [InlineData(@"C:\Program Files\App\..\..\x.exe")]
    [InlineData(@"C:\Program Files\App\remove.bat")]
    public void OneThatCantBeToldForCertainIsNotOffered(string? text) => Assert.Null(Uninstall.Command(text, false, "App", System32, _ => true));

    [Fact]
    public void WindowsInstallerGoesByTheKey() =>
        Assert.Equal((@"C:\Windows\System32\msiexec.exe", "/X" + Code), Uninstall.Command("anything", true, Code, System32, _ => true));

    [Fact]
    public void AMissingUninstallerIsNotOffered() => Assert.Null(Uninstall.Command(@"""C:\Apps\x.exe""", false, "App", System32, _ => false));

    [Theory]
    [InlineData("Microsoft.WindowsMaps_1.0.0.0_x64__8wekyb3d8bbwe", true)]
    [InlineData("Microsoft.WindowsMaps_8wekyb3d8bbwe", false)]
    [InlineData("Microsoft.WindowsMaps_1.0.0.0_x64__8wekyb3d8bbwe'; calc", false)]
    [InlineData("Microsoft.WindowsMaps_1.0.0.0_x64__8wekyb3d8bbwe\n", false)]
    [InlineData(null, false)]
    public void OnlyAWholePackageNameCounts(string? name, bool ok) => Assert.Equal(ok, Uninstall.IsPackage(name));

    [Theory]
    [InlineData(@"C:\Program Files\App\", @"C:\Program Files\App")]
    [InlineData(@"""C:\Games\App""", @"C:\Games\App")]
    [InlineData(@"C:\Program Files", null)]
    [InlineData(@"C:\", null)]
    [InlineData(@"C:\Users", null)]
    [InlineData(@"C:\Program Files\Common Files", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void AFolderThatAppsShareIsNobodys(string? folder, string? own) =>
        Assert.Equal(own, Uninstall.OwnFolder(folder, new[] { @"C:\Program Files", @"C:\Windows", @"C:\Users\Sam" }));

    private static InstalledProgram Program(string name, string? maker = "Example Ltd", string? folder = null) =>
        new(name, maker, new[] { folder ?? $@"C:\Program Files\{name}" }, $@"C:\Program Files\{name}\uninstall.exe", "", Key: "PC|" + name);
    private static SeenApp App(string name, int starts = 1, int usedDaysAgo = 0, int listedDaysAgo = 60, string? group = null) => new()
    {
        Path = $@"C:\Program Files\{name}\{name}.exe", ExeName = name + ".exe", DisplayName = name, Starts = starts, Installed = true, GroupId = group,
        LastSeen = starts == 0 ? DateTimeOffset.MinValue : Now.AddDays(-usedDaysAgo), ListedAt = Now.AddDays(-listedDaysAgo),
    };
    private static FoundItem Item(string name, bool known = true, string? need = null, bool always = false, string? group = null, Advice advice = Advice.YouChoose) => new()
    {
        Path = $@"C:\Program Files\{name}\{name}.exe", Name = name, What = "Does something useful.", Known = known, Need = need, Why = need is null ? null : "A good reason.", AlwaysOpen = always, GroupId = group, Advice = advice,
    };
    private static List<UninstallOffer> Offers(InstalledProgram program, SeenApp? app, FoundItem? item, bool others = false, IReadOnlyList<GuideEntry>? advice = null) =>
        Uninstall.Offers(new[] { program }, app is null ? Array.Empty<SeenApp>() : new[] { app }, item is null ? Array.Empty<FoundItem>() : new[] { item }, advice ?? KnownPrograms.BuiltIn.Guide, others, Now);

    [Fact]
    public void ANestedAppIsItsOwnAndSharedOnesAreNobodys()
    {
        var suite = Program("Suite");
        var part = Program("Part", folder: @"C:\Program Files\Suite\Part");
        Assert.Same(part, Uninstall.Of(@"C:\Program Files\Suite\Part\a.exe", new[] { suite, part }));
        Assert.Same(suite, Uninstall.Of(@"C:\Program Files\Suite\a.exe", new[] { suite, part }));
        Assert.Null(Uninstall.Of(@"C:\Program Files\Suite2\a.exe", new[] { suite, part }));
        Assert.Null(Uninstall.Of(@"C:\Program Files\Suite\a.exe", new[] { suite, Program("Other", folder: @"C:\Program Files\Suite") }));
        var store = new InstalledProgram("Maps", null, Array.Empty<string>(), "", "", "Microsoft.WindowsMaps_1.0.0.0_x64__8wekyb3d8bbwe");
        Assert.Same(store, Uninstall.Of(@"C:\Program Files\WindowsApps\Microsoft.WindowsMaps_1.0.0.0_x64__8wekyb3d8bbwe\Maps.exe", new[] { suite, store }));
    }

    [Fact]
    public void OnlyTheCheckedListSaysAnAppCanProbablyGo()
    {
        var store = new InstalledProgram("Maps", null, Array.Empty<string>(), "", "", "Microsoft.WindowsMaps_1.0.0.0_x64__8wekyb3d8bbwe");
        const string maps = @"C:\Program Files\WindowsApps\Microsoft.WindowsMaps_1.0.0.0_x64__8wekyb3d8bbwe\Maps.exe";
        var sure = Assert.Single(Offers(store, App("Maps") with { Path = maps }, Item("Maps", need: GuideEntry.NotNeeded) with { Path = maps }));
        Assert.True(sure is { Listed: true, NotNeeded: true, Why: "A good reason." });
        // Not opened for weeks: it depends.
        var idle = Assert.Single(Offers(Program("Idle"), App("Idle", usedDaysAgo: 24), Item("Idle")));
        Assert.True(idle is { Listed: true, NotNeeded: false, Why: "Not opened for 3 weeks." });
        Assert.Equal("Not opened on your child’s account for 3 weeks.", Assert.Single(Offers(Program("Idle"), App("Idle", usedDaysAgo: 24), Item("Idle"), others: true)).Why);
        Assert.StartsWith("Not opened since FocusCollie first saw it, on ", Assert.Single(Offers(Program("New"), App("New", starts: 0), Item("New"))).Why);
    }

    [Fact]
    public void AnAppInUseOrNewOrUnknownIsOnlyInItsMenu()
    {
        Assert.False(Assert.Single(Offers(Program("Used"), App("Used", usedDaysAgo: 3), Item("Used"))).Listed);
        Assert.False(Assert.Single(Offers(Program("New"), App("New", starts: 0, listedDaysAgo: 5), Item("New"))).Listed);
        Assert.False(Assert.Single(Offers(Program("Odd"), App("Odd", usedDaysAgo: 40), Item("Odd", known: false))).Listed);
    }

    [Fact]
    public void WhatThePcNeedsIsNeverOffered()
    {
        Assert.Empty(Offers(Program("Sound"), App("Sound", usedDaysAgo: 90), Item("Sound", always: true)));
        Assert.Empty(Offers(Program("Lights"), App("Lights", usedDaysAgo: 90), Item("Lights", advice: Advice.LeaveOpen)));
        Assert.Empty(Offers(Program("Driver"), null, null)); // Nothing is known about it.
    }

    [Fact]
    public void AdviceAboutAPartIsNotAboutTheWholeApp()
    {
        // A Flash player inside another app of Adobe's.
        var animate = Program("Adobe Animate 2024", "Adobe Inc.");
        var part = App("Adobe Animate 2024", usedDaysAgo: 60) with { Path = @"C:\Program Files\Adobe Animate 2024\Players\FlashPlayer.exe", DisplayName = "Adobe Flash Player" };
        var offer = Assert.Single(Offers(animate, part, Item("Adobe Flash Player", need: GuideEntry.NotNeeded) with { Path = part.Path }));
        Assert.True(offer is { Name: "Adobe Animate 2024", Listed: false, NotNeeded: false, After: null });
        // WebAdvisor's program in the folder of the antivirus.
        var antivirus = Program("McAfee Total Protection", "McAfee, LLC", @"C:\Program Files\McAfee");
        var advisor = App("x") with { Path = @"C:\Program Files\McAfee\WebAdvisor\UIHost.exe" };
        Assert.Empty(Offers(antivirus, advisor, Item("McAfee WebAdvisor", need: GuideEntry.Depends, always: true) with { Path = advisor.Path }));
        Assert.Empty(Offers(antivirus, advisor, Item("McAfee WebAdvisor", need: GuideEntry.Depends) with { Path = advisor.Path }).Where(o => o.Listed));
    }

    [Fact]
    public void WebAdvisorCanGoButNotWithAnAntivirusInItsFolder()
    {
        var why = KnownPrograms.BuiltIn.Guide.Single(e => e.Name == "McAfee WebAdvisor").Why;
        var program = Program("WebAdvisor by McAfee", "McAfee, LLC", @"C:\Program Files\McAfee");
        var host = Item("McAfee WebAdvisor", need: GuideEntry.Depends, always: true) with { Path = @"C:\Program Files\McAfee\UIHost.exe", Why = why };
        var antivirus = Item("McAfee", always: true) with { Path = @"C:\Program Files\McAfee\MfeAVSvc.exe" };
        List<UninstallOffer> With(params FoundItem[] items) => Uninstall.Offers(new[] { program }, Array.Empty<SeenApp>(), items, KnownPrograms.BuiltIn.Guide, false, Now);
        Assert.Equal("McAfee WebAdvisor", Assert.Single(With(host)).Name);
        Assert.Empty(With(host, antivirus));
    }

    [Fact]
    public void OneAccountsOwnEntryGetsNoAdvice() => Assert.Empty(Offers(Program("QuickTime 7", "Apple Inc.") with { Key = "User|QuickTime" }, null, null));

    [Fact]
    public void ALauncherIsNotAnUninstaller()
    {
        var game = Program("Blocks") with { File = @"C:\Steam\steam.exe", Arguments = "steam://uninstall/1" };
        Assert.True(game.ByLauncher);
        Assert.Contains(Uninstall.Before(Assert.Single(Offers(game, App("Blocks", group: "games"), Item("Blocks", group: "games")))), l => l.Contains("launcher"));
    }

    [Fact]
    public void AGameWarnsAboutItsSaves()
    {
        var game = Assert.Single(Offers(Program("Blocks"), App("Blocks", usedDaysAgo: 30, group: "games"), Item("Blocks", group: "games")));
        Assert.True(game.Game);
        Assert.Equal("Not opened for 4 weeks. Uninstalling it may delete saved games.", game.Why);
    }

    [Theory]
    [InlineData("Wondershare NativePush(Build 1.0.1.0)", "Wondershare Software", "Wondershare NativePush", true)]
    [InlineData("QuickTime 7", "Apple Inc.", "QuickTime 7", true)]
    [InlineData("Adobe Flash Player 32 NPAPI", "Adobe", "Adobe Flash Player", true)]
    public void AnAppIsKnownByTheNameWindowsShows(string shown, string maker, string name, bool sure)
    {
        var offer = Assert.Single(Offers(Program(shown, maker), null, null));
        Assert.Equal((name, true, sure), (offer.Name, offer.Listed, offer.NotNeeded));
    }

    [Theory]
    [InlineData("QuickTime 7", "Somebody Else")]
    [InlineData("QuickTimer", "Apple Inc.")]
    [InlineData("QuickTime 7", null)]
    public void AnotherMakersAppIsNot(string shown, string? maker) => Assert.Empty(Offers(Program(shown, maker), null, null));

    // ---------- While it runs ----------

    private const string Remover = @"C:\Program Files\Old\uninstall.exe";
    private readonly Dictionary<int, DateTime> _running = new();
    private bool Covers(UninstallWatch watch, int id, string path, int? parent, DateTimeOffset now, bool onNoList = true) =>
        watch.Covers(id, path, onNoList, _running.TryGetValue(id, out var s) ? s : null, () => parent, p => _running.TryGetValue(p, out var t) ? t : null, now);

    [Fact]
    public void TheUninstallerAndWhatItStartsMayRun()
    {
        var watch = new UninstallWatch();
        _running[1] = Now.UtcDateTime.AddSeconds(1);
        Assert.False(Covers(watch, 1, Remover, 99, Now.AddSeconds(1)));
        watch.Begin("Old", Remover, Now, Now.UtcDateTime);
        Assert.True(Covers(watch, 1, Remover, 99, Now.AddSeconds(1), onNoList: false)); // Its app may be blocked.
        _running[2] = Now.UtcDateTime.AddSeconds(2);
        _running.Remove(1); // It ends once its copy runs.
        Assert.True(Covers(watch, 2, @"C:\Users\Sam\AppData\Local\Temp\~nsu.tmp\Un_A.exe", 1, Now.AddSeconds(3)));
        _running[3] = Now.UtcDateTime.AddSeconds(4);
        Assert.False(Covers(watch, 3, @"C:\Games\game.exe", 99, Now.AddSeconds(4)));
        Assert.False(Covers(watch, 3, @"C:\Games\game.exe", 2, Now.AddSeconds(4), onNoList: false)); // It has a rule.
        Assert.False(Covers(watch, 3, @"C:\Program Files\Mozilla Firefox\firefox.exe", 2, Now.AddSeconds(4)));
    }

    [Fact]
    public void OneThatRanBeforeIsNotPartOfIt()
    {
        var watch = new UninstallWatch();
        _running[1] = Now.UtcDateTime.AddMinutes(-5);
        watch.Begin("Old", Remover, Now, Now.UtcDateTime);
        Assert.False(Covers(watch, 1, Remover, 99, Now.AddSeconds(1)));
        // Another program with the number of one that has ended.
        _running[2] = Now.UtcDateTime.AddSeconds(1);
        Assert.True(Covers(watch, 2, Remover, 99, Now.AddSeconds(1)));
        _running[2] = Now.UtcDateTime.AddSeconds(5);
        _running[3] = Now.UtcDateTime.AddSeconds(6);
        Assert.False(Covers(watch, 3, @"C:\x\child.exe", 2, Now.AddSeconds(7)));
    }

    [Fact]
    public void ItEndsWithTheUninstaller()
    {
        var watch = new UninstallWatch();
        _running[1] = Now.UtcDateTime.AddSeconds(1);
        watch.Begin("Old", Remover, Now, Now.UtcDateTime);
        Assert.True(Covers(watch, 1, Remover, 99, Now.AddSeconds(1)));
        watch.Finish(); // Gone from the list, with its last page still open.
        Assert.True(Covers(watch, 1, Remover, 99, Now.AddSeconds(5)));
        _running.Clear();
        _running[2] = Now.UtcDateTime.AddMinutes(3);
        Assert.False(Covers(watch, 2, Remover, 99, Now.AddMinutes(3)));

        // Never started, or running for too long.
        watch.Begin("Old", Remover, Now, Now.UtcDateTime);
        _running[2] = Now.UtcDateTime.AddMinutes(3);
        Assert.False(Covers(watch, 2, Remover, 99, Now.AddMinutes(3)));
        watch.Begin("Old", Remover, Now, Now.UtcDateTime);
        _running[2] = Now.UtcDateTime.AddSeconds(1);
        Assert.True(Covers(watch, 2, Remover, 99, Now.AddSeconds(1)));
        Assert.False(Covers(watch, 2, Remover, 99, Now + UninstallWatch.Longest + TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void WindowsInstallerCanTakeItsTime()
    {
        var watch = new UninstallWatch();
        watch.Begin("Old", @"C:\Windows\System32\msiexec.exe", Now, Now.UtcDateTime);
        _running[5] = Now.UtcDateTime.AddSeconds(1);
        watch.NoteStarted(5, _running[5], Now.AddSeconds(1));
        _running[6] = Now.UtcDateTime.AddMinutes(4);
        Assert.True(Covers(watch, 6, @"C:\Users\Sam\AppData\Local\Temp\action.exe", 5, Now.AddMinutes(4)));
    }

    [Fact]
    public void OnceItHasStartedAnotherCopyIsNotPartOfIt()
    {
        var watch = new UninstallWatch();
        watch.Begin("Old", Remover, Now, Now.UtcDateTime);
        _running[1] = Now.UtcDateTime.AddSeconds(1);
        watch.NoteStarted(1, _running[1], Now.AddSeconds(1));
        _running[2] = Now.UtcDateTime.AddSeconds(3);
        Assert.False(Covers(watch, 2, Remover, 99, Now.AddSeconds(3)));
        Assert.True(Covers(watch, 1, Remover, 99, Now.AddSeconds(3), onNoList: false));
        Assert.True(Covers(watch, 2, Remover, 1, Now.AddSeconds(3), onNoList: false)); // Unless it started that itself.
        // Saying so again changes nothing.
        _running[3] = Now.UtcDateTime.AddSeconds(4);
        watch.NoteStarted(3, _running[3], Now.AddSeconds(4));
        Assert.False(Covers(watch, 3, Remover, 99, Now.AddSeconds(4)));
    }

    [Theory]
    [InlineData(-10)]
    [InlineData(10)]
    public void AWrongClockChangesNothing(int minutes)
    {
        var watch = new UninstallWatch();
        var clock = Now.UtcDateTime.AddMinutes(minutes);
        watch.Begin("Old", Remover, Now, clock);
        _running[1] = clock.AddSeconds(1);
        Assert.True(Covers(watch, 1, Remover, 99, Now.AddSeconds(1)));
        watch.NoteStarted(1, _running[1], Now.AddSeconds(1));
        Assert.True(Covers(watch, 1, Remover, 99, Now.AddSeconds(2)));
    }

    [Fact]
    public void WindowsQuestionCanBeLeftOpen()
    {
        var watch = new UninstallWatch();
        watch.Begin("Old", Remover, Now, Now.UtcDateTime);
        _running[9] = Now.UtcDateTime.AddMinutes(3);
        Assert.False(Covers(watch, 9, @"C:\x\y.exe", 99, Now.AddMinutes(3)));
        _running[1] = Now.UtcDateTime.AddMinutes(6);
        watch.NoteStarted(1, _running[1], Now.AddMinutes(6));
        Assert.True(Covers(watch, 1, Remover, 99, Now.AddMinutes(6)));
        Assert.True(watch.On);
        watch.End();
        Assert.False(watch.On);
    }

    [Fact]
    public void OnlyWhoBeganItCanSayMore()
    {
        var watch = new UninstallWatch();
        Assert.False(watch.Is(null));
        var id = watch.Begin("Old", null, Now, Now.UtcDateTime);
        Assert.True(watch.Is(id) && !watch.Is("x") && !watch.Is(null));
        watch.Finish();
        Assert.False(watch.Is(id));
    }
}
