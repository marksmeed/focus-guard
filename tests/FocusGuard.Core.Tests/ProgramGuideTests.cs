using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class ProgramGuideTests
{
    private static readonly SystemFolders Folders = new(@"C:\Windows", @"C:\Program Files\FocusGuard");
    private static readonly CategoryList Categories = AppCategories.BuiltIn;
    private static string Signed(string company) => $"CN=\"{company}\", O=\"{company}\", C=US";

    private static Explained Explain(string path, string? name, string? company, string details = "", string? package = null, string? store = "", bool? browser = false, bool helper = false, bool security = false) =>
        ProgramGuide.Explain(new(path, name, new ProgramFacts(company is null ? null : Signed(company), details, browser), package, store, helper, security), Categories, Folders);

    [Fact]
    public void EveryEntryIsSoundAndHasASource()
    {
        Assert.NotEmpty(KnownPrograms.BuiltIn.Guide);
        Assert.All(KnownPrograms.BuiltIn.Guide, e => Assert.True(e.IsSound(), e.Name));
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(Repo(), "src", "FocusGuard.Core", "known-programs.json")));
        Assert.All(json.RootElement.GetProperty("guide").EnumerateArray(), e => Assert.StartsWith("https://", e.GetProperty("source").GetString()));
        var games = AppGroups.Ensure(DefaultConfig.Create()).Groups.Select(g => g.Id).ToList();
        Assert.All(KnownPrograms.BuiltIn.Guide.Where(e => e.Group is not null), e => Assert.Contains(e.Group!, games));
    }

    private static string Repo()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(folder!.FullName, "src", "FocusGuard.Core"))) folder = folder.Parent;
        return folder.FullName;
    }

    [Theory]
    [InlineData(@"C:\Program Files\Dolby\Dolby DAX3\DolbyDAX2API.exe", "Dolby Laboratories, Inc.", "Dolby DAX API", "Dolby Atmos")]
    [InlineData(@"C:\Program Files\HP\Sure Click\servers\BrService.exe", "Bromium, Inc.", "HP Sure Click", "HP Wolf Security")]
    [InlineData(@"C:\Program Files\ASUS\ARMOURY CRATE Lite Service\ArmouryCrate.exe", "ASUSTeK COMPUTER INC.", "ARMOURY CRATE", "Armoury Crate")]
    public void KnownProgramsAreExplained(string path, string company, string details, string name)
    {
        var known = Explain(path, null, company, details);
        Assert.Equal((name, Advice.LeaveOpen, true), (known.Name, known.Advice, known.Known));
    }

    [Theory]
    [InlineData(@"C:\Program Files (x86)\HP\HP Support Framework\Resources\BingPopup\BingPopup.exe", "HP Inc.", Advice.Block)]
    [InlineData(@"C:\Program Files\HP\HP Support Framework\Resources\BingPopup\BingPopup.exe", "HP Inc.", Advice.Block)]
    [InlineData(@"C:\Program Files (x86)\HP\HP Support Framework\Resources\BingPopup\BingPopup.exe", "Somebody Else Ltd", Advice.YouChoose)]
    [InlineData(@"C:\Program Files (x86)\HP\HP Support Framework\HPSF.exe", "HP Inc.", Advice.LeaveOpen)]
    public void HpsAdvertsAreSuggestedBlockedAndItsSupportAppIsNot(string path, string company, Advice advice) =>
        Assert.Equal(advice, Explain(path, null, company, "HP Support Assistant").Advice);

    [Theory]
    [InlineData(null)]
    [InlineData("Somebody Else Ltd")]
    public void ANameAloneIsNotEnough(string? company)
    {
        var fake = Explain(@"C:\Users\Sam\Downloads\DolbyDAX2API.exe", "Dolby Atmos", company, "Dolby DAX API");
        Assert.Equal((Advice.YouChoose, false, ProgramGuide.UnknownText), (fake.Advice, fake.Known, fake.What));
    }

    [Fact]
    public void AStorePackageCountsOnlyWhenWindowsSaysSo()
    {
        const string path = @"C:\Program Files\WindowsApps\Microsoft.WindowsMaps_1.0_x64__8wekyb3d8bbwe\Maps.exe";
        Assert.Equal(Advice.LeaveOpen, Explain(path, "Maps", null, package: "Microsoft.WindowsMaps_1.0_x64__8wekyb3d8bbwe").Advice);
        Assert.False(Explain(path, "Maps", null).Known);
    }

    [Theory]
    [InlineData(@"C:\Program Files\Opera\opera.exe", "Opera")]
    [InlineData(@"C:\Program Files\Example\NordVPN.exe", "NordVPN")]
    [InlineData(@"C:\Program Files\Example\HD-Player.exe", "BlueStacks App Player")]
    [InlineData(@"C:\Program Files\Example\AnyDesk.exe", "AnyDesk")]
    [InlineData(@"C:\Program Files\Python312\python.exe", "Python")]
    public void NothingThatCanRunOrShowAnythingIsSuggestedOpen(string path, string name)
    {
        var said = Explain(path, name, "Example Ltd", name);
        Assert.Equal((Advice.YouChoose, true), (said.Advice, said.Known));
    }

    [Fact]
    public void AnotherProgramByTheSameCompanyDoesNotGetItsDescription()
    {
        var game = Explain(@"C:\Program Files\NVIDIA Corporation\GeForceNOW\GeForceNOW.exe", "GeForce NOW", "NVIDIA Corporation", "NVIDIA GeForce NOW");
        Assert.NotEqual(Advice.LeaveOpen, game.Advice);
        Assert.Equal("GeForce NOW", game.Name);
        Assert.DoesNotContain("graphics", game.What);
    }

    [Fact]
    public void AMistakeInTheListCannotSuggestLeavingABrowserOpen()
    {
        Assert.Equal(Advice.YouChoose, Explain(@"C:\Program Files\Dolby\thing.exe", "Dolby thing", "Dolby Laboratories, Inc.", "Dolby", browser: true).Advice);
        Assert.Equal(Advice.YouChoose, Explain(@"C:\Program Files\Dolby\thing.exe", "Dolby thing", "Dolby Laboratories, Inc.", "Dolby", browser: null).Advice);
    }

    [Fact]
    public void GamesAreSuggestedForTheGamesTimes()
    {
        var game = Explain(@"C:\Program Files (x86)\Steam\steamapps\common\Example\game.exe", "Example", null);
        Assert.Equal((Advice.SetTimes, "games"), (game.Advice, game.GroupId));
    }

    [Fact]
    public void AntivirusAndHardwareHelpersNeedNoDecision()
    {
        Assert.True(Explain(@"C:\Program Files\ESET\egui.exe", "ESET", "ESET, spol. s r.o.", security: true).AlwaysOpen);
        Assert.True(Explain(@"C:\Program Files\Realtek\Audio\RtkUWP.exe", "Realtek", "Realtek Semiconductor Corp", helper: true).AlwaysOpen);
    }

    [Fact]
    public void AcceptingALeaveOpenTiesItToTheCompany()
    {
        const string path = @"C:\Program Files\Example\example.exe";
        var config = ProgramGuide.Accept(DefaultConfig.Create(), new[] { new FoundChoice(path, Group.Always), new FoundChoice(@"C:\Games\game.exe", Group.Blocked) },
            _ => "Example", _ => Signed("Example Ltd"), AppCategories.BuiltIn);
        var open = config.Rules.Single(r => r.ExeNames.Contains("example.exe"));
        Assert.Equal(Group.Always, open.Group);
        Assert.Equal(new[] { "O=Example Ltd" }, open.SignedBy);
        Assert.Empty(config.Rules.Single(r => r.ExeNames.Contains("game.exe")).SignedBy);
    }

    [Fact]
    public void FeedbackCanBeSentAsAReportAndHasNoFolder()
    {
        var text = ProgramGuide.Feedback(new FoundItem { Path = @"C:\Users\Sam\x.exe", Name = "Example", What = "A thing.", Advice = Advice.Block }, "0.7.8", "Windows 11");
        Assert.StartsWith("FocusCollie 0.7.8, ", text);
        Assert.DoesNotContain("Sam", text);
    }
}
