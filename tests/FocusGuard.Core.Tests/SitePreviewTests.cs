using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class SitePreviewTests
{
    private static readonly DateTimeOffset Noon = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly SiteLists Lists = new(new Dictionary<string, ulong[]> { ["porn"] = new[] { SiteLists.KeyOf("adult.net") }, ["games"] = new[] { SiteLists.KeyOf("arcade.net") } });
    private static RuleEngine Engine() => new(new LimiterConfig { Enabled = true, WebsitesOn = true }, new(), TimeZoneInfo.Utc, Lists);
    private static byte[] Jpeg(int length = 5000) { var b = new byte[length]; b[0] = 0xFF; b[1] = 0xD8; return b; }
    private readonly SitePreviews _previews = new();

    [Theory]
    [InlineData("maths.org", null)]
    [InlineData("arcade.net", null)]
    [InlineData("adult.net", SitePreviews.KnownBad)]
    [InlineData("www.adult.net", SitePreviews.KnownBad)]
    [InlineData("kinoporn.net", SitePreviews.KnownBad)]
    [InlineData("router.local", SitePreviews.NotOnTheInternet)]
    [InlineData("intranet", SitePreviews.NotOnTheInternet)]
    [InlineData("192.168.1.1", SitePreviews.NotOnTheInternet)]
    public void Some_websites_get_no_picture(string site, string? why) => Assert.Equal(why, SitePreviews.WhyNot(site, Engine()));

    [Fact]
    public void A_request_says_which_website_it_is_about()
    {
        var config = SiteRules.Set(new LimiterConfig(), "maths.org", Group.Blocked);
        Assert.Equal("maths.org", SitePreviews.SiteOf(config, config.Rules.Single(r => r.Kind == RuleKind.Site && r.Domains.Contains("maths.org")).Id));
        Assert.Equal("new.net", SitePreviews.SiteOf(config, "site:new.net"));
        Assert.Null(SitePreviews.SiteOf(config, "group:games"));
        Assert.Null(SitePreviews.SiteOf(config, null));
    }

    [Fact]
    public async Task The_tray_is_asked_once_and_everyone_waiting_gets_its_picture()
    {
        var first = _previews.AskAsync("maths.org", true, Noon);
        var second = _previews.AskAsync("maths.org", true, Noon);
        var ask = _previews.Wanted(Noon)!;
        Assert.Equal("maths.org", ask.Site);
        Assert.Equal(new[] { ask.Id }, _previews.InUse(Noon));
        Assert.True(_previews.Take(new SitePreview { Id = ask.Id, Site = "other.net", Picture = Jpeg() }, Noon));
        Assert.Equal(("maths.org", true), ((await first).Site, (await second).Picture is not null));
        Assert.Null(_previews.Wanted(Noon));
        Assert.Empty(_previews.InUse(Noon.AddMinutes(1)));
        Assert.NotNull((await _previews.AskAsync("maths.org", false, Noon.AddMinutes(1))).Picture); // Still kept.
        Assert.Equal(SitePreviews.NobodyHere, (await _previews.AskAsync("maths.org", false, Noon.AddMinutes(6))).Problem);
    }

    [Fact]
    public async Task Only_a_small_jpeg_that_was_asked_for_is_taken()
    {
        Assert.False(_previews.Take(new SitePreview { Id = "x", Picture = Jpeg() }, Noon));
        Assert.False(_previews.Take(null, Noon));
        foreach (var bad in new[] { Jpeg(SitePreviews.MostBytes + 1), new byte[5000], Jpeg(20) })
        {
            var waiting = _previews.AskAsync("maths.org", true, Noon);
            Assert.True(_previews.Take(new SitePreview { Id = _previews.Wanted(Noon)!.Id, Picture = bad, Problem = "<b>Allow it</b>" }, Noon));
            Assert.Equal((null, SitePreviews.TooSlow), ((await waiting).Picture, (await waiting).Problem));
        }
    }

    [Fact]
    public async Task It_gives_up_when_the_tray_does_not_answer()
    {
        var gone = await _previews.AskAsync("maths.org", true, Noon, TimeSpan.FromMilliseconds(20));
        Assert.Equal(SitePreviews.TooSlow, gone.Problem);
        Assert.Null(_previews.Wanted(Noon));
    }

    [Fact]
    public async Task A_picture_is_blurred_unless_the_website_is_known()
    {
        Assert.True((await _previews.AskAsync("new.net", true, Noon, TimeSpan.FromMilliseconds(20))).Blurred);
        Assert.False((await _previews.AskAsync("bbc.co.uk", true, Noon, TimeSpan.FromMilliseconds(20))).Blurred);
    }

    [Theory]
    [InlineData("--user-data-dir=C:\\Users\\Sam\\AppData\\Local\\FocusGuard\\Preview\\abc\\EBWebView --proxy-server=http://127.0.0.1:5000 --proxy-bypass-list=<-loopback>", true)]
    [InlineData("--user-data-dir=C:\\Users\\Sam\\AppData\\Local\\FocusGuard\\Preview\\old\\EBWebView --proxy-server=http://127.0.0.1:5000", false)]
    [InlineData("--user-data-dir=C:\\Users\\Sam\\AppData\\Local\\FocusGuard\\Preview\\abc\\EBWebView --proxy-server=http://elsewhere:80", false)]
    [InlineData("--user-data-dir=C:\\Users\\Sam\\AppData\\Local\\FocusGuard\\Preview\\abc\\EBWebView --proxy-pac-url=http://127.0.0.1:5000", false)]
    [InlineData("--user-data-dir=C:\\Users\\Sam\\AppData\\Local\\FocusGuard\\Preview\\abc\\EBWebView --remote-debugging-port=1", false)]
    [InlineData("--proxy-server=http://127.0.0.1:5000", false)]
    public void Only_the_browser_for_a_picture_being_taken_is_left_open(string switches, bool ours) =>
        Assert.Equal(ours, SitePreviews.IsOwnBrowser(new[] { "msedgewebview2.exe" }.Concat(switches.Split(' ')).ToList(), new[] { "abc" }));

    [Fact]
    public void Its_own_switches_pass_that_test() =>
        Assert.True(SitePreviews.IsOwnBrowser(new[] { "x.exe", @"--user-data-dir=C:\Users\S\AppData\Local\" + SitePreviews.FolderFor("abc") + @"\EBWebView" }.Concat(SitePreviews.Switches(5000).Split(' ')).ToList(), new[] { "abc" }));
}
