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
        for (var i = 0; i < 12; i++) Assert.True(sent.Add(UnknownPrograms.Key(UnknownPrograms.Next(items, sent, new Random(1), now)!)));
        Assert.Null(UnknownPrograms.Next(items, sent, new Random(1), now));
    }

    [Fact]
    public void AProgramFoundLaterWaitsItsOwnDay()
    {
        var now = DateTimeOffset.Now;
        var item = new FoundItem { Send = From(), ListedAt = now };
        Assert.Null(UnknownPrograms.Next(new[] { item }, new HashSet<string>(), new Random(1), now.AddHours(23)));
        Assert.NotNull(UnknownPrograms.Next(new[] { item }, new HashSet<string>(), new Random(1), now.AddHours(25)));
        Assert.Null(UnknownPrograms.Next(new[] { item with { ListedAt = null } }, new HashSet<string>(), new Random(1), now));
    }
}
