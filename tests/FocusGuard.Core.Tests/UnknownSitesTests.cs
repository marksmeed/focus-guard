using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class UnknownSitesTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly string[] Family = { "Sam Smithson", "SAMS-LAPTOP" };
    private static readonly SiteLists Lists = new(new Dictionary<string, ulong[]> { ["games"] = new[] { SiteLists.KeyOf("play.net") } });

    private static LimiterConfig Config(Group unlisted = Group.Blocked) =>
        SiteRules.Ensure(AppGroups.Ensure(new LimiterConfig())) with { Enabled = true, WebsitesOn = true, SiteDefaultGroup = unlisted, SendSites = true };
    private static RuleEngine Engine(LimiterConfig config, SiteLists? lists = null) => new(config, new(), TimeZoneInfo.Utc, lists ?? Lists);
    private static SiteAnswers Answers(params (string Site, string Kind)[] sites) => new() { Version = 1, Sites = sites.ToDictionary(s => SiteAnswers.CodeOf(s.Site), s => s.Kind) };

    private static List<string> Sent(params string[] pages)
    {
        var (unknown, names) = (new UnknownSites(), new List<string>());
        foreach (var page in pages) unknown.Saw(page, Engine(Config()));
        while (unknown.Next(Family, Noon) is var (site, _)) { names.Add(site); unknown.NoteSent(site, Noon); }
        return names;
    }

    [Fact]
    public void OnlyTheWebsitesNameIsSentAndOnlyOnce() =>
        Assert.Equal(new[] { "mathsmill.net", "luckyspins.co.uk" }, Sent("www.mathsmill.net/child/sam?q=secret", "mathsmill.net", "shop.mathsmill.net", "luckyspins.co.uk"));

    [Theory]
    [InlineData("bbc.co.uk")] // On FocusGuard's own list.
    [InlineData("play.net")] // On a downloaded list.
    [InlineData("stmarys.kent.sch.uk")]
    [InlineData("ox.ac.uk")]
    [InlineData("www.gov.uk")]
    [InlineData("mykent.gov.uk")]
    [InlineData("nhs.uk")]
    [InlineData("router.local")]
    [InlineData("printer")]
    [InlineData("192.168.1.1")]
    [InlineData("localhost")]
    [InlineData("jo.github.io")] // Somebody's own page.
    [InlineData("smithson.net")] // A family member's name.
    [InlineData("samsmithsonphotos.com")]
    [InlineData("sam-photos.com")]
    public void TheseAreNeverSent(string page) => Assert.Empty(Sent(page));

    [Fact]
    public void AWebsiteAParentHasChosenIsNotSent()
    {
        var unknown = new UnknownSites();
        unknown.Saw("mathsmill.net", Engine(SiteRules.Set(Config(), "mathsmill.net", Group.Blocked)));
        Assert.Null(unknown.Next(Family, Noon));
    }

    [Fact]
    public void ThirtyADayAtMost()
    {
        var unknown = new UnknownSites();
        for (var i = 0; i < 40; i++) unknown.Saw($"unknown-{i}.net", Engine(Config()));
        for (var i = 0; i < UnknownSites.MostADay; i++) unknown.NoteSent(unknown.Next(Family, Noon)!.Value.Site, Noon);
        Assert.Null(unknown.Next(Family, Noon.AddHours(23)));
        Assert.NotNull(unknown.Next(Family, Noon.AddHours(25)));
        unknown.Stop();
        Assert.Null(unknown.Next(Family, Noon.AddHours(25)));
    }

    [Fact]
    public void AnswersAreReadOnlyWithTheRightKey()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var mine = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        byte[] File(string kind)
        {
            var data = Encoding.UTF8.GetBytes($$$"""{"kind":"{{{kind}}}","version":3,"sites":{"{{{SiteAnswers.CodeOf("luckyspins.net")}}}":"gambling","{{{SiteAnswers.CodeOf("odd.net")}}}":"allow"}}""");
            return JsonSerializer.SerializeToUtf8Bytes(new { data, signature = key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence) });
        }
        var read = SiteAnswers.Read(File("site-answers"), mine)!;
        Assert.Equal("gambling", read.For("luckyspins.net"));
        Assert.Null(read.For("odd.net")); // Not a kind this version knows.
        Assert.Null(read.For("other.net"));
        Assert.Null(SiteAnswers.Read(File("site-answers")));
        Assert.Null(SiteAnswers.Read(File("program-answers"), mine));
        Assert.Null(SiteAnswers.Read(Encoding.UTF8.GetBytes("<html>"), mine));
    }

    /// <summary>The server makes the same code: "php -r 'echo substr(hash("sha256", "focusguard-site|example.com"), 0, 16);'".</summary>
    [Fact]
    public void TheCodeIsTheServers() => Assert.Equal("3d9393f46c109cc0", SiteAnswers.CodeOf("example.com"));

    private static UnknownSites With(params (string Site, string Kind)[] sites)
    {
        var unknown = new UnknownSites();
        foreach (var (site, _) in sites) unknown.NoteSent(site, Noon);
        Assert.Equal(sites.Length, unknown.Take(Answers(sites)).Count);
        Assert.Empty(unknown.Take(Answers(sites))); // Nothing new the second time.
        return new UnknownSites(unknown.Snapshot());
    }

    [Fact]
    public void AParentIsAskedAboutWhatLooksFineAndIsBlocked()
    {
        var unknown = With(("mathsmill.net", "learning"), ("puzzles.net", "games"), ("odd.net", "unclear"), ("luckyspins.net", "gambling"));
        var questions = unknown.Questions(Config(), Engine(Config())).ToDictionary(q => q.Site);
        Assert.Equal(new[] { "mathsmill.net", "puzzles.net" }, questions.Keys.Order());
        Assert.Null(questions["mathsmill.net"].GroupId);
        Assert.Equal("games", questions["puzzles.net"].GroupId);

        Assert.Empty(unknown.Questions(Config(Group.Always), Engine(Config(Group.Always)))); // It's open already.
        Assert.Empty(unknown.Questions(Config() with { WebsitesOn = false }, Engine(Config())));
        var blocksGames = SiteRules.Set(Config(), "group:games", Group.Blocked);
        Assert.Equal("mathsmill.net", unknown.Questions(blocksGames, Engine(blocksGames)).Single().Site);
        var chosen = SiteRules.Set(Config(), "mathsmill.net", Group.Blocked);
        Assert.Equal("puzzles.net", unknown.Questions(chosen, Engine(chosen)).Single().Site);
        Assert.True(unknown.Decide("puzzles.net"));
        Assert.False(unknown.Decide("never-sent.net"));
        Assert.Equal("mathsmill.net", unknown.Questions(Config(), Engine(Config())).Single().Site);
    }

    [Fact]
    public void NoAnswerEverOpensAWebsite()
    {
        foreach (var unlisted in new[] { Group.Blocked, Group.Always })
            foreach (var group in SiteListGroups.All.Where(g => g.Sources.Length > 0))
                foreach (var choice in new[] { Group.Always, Group.Blocked, Group.Scheduled })
                {
                    var config = SiteRules.Set(Config(unlisted), $"group:{group.Id}", choice);
                    var found = new FoundSites();
                    found.Note("shady.net", (group.Id, FoundBy.LookUp), Noon);
                    var before = Engine(config).EvaluateSite("shady.net", Noon).Allowed;
                    Assert.False(!before && Engine(config, Lists.WithFound(found.Keys())).EvaluateSite("shady.net", Noon).Allowed, $"{group.Id} {choice} {unlisted}");
                }
    }

    [Fact]
    public void ALaterAnswerDoesNotOpenItButAsksTheParent()
    {
        var unknown = With(("getround.net", "vpn"));
        unknown.Take(Answers(("getround.net", "learning")));
        foreach (var unlisted in new[] { Group.Blocked, Group.Always })
        {
            var config = Config(unlisted);
            var engine = Engine(config, Lists.WithFound(new Dictionary<string, ulong[]> { ["vpn"] = new[] { SiteLists.KeyOf("getround.net") } }));
            Assert.False(engine.EvaluateSite("getround.net", Noon).Allowed);
            Assert.Equal("getround.net", unknown.Questions(config, engine, _ => "vpn").Single().Site);
            Assert.Empty(unknown.Questions(config, engine)); // On a list, not from an answer.
        }
    }

    [Fact]
    public void AParentIsAskedAboutTwentyAtMost()
    {
        var unknown = With(Enumerable.Range(0, 50).Select(i => ($"fine-{i}.net", "learning")).ToArray());
        Assert.Equal(UnknownSites.MostQuestions, unknown.Questions(Config(), Engine(Config())).Count);
    }

    [Fact]
    public void ANameTheServerRefusesIsNotShownOrTriedAgain()
    {
        var unknown = new UnknownSites();
        unknown.Saw("mathsmill.net", Engine(Config()));
        unknown.NoteRefused("mathsmill.net");
        unknown.Saw("mathsmill.net", Engine(Config()));
        Assert.Null(unknown.Next(Family, Noon));
        Assert.Empty(unknown.List());
    }

    [Fact]
    public void AParentCanSayThatItIsWrong()
    {
        var found = new FoundSites();
        var entry = FoundSites.Entry(found.Note("luckyspins.net", ("gambling", FoundBy.LookUp), Noon)!);
        Assert.Equal("Put in Gambling, because we looked it up", entry.Detail);
        var shown = found.MarkUndoable(new[] { entry, entry with { At = Noon.AddDays(-1) } }, Config());
        Assert.True(shown[0] is { CanUndo: true, NotThis: "It isn’t a gambling website" });
        Assert.False(shown[1].CanUndo);
        Assert.False(found.MarkUndoable(new[] { entry }, SiteRules.Set(Config(), "luckyspins.net", Group.Always))[0].CanUndo);

        var unknown = With(("luckyspins.net", "gambling"));
        unknown.SayWrong("luckyspins.net", sending: true);
        Assert.Equal(("luckyspins.net", true), unknown.Next(Family, Noon.AddDays(2)));
        unknown.NoteSent("luckyspins.net", Noon.AddDays(2));
        Assert.Null(unknown.Next(Family, Noon.AddDays(4)));
        Assert.False(found.Forget("luckyspins.net", FoundBy.Label));
        Assert.True(found.Forget("luckyspins.net", FoundBy.LookUp));
        Assert.False(found.MarkUndoable(new[] { entry }, Config())[0].CanUndo);
    }
}
