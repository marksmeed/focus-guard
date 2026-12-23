using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class UnknownProgramsTests
{
    private static readonly SystemFolders Folders = new(@"C:\Windows", @"C:\Program Files\FocusGuard");
    private static readonly string[] People = { "Sam", "Sam Example", "SAMS-LAPTOP" };
    private static readonly string Hash = new('A', 64);
    private const string Signed = "CN=Widget Ltd, O=Widget Ltd, C=GB";

    private static UnknownProgram? From(string path = @"C:\Users\Sam\AppData\Local\Thing\thing.exe", string? name = "Thing", string? publisher = Signed, string? version = "1.2.3.4", string? hash = null) =>
        UnknownPrograms.From(path, name, publisher, version, hash ?? Hash, Folders, People);

    [Fact]
    public void OnlyTheseThingsAreSentAndNoPath()
    {
        Assert.Equal(new UnknownProgram("Thing", "Widget Ltd", "1.2.3.4", "AppData", Hash.ToLowerInvariant()), From());
        var sent = System.Text.Json.JsonSerializer.SerializeToElement(From(), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        // The website refuses anything else (server/api/programs.php).
        Assert.Equal(new[] { "company", "folder", "folders", "name", "opener", "original", "product", "sha256", "version" }, sent.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ProgramsNobodySignedAreNeverSent() => Assert.Null(From(publisher: null));

    [Theory]
    [InlineData("Sam's thing")]
    [InlineData("made by SAM")]
    [InlineData("sams-laptop tool")]
    [InlineData("Example Family Accounts")] // One word of the account's name.
    [InlineData("Mail me@example.com")]
    [InlineData(@"C:\Users\Someone\thing")]
    public void NamesThatSayWhoseItIsAreNeverSent(string name) => Assert.Null(From(name: name));

    [Fact]
    public void ACompanyOrFileWithAPersonsNameIsNeverSent()
    {
        Assert.Null(From(publisher: "CN=Sam Example, O=Sam Example, C=GB"));
        Assert.Null(From(path: @"C:\Games\sam-tool.exe"));
    }

    [Fact]
    public void WindowsOwnWordInAPcsNameIsNotPersonal()
    {
        Assert.False(UnknownPrograms.IsPersonal("Creative Cloud Desktop", new[] { "DESKTOP-4F7K2Q1" }));
        Assert.True(UnknownPrograms.IsPersonal("Tool on desktop-4f7k2q1", new[] { "DESKTOP-4F7K2Q1" }));
    }

    [Fact]
    public void AWordThatOnlyContainsANameIsFine() => Assert.NotNull(From(name: "Samsung Magician"));

    [Theory]
    [InlineData("1.2.3 built by Sam on 3 May", "1.2.3")]
    [InlineData("1, 2, 3, 4", "1.2.3.4")]
    [InlineData("Sam's build", "")]
    [InlineData(null, "")]
    public void VersionsKeepOnlyTheirNumbers(string? version, string sent) => Assert.Equal(sent, From(version: version)!.Version);

    [Theory]
    [InlineData(@"C:\Program Files (x86)\Example\a.exe", "Program Files")]
    [InlineData(@"C:\Program Files\WindowsApps\Example_1\a.exe", "Microsoft Store")]
    [InlineData(@"C:\ProgramData\Example\a.exe", "ProgramData")]
    [InlineData(@"D:\Sam\secret\a.exe", "Another folder")]
    public void FoldersAreOnlyAKind(string path, string kind) => Assert.Equal(kind, UnknownPrograms.FolderKind(path, Folders));

    private static readonly DateTimeOffset Listed = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);

    private static NameStatus Stage(Func<FoundItem, FoundItem> change, bool? sending = true, DateTimeOffset? from = null, bool soon = false) =>
        UnknownPrograms.StageOf(change(new FoundItem { Send = From(), ListedAt = Listed }), sending, from ?? Listed, soon);

    [Fact]
    public void OnlyNamesPromisedADayCanBeSentSooner()
    {
        var item = new FoundItem { Send = From(), ListedAt = Listed };
        var items = new[] { item, item with { Sent = true }, item with { LeftOut = true }, item with { Known = true }, item with { ListedAt = Listed.AddDays(-2) } };
        int Count(bool? sending, bool soon) => UnknownPrograms.WaitingADay(items, sending, Listed.AddDays(-9), soon, Listed.AddHours(1));
        Assert.Equal((1, 0, 0, 0), (Count(true, false), Count(true, true), Count(false, false), Count(null, false)));
    }

    [Fact]
    public void ANameSaysWhereItHasGotTo()
    {
        Assert.Equal(new NameStatus(NameStage.Due, Listed.AddDays(1)), Stage(i => i));
        Assert.Equal(new NameStatus(NameStage.Due, Listed.AddDays(3)), Stage(i => i, from: Listed.AddDays(3)));
        Assert.Equal(NameStage.Waiting, Stage(i => i with { Sent = true }).Stage);
        Assert.Equal(NameStage.Waiting, Stage(i => i with { Sent = true }, sending: false).Stage);
        Assert.Equal(NameStage.Answered, Stage(i => i with { Send = null, Known = true, Answered = true }).Stage);
        var notFound = Stage(i => i with { Send = null, Known = true, Answered = true, What = ProgramGuide.NotFoundOutText });
        Assert.Equal(NameStage.NotFound, notFound.Stage);
        Assert.False(notFound.CanWait); // It isn't waiting for anything: the parent can choose.
    }

    [Fact]
    public void ANameThatIsNotSentSaysWhy()
    {
        Assert.Equal(NameStage.Off, Stage(i => i, sending: false).Stage);
        Assert.Equal(NameStage.Off, Stage(i => i, sending: null).Stage);
        Assert.Equal(NameStage.LeftOut, Stage(i => i with { LeftOut = true }).Stage);
        Assert.Equal(NameStage.Private, Stage(i => i with { Send = null }).Stage);
        Assert.Equal(NameStage.None, Stage(i => i with { Send = null, StillLooking = true }).Stage);
        Assert.Equal(NameStage.None, Stage(i => i with { Send = null, Known = true }).Stage);
    }

    [Fact]
    public void AProgramThatIsKnownByNowIsRememberedByTheSameKey() =>
        Assert.Equal(UnknownPrograms.Key(From()!), UnknownPrograms.KeyOf(@"C:\Other\thing.exe", "Thing", Signed));

    [Fact]
    public void OnlyAppsWithSomethingToSortCountAsNew()
    {
        Assert.True(new SeenApp().IsUnsorted);
        Assert.False(new SeenApp { KeptOpen = true }.IsUnsorted);
        Assert.False(new SeenApp { RuleId = "a" }.IsUnsorted);
        Assert.True(new SeenApp { RuleId = "a", Unchecked = true }.IsUnsorted);
    }

    [Fact]
    public void TheyAreSentOneAtATimeAndEachOnlyOnce()
    {
        var now = DateTimeOffset.Now;
        var listed = now.AddDays(-2);
        var items = Enumerable.Range(0, 12).Select(i => new FoundItem { Send = From(name: $"Thing {i}"), ListedAt = listed }).ToList();
        items.Add(new FoundItem { Send = From(name: "Removed"), ListedAt = listed, LeftOut = true });
        items.Add(new FoundItem { Send = From(name: "Known"), ListedAt = listed, Known = true });
        items.Add(new FoundItem { ListedAt = listed });
        var sent = new HashSet<string>();
        for (var i = 0; i < 12; i++) Assert.True(sent.Add(UnknownPrograms.Key(UnknownPrograms.Next(items, sent, new Random(1), now, soon: false)!)));
        Assert.Null(UnknownPrograms.Next(items, sent, new Random(1), now, soon: false));
    }

    [Fact]
    public void AProgramFoundLaterWaitsItsOwnDay()
    {
        var now = DateTimeOffset.Now;
        var item = new FoundItem { Send = From(), ListedAt = now };
        Assert.Null(UnknownPrograms.Next(new[] { item }, new HashSet<string>(), new Random(1), now.AddHours(23), soon: false));
        Assert.NotNull(UnknownPrograms.Next(new[] { item }, new HashSet<string>(), new Random(1), now.AddHours(25), soon: false));
        Assert.Null(UnknownPrograms.Next(new[] { item with { ListedAt = null } }, new HashSet<string>(), new Random(1), now, soon: false));
    }

    [Fact]
    public void AfterANewYesNothingWaitsADay()
    {
        Assert.Equal(new NameStatus(NameStage.Due, Listed), Stage(i => i, soon: true));
        Assert.Equal(new NameStatus(NameStage.Due, Listed.AddMinutes(5)), Stage(i => i, from: Listed.AddMinutes(5), soon: true));
        var item = new FoundItem { Send = From(), ListedAt = Listed };
        Assert.NotNull(UnknownPrograms.Next(new[] { item }, new HashSet<string>(), new Random(1), Listed, soon: true));
        Assert.Null(UnknownPrograms.Next(new[] { item with { LeftOut = true } }, new HashSet<string>(), new Random(1), Listed, soon: true));
        Assert.False(new LimiterConfig { SendUnknown = true }.SendSoon); // A yes from an older version.
    }

    [Fact]
    public void ProgramsThatAreClosedGoFirst()
    {
        var items = Enumerable.Range(0, 20).Select(i => new FoundItem { Send = From(name: $"Thing {i}"), ListedAt = Listed, WouldClose = i == 13 }).ToList();
        Assert.All(Enumerable.Range(0, 10), seed => Assert.Equal("Thing 13", UnknownPrograms.Next(items, new HashSet<string>(), new Random(seed), Listed, soon: true)!.Name));
    }

    private static readonly SystemFolders Places = new(@"C:\Windows", @"C:\Program Files\FocusGuard", @"C:\Program Files", @"C:\ProgramData", @"C:\Program Files (x86)");

    [Theory]
    [InlineData(@"C:\ProgramData\HP\Telemetry\collectors\hp-telemetry-application-info-collector_ver_5.5.62420\hp-data-retriever.exe", "HP / Telemetry / collectors / hp-telemetry-application-info-collector")]
    [InlineData(@"C:\Program Files (x86)\Common Files\Thing\Two\Three\Four\Five\a.exe", "Thing / Two / Three / Four")]
    [InlineData(@"C:\ProgramData\Thing\S-1-5-21-1111111111-2222222222-3333333333-1001\{12345678-ABCD-abcd-1234-1234567890ab}\a.exe", "Thing")]
    [InlineData(@"C:\Program Files\Thing\1.2.3\cache 20261223 9f8e7d6c5b4a\a.exe", "Thing")]
    [InlineData(@"C:\Program Files\Thing\Client (3f9a8b7c6d5e)\a.exe", "Thing / Client")]
    [InlineData(@"C:\Program Files\Thing\Thing Studio 2026\a.exe", "Thing / Thing Studio 2026")]
    [InlineData(@"C:\Program Files\Thing\Customer 120265\a.exe", "Thing")]
    [InlineData(@"C:\Program Files\Thing\Customer 48213\Net\a.exe", "Thing")]
    [InlineData(@"C:\Program Files\Emma maths tutor\a.exe", "")] // Not the maker's, so somebody may have typed it.
    [InlineData(@"C:\Program Files\Emma Thing\a.exe", "")]
    [InlineData(@"C:\Program Files\Oakwood Academy\Net\a.exe", "")]
    [InlineData(@"C:\Program Files\Thing\Example2\a.exe", "")] // An account's name inside a word.
    [InlineData(@"C:\Program Files\ThingSuite\a.exe", "ThingSuite")]
    [InlineData(@"C:\Program Files\7-Zip\a.exe", "7-Zip")]
    [InlineData(@"C:\Program Files\Sam\Thing\a.exe", "")] // A person's name.
    [InlineData(@"C:\Program Files\a.exe", "")]
    [InlineData(@"C:\Program Files\WindowsApps\Thing_1.0\a.exe", "")]
    [InlineData(@"C:\Users\Sam\AppData\Local\Thing\a.exe", "")]
    [InlineData(@"D:\Holiday\a.exe", "")]
    public void OnlyTheMakersFolderNamesAreSent(string path, string names) => Assert.Equal(names, UnknownPrograms.FolderNames(path, Places, People, "HP Inc.", "Thing", "Thing Suite Pro", "7-Zip File Manager"));

    [Fact]
    public void LongFolderNamesAreLeftOffTheEnd()
    {
        var names = UnknownPrograms.FolderNames($@"C:\Program Files\{new string('a', 90)}\{new string('b', 90)}\{new string('c', 90)}\x.exe", Places, People, new string('a', 90));
        Assert.Equal($"{new string('a', 90)} / {new string('b', 90)}", names);
    }

    private static UnknownProgram More(string? product = "Thing Suite", string? original = "thinghelp.exe", string? opener = "Thing Service") =>
        UnknownPrograms.From(@"C:\Program Files\Widget\thing.exe", "Thing", Signed, "1", Hash, Places, People, new MoreFacts(product, original, opener))!;

    [Fact]
    public void AFactThatMayNameSomeoneIsLeftOutByItself()
    {
        Assert.Equal(("Thing Suite", "thinghelp.exe", "Widget", "Thing Service"), (More().Product, More().Original, More().Folders, More().Opener));
        var some = More(product: "Sam's suite", original: @"C:\work\thing.exe", opener: "me@example.com");
        Assert.Equal(("", "", "Widget", ""), (some.Product, some.Original, some.Folders, some.Opener));
        Assert.Equal("", More(product: "THING").Product); // Says nothing the name doesn't.
    }

    [Fact]
    public void OneNobodyCouldExplainIsSentOnceMoreWithTheRest()
    {
        var item = new FoundItem { Send = More(), Known = true, What = ProgramGuide.NotFoundOutText, Answered = true, Sent = true, ListedAt = Listed };
        var sent = new HashSet<string> { UnknownPrograms.Key(More()) };
        UnknownProgram? Next(FoundItem i) => UnknownPrograms.Next(new[] { i }, sent, new Random(1), Listed, soon: true);
        Assert.Null(Next(item));
        Assert.Null(Next(item with { Again = true, LeftOut = true }));
        Assert.Equal(More(), Next(item with { Again = true }));
        Assert.Equal(NameStage.NotFound, UnknownPrograms.StageOf(item with { Again = true }, true, Listed, true).Stage); // Learning doesn't wait for it.
        sent.UnionWith(UnknownPrograms.KeysOf(More()));
        Assert.Null(Next(item with { Again = true }));
    }

    [Fact]
    public void WhatOpensItIsOnlyToldForCompaniesOnTheList()
    {
        string? Name(string path, string signer, string name) =>
            UnknownPrograms.OpenerName(new ProgramToExplain(path, name, new ProgramFacts($"CN={signer}, O={signer}, C=US", name, false)), name, AppCategories.BuiltIn, Places);
        Assert.Equal("Adobe Desktop Service", Name(@"C:\Program Files (x86)\Adobe\Adobe Desktop Common\ADS\Adobe Desktop Service.exe", "Adobe Inc.", "Adobe Desktop Service"));
        Assert.Equal("HP One Agent Service", Name(@"C:\Program Files\HP\HP One Agent\agent.exe", "HP Inc.", "HP One Agent Service"));
        Assert.Null(Name(@"C:\Program Files\Widget\a.exe", "Widget Ltd", "Widget"));
        Assert.Null(Name(@"C:\Windows\explorer.exe", "Microsoft Corporation", "Windows Explorer"));
        Assert.Null(Name(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", "Microsoft Corporation", "Microsoft Edge"));
        string? Store(string? answer) => UnknownPrograms.OpenerName(new ProgramToExplain(@"C:\Program Files\WindowsApps\Some_1.0.0.0_x64__8wekyb3d8bbwe\some.exe", "Some App",
            new ProgramFacts("CN=Microsoft Corporation, O=Microsoft Corporation, C=US", "", false), StoreCategory: answer), "Some App", AppCategories.BuiltIn, Places);
        Assert.Equal(new[] { null, null, null, "Some App" }, new[] { Store(null), Store(""), Store("Games"), Store("Productivity") });
        Assert.Null(Name(@"C:\Program Files (x86)\Steam\steam.exe", "Valve Corp.", "Steam"));
    }

    [Fact]
    public void TheParentIsToldWhatTheFileSays()
    {
        Assert.Equal("Its file says it’s part of Thing Suite. It’s in the folder Widget. Thing Service opens it.", UnknownPrograms.Clues(More()));
        Assert.Null(UnknownPrograms.Clues(From()));
        Assert.Null(UnknownPrograms.Clues(null));
    }
}
