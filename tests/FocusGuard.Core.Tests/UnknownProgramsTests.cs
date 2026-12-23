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
    public void OnlyFiveThingsAreSentAndNoPath()
    {
        Assert.Equal(new UnknownProgram("Thing", "Widget Ltd", "1.2.3.4", "AppData", Hash.ToLowerInvariant()), From());
        Assert.Equal(5, typeof(UnknownProgram).GetProperties().Count(p => p.Name != "EqualityContract"));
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
}
