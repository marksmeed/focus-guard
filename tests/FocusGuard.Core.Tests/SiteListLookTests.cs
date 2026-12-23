using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class SiteListLookTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    private static LimiterConfig Config() => SiteRules.Ensure(AppGroups.Ensure(new LimiterConfig())) with { Enabled = true, WebsitesOn = true, SiteDefaultGroup = Group.Blocked };

    private static readonly SiteLists Lists = new(new Dictionary<string, ulong[]>
    {
        ["dating"] = Keys("meet.example", "part.whole.example"), ["games"] = Keys("play.example", "ruled.example"),
    });
    private static ulong[] Keys(params string[] names) => names.Select(SiteLists.KeyOf).Order().ToArray();

    private static SiteListGroup Group_(string id) => SiteListGroups.Find(id)!;
    private static SiteListContents Look(string group, string? asked = null, LimiterConfig? config = null) => SiteListLook.Look(config ?? Config(), Lists, Group_(group), asked);

    [Fact]
    public void AShortListShowsEveryWebsiteAndApp()
    {
        var ai = Look("ai");
        Assert.Equal(AiSites.Current.Sites, ai.Sites.SelectMany(s => s.Domains));
        Assert.Contains(ai.Sites, s => s is { Name: "ChatGPT", Group: Group.Blocked, RuleId: null, ListName: "AI helpers" });
        Assert.Contains("ChatGPT", ai.Apps);
        Assert.Equal(SchoolSites.Current.Sites, Look("school").Sites.Select(s => s.Site));
    }

    [Fact]
    public void OneWebsiteCanBeAllowedAndGivenBackToTheGroup()
    {
        var config = SiteRules.Set(Config(), "chatgpt.com", Group.Always);
        var row = Look("ai", config: config).Sites.Single(s => s.Name == "ChatGPT");
        Assert.True(row is { Group: Group.Always, RuleId: not null, ListName: null, InHomework: true });
        Assert.Equal(Group.Blocked, Look("ai", config: config).Sites.Single(s => s.Name == "Claude").Group);
        var homework = new LimiterState { Overrides = new() { new Override { Kind = OverrideKind.HomeworkMode, Until = Noon.AddHours(1) } } };
        Assert.True(new RuleEngine(config, homework, TimeZoneInfo.Utc).EvaluateSite("chatgpt.com", Noon).Allowed);

        config = SiteRules.Remove(config, row.RuleId);
        Assert.True(Look("ai", config: config).Sites.Single(s => s.Name == "ChatGPT") is { Group: Group.Blocked, RuleId: null });
    }

    [Theory]
    [InlineData("meet.example", "meet.example is in this group.", "meet.example")]
    [InlineData("https://www.meet.example/people?id=1", "meet.example is in this group.", "meet.example")]
    [InlineData("part.whole.example", "part.whole.example is in this group.", "part.whole.example")]
    [InlineData("whole.example", "whole.example isn’t in this group, or in any other.", null)]
    [InlineData("play.example", "play.example isn’t in this group. It’s in Online games.", null)]
    [InlineData("chatgpt.com", "chatgpt.com isn’t in this group. It’s in AI helpers.", null)]
    [InlineData("not a website", "That doesn’t look like a website. Try something like example.com.", null)]
    [InlineData("", null, null)]
    [InlineData(null, null, null)]
    public void ALongListAnswersForOneWebsite(string? asked, string? answer, string? site)
    {
        var found = Look("dating", asked);
        Assert.Equal(answer, found.Answer);
        Assert.Equal(site, found.Sites.SingleOrDefault()?.Site);
    }

    [Fact]
    public void AWebsiteWithItsOwnSettingSaysSo()
    {
        var found = Look("games", "ruled.example", SiteRules.Set(Config(), "ruled.example", Group.Always));
        Assert.Equal("ruled.example is in this group, but its own setting is used instead.", found.Answer);
        Assert.True(found.Sites.Single() is { Group: Group.Always, RuleId: not null });
    }

    [Fact]
    public void ASettingForSomethingBiggerIsNotTakenOffFromHere()
    {
        var found = Look("dating", "part.whole.example", SiteRules.Set(Config(), "whole.example", Group.Always));
        Assert.True(found.Sites.Single() is { Group: Group.Always, RuleId: null });
    }

    [Fact]
    public void AListThatIsNotHereYetSaysSo() =>
        Assert.StartsWith("This list hasn’t been downloaded yet.", SiteListLook.Look(Config(), null, Group_("porn"), "meet.example").Answer);
}
