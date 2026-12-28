using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class PcMakerTests
{
    private static string Signed(string company) => $"CN=\"{company}\", O=\"{company}\", C=US";

    [Theory]
    [InlineData("HP", "HP Inc.", "HP")]
    [InlineData("Hewlett-Packard", "HP Inc.", "HP")]
    [InlineData("HP", "Bromium UK Limited", "HP")]
    [InlineData("Dell Inc.", "Dell Technologies Inc.", "Dell")]
    [InlineData("Alienware", "Dell Inc", "Dell")]
    [InlineData("LENOVO", "Lenovo", "Lenovo")]
    [InlineData("ASUSTeK COMPUTER INC.", "ASUSTeK COMPUTER INC.", "ASUS")]
    [InlineData("Acer", "Acer Incorporated", "Acer")]
    [InlineData("Dell Inc.", "HP Inc.", null)]              // An HP printer's software on a Dell.
    [InlineData("HP", "HP Inc. Fans Ltd", null)]
    [InlineData("HPX Computers", "HP Inc.", null)]
    [InlineData("System manufacturer", "ASUSTeK COMPUTER INC.", null)]
    [InlineData("", "HP Inc.", null)]
    [InlineData(null, "HP Inc.", null)]
    public void TheMakerOfThePcMustHaveSignedIt(string? manufacturer, string company, string? maker) =>
        Assert.Equal(maker, PcMaker.Of(manufacturer, Signed(company)));

    [Fact]
    public void AnUnsignedProgramIsNeverTheMakers() => Assert.Null(PcMaker.Of("HP", null));

    [Fact]
    public void OnlyOneThatStaysOpenAnywayGetsTheAdviceToLeaveIt()
    {
        var item = new FoundItem { PcMaker = "HP", What = ProgramGuide.UnknownText };
        Assert.Equal("From HP, the maker of this PC. It may have come with the PC.", PcMaker.Line(item, false));
        Assert.Equal("From HP, the maker of this PC. It may have come with the PC. If you’re not sure, leave it open.", PcMaker.Line(item with { StaysOpen = true }, false));
        Assert.DoesNotContain("leave it open", PcMaker.Line(item with { StaysOpen = true, Decided = true }, false));
        Assert.Equal("From HP, the maker of this PC", PcMaker.Short(item with { Known = true, What = ProgramGuide.NotFoundOutText }));
        Assert.DoesNotContain("leave it open", PcMaker.Line(item with { StaysOpen = true }, closed: true)); // Blocking is on, so it is closed.
        // One that is explained keeps its own words.
        var known = item with { Known = true, What = "Finds and fixes problems on an HP PC." };
        Assert.Null(PcMaker.Short(known));
        Assert.Equal("From HP, the maker of this PC.", PcMaker.Line(known, false));
        Assert.Null(PcMaker.Line(item with { PcMaker = null }, false));
    }
}
