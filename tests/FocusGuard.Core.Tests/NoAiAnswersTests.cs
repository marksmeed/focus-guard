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
        AiSites.Use(AiSites.BuiltIn with { Version = AiSites.BuiltIn.Version + 1, Extension = null });
        Assert.Null(NoAiAnswers.Extension);
        var policy = Build(On);
        Assert.Null(policy.NoAiExtension);
        Assert.DoesNotContain("bing.com", policy.Blocklist);
    }

    [Fact]
    public void Other_search_engines_are_blocked_even_ones_a_parent_allows()
    {
        var config = On with { Rules = new() { new Rule { Id = "d", Name = "DuckDuckGo", Kind = RuleKind.Site, Domains = new() { "duckduckgo.com" }, Group = Group.Always } } };
        var policy = Build(config);
        Assert.Contains("bing.com", policy.Blocklist);
        Assert.Contains("duckduckgo.com", policy.Blocklist);
        Assert.DoesNotContain("duckduckgo.com", policy.Allowlist);
        Assert.Contains("duckduckgo.com", Build(config with { NoAiAnswersOn = false }).Allowlist);
    }

    [Fact]
    public void It_stays_on_in_free_time_without_counting_as_website_rules()
    {
        var policy = Build(On, new LimiterState { Overrides = new() { new Override { Kind = OverrideKind.FreeTime, Until = Noon.AddHours(1) } } });
        Assert.Equal(Id, policy.NoAiExtension);
        Assert.Contains("bing.com", policy.Blocklist);
        Assert.True(policy.IsNone);
    }

    [Fact]
    public void Google_shows_results_only_where_the_extension_is()
    {
        var config = On with { SiteDefaultGroup = Group.Blocked, Rules = new() { new Rule { Id = "g", Name = "Google", Kind = RuleKind.Site, Domains = new() { "google.com" }, Group = Group.Always } } };
        var before = Build(config);
        Assert.Contains("www.google.com", before.BlocklistFor(Chrome));
        Assert.Contains("www.google.com/maps", before.AllowlistFor(Chrome));
        Assert.DoesNotContain("www.google.com", (before with { NoAiInstalled = new[] { Chrome } }).BlocklistFor(Chrome));
        Assert.DoesNotContain("www.google.com/search", before.AllowlistFor(Chrome));
        var after = before with { NoAiInstalled = new[] { Chrome } };
        Assert.Contains("google.com/search", after.BlocklistFor(Chrome)); // Other hosts, such as images.google.com.
        Assert.Contains("www.google.com/search", after.AllowlistFor(Chrome));
        Assert.DoesNotContain("www.google.com/search", after.AllowlistFor(Brave));
        // A country the extension doesn't know, and one that isn't allowed.
        Assert.Contains("google.is", after.BlocklistFor(Chrome));
        Assert.DoesNotContain("www.google.is/search", after.AllowlistFor(Chrome));
        Assert.DoesNotContain("www.google.de/search", after.AllowlistFor(Chrome));
    }

    [Fact]
    public void The_extension_works_on_the_same_Google_sites_as_the_list_here()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(folder!.FullName, "extension", "google-without-ai"))) folder = folder.Parent;
        using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(folder.FullName, "extension", "google-without-ai", "manifest.json")));
        Assert.Equal(manifest.RootElement.GetProperty("host_permissions").EnumerateArray().Select(h => h.GetString()), NoAiAnswers.Handled.Select(s => $"*://www.{s}/*"));
        Assert.Equal(NoAiAnswers.GoogleSites.Count, NoAiAnswers.GoogleSites.Distinct().Count());
    }

    [Fact]
    public void The_browsers_read_at_most_1000_entries()
    {
        var full = Build(On with { SiteDefaultGroup = Group.Blocked }) with { NoAiInstalled = new[] { Chrome } };
        Assert.InRange(full.BlocklistFor(Chrome).Count, 200, 850);
        Assert.InRange(full.AllowlistFor(Chrome).Count, 1, 850);
    }

    [Fact]
    public void An_allowlist_is_never_empty_beside_a_blocklist()
    {
        var free = new LimiterState { Overrides = new() { new Override { Kind = OverrideKind.FreeTime, Until = Noon.AddHours(1) } } };
        var lists = new SiteLists(new Dictionary<string, ulong[]> { ["porn"] = new[] { SiteLists.KeyOf("adult.example") } });
        Assert.Equal(new[] { "about:*" }, SitePolicy.Build(On with { NoAiAnswersOn = false }, free, Noon, TimeZoneInfo.Utc, lists).AllowlistFor(Edge));
        Assert.NotEmpty(SitePolicy.Build(On, free, Noon, TimeZoneInfo.Utc, lists).AllowlistFor(Edge));
        Assert.Empty(SitePolicy.None.AllowlistFor(Chrome));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("[1]")]
    [InlineData("""{"zz, ABCDEFGHIJKLMNOPABCDEFGHIJKLMNOP":{"installation_mode":"removed"}}""")]
    [InlineData("""{"abcdefghijklmnopabcdefghijklmnop":{"installation_mode":"blocked"},"other":{"installation_mode":"allowed"}}""")]
    public void The_PCs_settings_for_other_extensions_stay(string? own)
    {
        using var all = System.Text.Json.JsonDocument.Parse(NoAiAnswers.ExtensionSettings(own, Id));
        Assert.Equal("force_installed", all.RootElement.GetProperty(Id).GetProperty("installation_mode").GetString());
        Assert.Equal(own?.Contains("other") == true, all.RootElement.TryGetProperty("other", out _));
        Assert.DoesNotContain("removed", all.RootElement.GetRawText());
        // Reading back what was written changes nothing.
        Assert.Equal(all.RootElement.GetRawText(), NoAiAnswers.ExtensionSettings(all.RootElement.GetRawText(), Id));
    }

    [Theory]
    [InlineData("""{"profile":{"last_active_profiles":["Profile 1","Default"],"last_used":"Profile 1"}}""", "Profile 1,Default")]
    [InlineData("""{"profile":{"last_active_profiles":[],"last_used":"Profile 2"}}""", "Profile 2")]
    [InlineData("""{"profile":{"last_active_profiles":["..\elsewhere",".."]}}""", "Default")]
    [InlineData("""{}""", "Default")]
    [InlineData("""{"profile":3}""", "Default")]
    [InlineData("", "Default")]
    public void The_profiles_in_use_are_the_ones_to_look_in(string localState, string expected) => Assert.Equal(expected, string.Join(",", NoAiAnswers.ProfilesInUse(localState)));

    [Fact]
    public void A_browser_can_be_told_to_keep_its_profiles_elsewhere()
    {
        Assert.Equal(@"C:\My folder", NoAiAnswers.OwnProfiles(new[] { "chrome.exe", @"--user-data-dir=C:\My folder" }));
        Assert.Null(NoAiAnswers.OwnProfiles(new[] { "chrome.exe", "--no-first-run" }));
        Assert.True(NoAiAnswers.LeavesExtensionsOut(new[] { "chrome.exe", "--disable-extensions-except=x" }));
        Assert.False(NoAiAnswers.LeavesExtensionsOut(new[] { "chrome.exe", "--disable-extensions" }));
    }

    [Fact]
    public void Edge_cannot_have_the_extension_so_it_cannot_search_Google()
    {
        var policy = Build(On);
        Assert.Contains("www.google.co.uk", policy.BlocklistFor(Edge));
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
