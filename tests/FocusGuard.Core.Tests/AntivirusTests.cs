using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class AntivirusTests
{
    private static readonly SystemFolders Folders = new(@"C:\Windows", @"C:\Program Files\FocusGuard");
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 15, 0, 0, TimeSpan.Zero);
    private static readonly HashSet<string> None = new();
    private static HashSet<string> Ids(params string[] ids) => ids.ToHashSet();

    [Theory]
    [InlineData(@"C:\Program Files\ESET\ESET Security\ekrn.exe", "O=\"ESET, spol. s r.o.\"", "eset")]
    [InlineData(@"C:\Program Files\Avast Software\Avast\AvastSvc.exe", "O=Avast Software s.r.o.", "avast")]
    [InlineData(@"C:\Program Files\Avast Software\Avast\AvastSvc.exe", "O=Gen Digital Inc.", "avast")]
    [InlineData(@"C:\Program Files\AVG\Antivirus\AVGSvc.exe", "O=Gen Digital Inc.", "avg")]
    [InlineData(@"C:\Program Files\Norton\Suite\NortonSvc.exe", "O=Gen Digital Inc.", "norton")]
    [InlineData(@"C:\Program Files (x86)\Kaspersky Lab\Kaspersky 21.21\avp.exe", "O=Kaspersky Lab JSC", "kaspersky")]
    [InlineData(@"C:\Program Files\McAfee\x\y.exe", "O=\"McAfee, LLC\"", "mcafee")]
    // Extras, some of which stay when the antivirus is removed.
    [InlineData(@"C:\Program Files\AVAST Software\Browser\Application\1\elevation_service.exe", "O=Avast Software s.r.o.", null)]
    [InlineData(@"C:\Program Files\McAfee\WebAdvisor\ServiceHost.exe", "O=\"McAfee, LLC\"", null)]
    [InlineData(@"C:\Program Files\Bitdefender Agent\ProductAgentService.exe", "O=Bitdefender SRL", null)]
    // Not from the maker, or not where programs are installed.
    [InlineData(@"C:\Program Files\ESET\game.exe", "O=Kid Games", null)]
    [InlineData(@"C:\Users\sam\ESET\ekrn.exe", "O=\"ESET, spol. s r.o.\"", null)]
    public void FindsAntivirusByItsFolderAndSigner(string path, string signer, string? id)
    {
        var (found, unsure) = Antivirus.Look(new[] { path }, Folders, _ => signer);
        Assert.Equal(id is null ? None : Ids(id), found);
        Assert.Empty(unsure);
    }

    [Fact]
    public void AsksTheParentOnceWhenItCantTellForAnHour()
    {
        var (found, unsure) = Antivirus.Look(new[] { @"C:\Program Files\ESET\ESET Security\ekrn.exe" }, Folders, _ => null);
        Assert.Empty(found);
        Assert.Equal(Ids("eset"), unsure);
        var here = new List<FoundAntivirus> { new("eset") };
        var said = new List<AntivirusNews>();
        for (var look = 1; look <= 20; look++)
        {
            (here, var news) = Antivirus.Compare(here, found, unsure, Now.AddMinutes(10 * look));
            said.AddRange(news);
            Assert.True(Assert.Single(here).Confirmed);
        }
        Assert.Equal(new AntivirusNews("eset", AntivirusChange.CantTell, Now.AddMinutes(10 * Antivirus.UnsureLooks)), Assert.Single(said));
        Assert.Contains("can’t tell whether ESET", Antivirus.Entry(said[0]).Detail);

        // Found again, the count starts afresh. Really gone is still said.
        Assert.Equal(new FoundAntivirus("eset"), Assert.Single(Antivirus.Compare(here, Ids("eset"), None, Now).Now));
        (here, _) = Antivirus.Compare(here, None, None, Now);
        Assert.Equal(AntivirusChange.Gone, Assert.Single(Antivirus.Compare(here, None, None, Now).News).Change);
    }

    [Fact]
    public void OneTheFirstLookCouldntTellAboutIsNoNewsWhenFound()
    {
        var (here, news) = Antivirus.Compare(null, None, Ids("eset"), Now);
        Assert.Empty(news);
        Assert.False(Assert.Single(here).Confirmed);
        for (var look = 0; look < 10; look++)
        {
            (here, news) = Antivirus.Compare(here, None, Ids("eset"), Now);
            Assert.Empty(news);
        }
        (here, news) = Antivirus.Compare(here, Ids("eset"), None, Now);
        Assert.Empty(news);
        Assert.Equal(new FoundAntivirus("eset"), Assert.Single(here));
    }

    [Fact]
    public void OneThatCameLaterIsNewsAlsoWhenALookCouldntTellFirst()
    {
        var (here, none) = Antivirus.Compare(new List<FoundAntivirus>(), None, Ids("avast"), Now);
        Assert.Empty(none);
        Assert.Equal(AntivirusChange.New, Assert.Single(Antivirus.Compare(here, Ids("avast"), None, Now).News).Change);
    }

    [Fact]
    public void TheFirstLookMakesNoNews()
    {
        var (now, news) = Antivirus.Compare(null, Ids("eset"), None, Now);
        Assert.Equal("eset", Assert.Single(now).Id);
        Assert.Empty(news);
    }

    [Fact]
    public void GoneOnlyAfterTwoLooks()
    {
        var (once, quiet) = Antivirus.Compare(new[] { new FoundAntivirus("eset") }, None, None, Now);
        Assert.Empty(quiet);
        // An update had taken it away for a moment.
        var (back, none) = Antivirus.Compare(once, Ids("eset"), None, Now);
        Assert.Empty(none);
        Assert.False(Assert.Single(back).Missed);

        var (twice, news) = Antivirus.Compare(once, None, None, Now);
        Assert.Empty(twice);
        Assert.Equal(new AntivirusNews("eset", AntivirusChange.Gone, Now), Assert.Single(news));
        Assert.Equal("ESET is no longer on this PC", Antivirus.NewsTitle(news[0]));
        Assert.Equal(ActivityType.Alert, Antivirus.Entry(news[0]).Kind);
    }

    [Fact]
    public void ANewOneIsNewsAlsoOnAPcThatHadNone()
    {
        var (now, news) = Antivirus.Compare(new List<FoundAntivirus>(), Ids("avast"), None, Now);
        Assert.Equal("avast", Assert.Single(now).Id);
        Assert.Equal(AntivirusChange.New, Assert.Single(news).Change);
    }

    [Fact]
    public void OnlyTheLastNewsOfEachIsKept()
    {
        var gone = new AntivirusNews("eset", AntivirusChange.Gone, Now);
        var back = new AntivirusNews("eset", AntivirusChange.New, Now.AddDays(1));
        var other = new AntivirusNews("avast", AntivirusChange.New, Now);
        Assert.Equal(new[] { other, back }, Antivirus.Add(new[] { gone, other }, new[] { back }));
    }

    [Fact]
    public void TheCardIsAboutTheOneStillToDo()
    {
        Assert.Null(Antivirus.ForCard(new(new(), new(), new())));
        var two = new AntivirusInfo(new() { "eset", "malwarebytes" }, new() { "eset" }, new());
        Assert.Equal("malwarebytes", Antivirus.ForCard(two)!.Id);
        Assert.Equal("Antivirus: ESET and Malwarebytes", Antivirus.CardTitle(two));
        Assert.Equal("eset", Antivirus.ForCard(two with { WithPassword = new() { "eset", "malwarebytes" } })!.Id);
        var mcafee = Antivirus.Find("mcafee")!;
        Assert.Null(Antivirus.CardText(mcafee, false).Todo);
        Assert.NotNull(Antivirus.CardText(Antivirus.Find("eset")!, false).Todo);
        Assert.Null(Antivirus.CardText(Antivirus.Find("eset")!, true).Todo);
    }

    [Fact]
    public void WhatMayBeStoppingFocusGuardIsNamedWhenKnown()
    {
        Assert.Equal("Security software", Antivirus.MayBlock(Array.Empty<string>()));
        Assert.Equal("ESET", Antivirus.MayBlock(new[] { "eset" }));
        Assert.Equal("ESET or Malwarebytes", Antivirus.MayBlock(new[] { "eset", "malwarebytes" }));
    }

    [Fact]
    public void EveryCompanyIsAlsoLeftOpen() =>
        Assert.All(Antivirus.Products.SelectMany(p => p.Companies), c => Assert.Contains(c, KnownPrograms.BuiltIn.Security));
}
