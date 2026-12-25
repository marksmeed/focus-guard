using System.Text;
using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public sealed class NoAiAnswersTests : IDisposable
{
    private const string Id = "abcdefghijklmnopabcdefghijklmnop";
    private const string Chrome = @"Google\Chrome", Edge = @"Microsoft\Edge", Brave = @"BraveSoftware\Brave";
    private static readonly DateTimeOffset Noon = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly LimiterConfig On = new() { Enabled = true, WebsitesOn = true, NoAiAnswersOn = true, SiteDefaultGroup = Group.Always };

    // The built-in list with an id added, so tests running beside this one see the same helpers.
    public NoAiAnswersTests() => AiSites.Use(AiSites.BuiltIn with { Version = AiSites.BuiltIn.Version + 1, Extension = Id });
    public void Dispose() => AiSites.Use(null);

    private static SitePolicy Build(LimiterConfig config, LimiterState? state = null) => SitePolicy.Build(config, state ?? new(), Noon, TimeZoneInfo.Utc);

    [Fact]
    public void It_is_off_until_a_parent_turns_it_on_and_needs_the_website_rules()
    {
        Assert.Equal(Id, Build(On).NoAiExtension);
        Assert.False(new LimiterConfig().NoAiAnswersOn);
        Assert.Null(Build(On with { NoAiAnswersOn = false }).NoAiExtension);
        Assert.Null(Build(On with { WebsitesOn = false }).NoAiExtension);
        Assert.Null(Build(On with { Enabled = false }).NoAiExtension);
        Assert.Null(SitePolicy.None.NoAiExtension);
    }

    [Fact]
    public void Nothing_happens_while_the_extension_is_not_in_the_store()
    {
        AiSites.Use(null);
        Assert.Null(AiSites.BuiltIn.Extension);
        var policy = Build(On);
        Assert.Null(policy.NoAiExtension);
        Assert.DoesNotContain("bing.com/search", policy.Blocklist);
    }

    [Fact]
    public void Other_search_engines_are_blocked_even_ones_a_parent_allows()
    {
        var config = On with { Rules = new() { new Rule { Id = "d", Name = "DuckDuckGo", Kind = RuleKind.Site, Domains = new() { "duckduckgo.com" }, Group = Group.Always } } };
        var policy = Build(config);
        Assert.Contains("bing.com/search", policy.Blocklist);
        Assert.Contains("duckduckgo.com", policy.Blocklist);
        Assert.DoesNotContain("duckduckgo.com", policy.Allowlist);
        Assert.Contains("duckduckgo.com", Build(config with { NoAiAnswersOn = false }).Allowlist);
    }

    [Fact]
    public void It_stays_on_in_free_time_without_counting_as_website_rules()
    {
        var policy = Build(On, new LimiterState { Overrides = new() { new Override { Kind = OverrideKind.FreeTime, Until = Noon.AddHours(1) } } });
        Assert.Equal(Id, policy.NoAiExtension);
        Assert.Contains("bing.com/search", policy.Blocklist);
        Assert.True(policy.IsNone);
    }

    [Fact]
    public void Edge_cannot_have_the_extension_so_it_cannot_search_Google()
    {
        var policy = Build(On);
        Assert.Contains("google.co.uk/search", policy.BlocklistFor(Edge));
        Assert.DoesNotContain("google.co.uk/search", policy.BlocklistFor(Chrome));
        Assert.DoesNotContain("google.co.uk/search", Build(On with { NoAiAnswersOn = false }).BlocklistFor(Edge));
        Assert.False(NoAiAnswers.Installs(Edge));
        Assert.Empty(NoAiAnswers.PrivateWindows(Edge));
        Assert.Contains(("IncognitoModeAvailability", 1), NoAiAnswers.PrivateWindows(Chrome));
        Assert.Contains(("TorDisabled", 1), NoAiAnswers.PrivateWindows(Brave));
    }

    [Theory]
    [InlineData("abcdefghijklmnopabcdefghijklmnop", true)]
    [InlineData("abcdefghijklmnopabcdefghijklmnoq", false)]
    [InlineData("abcdefghijklmnopabcdefghijklmno", false)]
    [InlineData("*", false)]
    [InlineData("abcdefghijklmnopabcdefghijklmnop;http://x", false)]
    public void Only_a_store_id_is_taken_from_the_list(string id, bool fine)
    {
        var json = Encoding.UTF8.GetBytes($$"""{"kind":"ai-sites","version":2,"extension":"{{id}}","helpers":[{"name":"A","sites":["a.example"]}],"apps":[]}""");
        if (fine) Assert.Equal(id, AiSites.Parse(json).Extension);
        else Assert.Throws<InvalidDataException>(() => AiSites.Parse(json));
    }
}
