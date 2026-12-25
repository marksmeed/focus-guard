using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class FoundSitesTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    private static LimiterConfig Config(Group unlisted = Group.Always) => SiteRules.Ensure(AppGroups.Ensure(new LimiterConfig())) with { Enabled = true, WebsitesOn = true, SiteDefaultGroup = unlisted };
    private static readonly SiteLists Empty = new(new Dictionary<string, ulong[]> { ["games"] = new[] { SiteLists.KeyOf("play.net") } });
    private static RuleEngine Engine(LimiterConfig config, SiteLists? lists = null, LimiterState? state = null) => new(config, state ?? new(), TimeZoneInfo.Utc, lists ?? Empty);
    private static SiteLists With(string group, string site) => Empty.WithFound(new Dictionary<string, ulong[]> { [group] = new[] { SiteLists.KeyOf(site) } });

    [Theory]
    [InlineData("<html><head><meta name=\"rating\" content=\"adult\"></head>", true)]
    [InlineData("<META CONTENT='RTA-5042-1996-1400-1577-RTA' NAME='RATING' />", true)]
    [InlineData("<meta name=rating content=adult>", true)]
    [InlineData("<meta\n  name=\"Rating\"\n  content=\"RTA-5042-1996-1400-1577-RTA\">", true)]
    [InlineData("<meta name=\"rating\" content=\"general\">", false)]
    [InlineData("<meta name=\"keywords\" content=\"adult\">", false)]
    [InlineData("<p>name=\"rating\" content=\"adult\"</p>", false)]
    [InlineData("", false)]
    public void ReadsTheLabelsWebsitesPutOnThemselves(string html, bool adult) => Assert.Equal(adult, PageLook.HasAdultLabel(html));

    [Theory]
    [InlineData("freeporn.net", true)]
    [InlineData("best-porn-videos.co.uk", true)]
    [InlineData("xxx-films.net", true)]
    [InlineData("films-xxx.net", true)]
    [InlineData("xxxlutz.de", false)]
    [InlineData("maxxx.co.uk", false)]
    [InlineData("pornainen.fi", false)]
    [InlineData("hentaiworld.net", true)]
    [InlineData("ville-pornic.fr", false)]
    [InlineData("spornitz.de", false)]
    [InlineData("foodporn.com", false)]
    [InlineData("quitporn.org", false)]
    [InlineData("pornaddiction.org", false)]
    [InlineData("essex.co.uk", false)]
    [InlineData("example.com", false)]
    public void OnlyTheClearestAddressesCount(string site, bool adult) => Assert.Equal(adult, PageLook.HasAdultName(site));

    [Fact]
    public void AFoundWebsiteClosesWithoutACountdown()
    {
        var watch = new SiteWatch();
        SiteScan Look(SiteLists lists, DateTimeOffset at) => watch.Check(Engine(Config(), lists), new[] { "shady.net" }, at, _ => null, (_, _) => false);
        Assert.True(Look(Empty, Noon).Verdicts.Single().Allowed);
        var after = Look(With("porn", "shady.net"), Noon.AddSeconds(2));
        Assert.True(after.Verdicts.Single() is { Allowed: false, CloseNow: true });
        Assert.Empty(after.ClosingSoon);
        Assert.Equal("Porn websites are blocked", after.Blocked.Single().Reason);
    }

    [Fact]
    public void ItStaysClosedInFreeTimeAndTheBrowserChecksIt()
    {
        var lists = With("porn", "shady.net");
        var free = new LimiterState { Overrides = new() { new Override { Kind = OverrideKind.FreeTime, Until = Noon.AddHours(1) } } };
        Assert.False(Engine(Config(), lists, free).EvaluateSite("www.shady.net", Noon).Allowed);
        Assert.True(lists.MightHave("www.shady.net"));
        Assert.NotEqual(Empty.Version, lists.Version);
        Assert.Contains("shady.net", SitePolicy.Build(Config(), new(), Noon, TimeZoneInfo.Utc, lists, new[] { "shady.net" }).Blocklist);
    }

    [Theory]
    [InlineData("dating")]
    [InlineData("games")]
    public void WhatWasFoundNeverOpensAWebsite(string group)
    {
        var config = SiteListGroups.Set(Config(Group.Blocked), SiteListGroups.Find(group)!, Group.Always, null);
        Assert.False(Engine(config, With(group, "new.net")).EvaluateSite("new.net", Noon).Allowed);
        // The downloaded list does open one, because the parent allowed the group.
        if (group == "games") Assert.True(Engine(config).EvaluateSite("play.net", Noon).Allowed);
        var homework = new LimiterState { Overrides = new() { new Override { Kind = OverrideKind.HomeworkMode, Until = Noon.AddHours(1) } } };
        config = SiteListGroups.Set(Config(), SiteListGroups.Find(group)!, Group.Always, null);
        Assert.True(Engine(config, With(group, "new.net")).EvaluateSite("new.net", Noon).Allowed);
        // In homework mode it does what it would without being found.
        Assert.Equal(Engine(config, Empty, homework).EvaluateSite("new.net", Noon).Allowed, Engine(config, With(group, "new.net"), homework).EvaluateSite("new.net", Noon).Allowed);
    }

    [Fact]
    public void AParentsOwnChoiceWins()
    {
        var config = SiteRules.Set(Config(), "shady.net", Group.Always);
        Assert.True(Engine(config, With("porn", "shady.net")).EvaluateSite("shady.net", Noon).Allowed);
    }

    [Theory]
    [InlineData("deep.shady.net/page", "shady.net")]
    [InlineData("play.net", null)]
    [InlineData("bbc.co.uk/news", null)]
    [InlineData("google.com", null)]
    [InlineData("nas.local", null)]
    [InlineData("192.168.1.10", null)]
    [InlineData("oak.essex.sch.uk", null)]
    [InlineData("bolton.gov.uk", null)]
    [InlineData("chatgpt.com", null)]
    public void LooksOnlyAtUnknownWebsitesOnTheInternet(string page, string? site) => Assert.Equal(site, new FoundSites().ToCheck(page, Engine(Config()), Noon));

    [Fact]
    public void LooksAtEachWebsiteOnceAMonthAndSoonerWhenItCouldNot()
    {
        var found = new FoundSites();
        Assert.Null(found.Note("plain.net", null, Noon));
        Assert.Null(found.ToCheck("plain.net", Engine(Config()), Noon.AddDays(29)));
        Assert.Equal("plain.net", found.ToCheck("plain.net", Engine(Config()), Noon.AddDays(31)));
        found.CouldNotLook("slow.net", Noon);
        Assert.Null(found.ToCheck("slow.net", Engine(Config()), Noon.AddMinutes(30)));
        Assert.Equal("slow.net", found.ToCheck("slow.net", Engine(Config()), Noon.AddHours(2)));
    }

    [Fact]
    public void WhatWasFoundIsKeptAndTold()
    {
        var sites = new FoundSites();
        var found = sites.Note("shady.net", ("porn", FoundBy.Label), Noon)!;
        Assert.Null(sites.Note("bbc.co.uk", ("porn", FoundBy.Label), Noon));
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var store = new Store(folder.FullName);
            store.SaveFoundSites(sites.Snapshot());
            var again = new FoundSites(store.LoadFoundSites());
            Assert.Equal(new[] { SiteLists.KeyOf("shady.net") }, again.Keys()["porn"]);
            Assert.Null(again.ToCheck("shady.net", Engine(Config()), Noon.AddDays(1)));
        }
        finally { folder.Delete(true); }
        var entry = FoundSites.Entry(found);
        Assert.Equal("shady.net: put in Porn", OwnChanges.InShort(entry));
        Assert.True(OwnChanges.IsOne(entry));
    }
}
