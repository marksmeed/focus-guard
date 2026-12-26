namespace FocusGuard.Core;

/// <summary>
/// The website rules as Chrome and Edge policies: URLBlocklist and URLAllowlist. The browser itself refuses blocked
/// pages before any connection is made, so a VPN or a different DNS server makes no difference.
/// </summary>
public sealed record SitePolicy(IReadOnlyList<string> Blocklist, IReadOnlyList<string> Allowlist)
{
    /// <summary>
    /// True when sites in the ready-made groups have to be checked one by one (<see cref="SiteChecker"/>). They are far
    /// too many for the browsers' own lists, which hold 1,000 entries. Not needed while everything unlisted is blocked.
    /// </summary>
    public bool ChecksLists { get; init; }

    /// <summary>The proxy setting that sends likely matches to the checker, as the browsers read it, or null for none.</summary>
    public string? ProxySettings { get; init; }

    /// <summary>
    /// Turn off the browsers' own games, including the one on the page shown when there is no internet. The blocklist only
    /// covers their addresses. The browsers read this when they start, so it can't follow set times.
    /// </summary>
    public bool GamesOff { get; init; }

    /// <summary>
    /// Turn off the AI helpers built into the browsers, such as the Gemini button in Chrome. Chrome and Edge notice a change
    /// while they are open; Brave when it next starts.
    /// </summary>
    public bool AiOff { get; init; }

    /// <summary>Search engines and YouTube give safe results (<see cref="Core.SafeSearch"/>), in free time too.</summary>
    public bool SafeSearch { get; init; }

    /// <summary>The extension that keeps AI answers out of Google (<see cref="Core.NoAiAnswers"/>), or null for off. Works in free time too.</summary>
    public string? NoAiExtension { get; init; }

    /// <summary>Put our extension into Firefox, which goes by the rules themselves and not by these lists (<see cref="FirefoxRules"/>).</summary>
    public bool Firefox { get; init; }

    /// <summary>The browsers (by policy key) that have the extension. Until then their Google results are blocked.</summary>
    public IReadOnlyList<string> NoAiInstalled { get; init; } = Array.Empty<string>();

    /// <summary>The Google sites that may show results where the extension is.</summary>
    private IReadOnlyList<string> PlainGoogle { get; init; } = Array.Empty<string>();

    /// <summary>A search engine whose safe results have an address of their own is open now, so the browsers need the script for it.</summary>
    public bool RedirectsSearch { get; init; }

    /// <summary>How many opened sites from the ready-made groups go in the browsers' own lists.</summary>
    private const int MostListed = 100;

    /// <summary>No restrictions: the policies are removed.</summary>
    public static readonly SitePolicy None = new(Array.Empty<string>(), Array.Empty<string>());

    /// <summary>The browser's own pages, and files on this PC such as saved homework.</summary>
    private static readonly string[] BrowserPages = { "chrome://*", "edge://*", "brave://*", "about:*", "devtools://*", "file://*" };

    /// <summary>The games built into Edge and Chrome.</summary>
    private static readonly string[] BrowserGames = { "edge://surf", "chrome://dino", "brave://dino" };

    /// <summary>The AI helper built into Brave. Those in Chrome and Edge have no page of their own.</summary>
    private static readonly string[] BrowserAi = { "brave://leo-ai", "chrome://leo-ai" };

    /// <summary>Where Google answers from. The first two are in the starter list of allowed sites. In any other country the tray still notices.</summary>
    private static readonly string[] GoogleSites =
        { "google.com", "google.co.uk", "google.ie", "google.de", "google.fr", "google.es", "google.it", "google.nl", "google.pl", "google.pt", "google.ca", "google.com.au", "google.co.nz", "google.co.in", "google.co.za" };

    private static readonly string[] DuckAiAddresses = { "duckduckgo.com/?ia=chat", "duckduckgo.com/chat", "duckduckgo.com/aichat" };

    /// <summary>AI Mode as the browsers know it: "udm=50" anywhere in the question part of a search.</summary>
    private static IEnumerable<string> AiModeAddresses(IEnumerable<string> sites) => sites.SelectMany(s => new[] { $"{s}/ai", $"{s}/search?udm=50", $"{s}/?udm=50" });

    /// <summary>No website is restricted. The browsers' own games can still be off, and safe search on.</summary>
    public bool IsNone => !Blocklist.Except(Core.SafeSearch.OtherAddresses).Except(Core.SafeSearch.NotCovered).Except(NoAiAnswers.OtherSearches).Any() && !ChecksLists;

    private bool HasExtension(string policyKey) => NoAiInstalled.Contains(policyKey);

    /// <summary>
    /// The blocklist for one browser. Without AI answers, Google is blocked wherever the extension doesn't see to it: a whole site
    /// where that is possible, because one page can be written in several ways.
    /// </summary>
    public IReadOnlyList<string> BlocklistFor(string policyKey)
    {
        if (NoAiExtension is null) return Blocklist;
        var google = NoAiAnswers.GoogleSites.Except(NoAiAnswers.Handled).Concat(NoAiAnswers.OtherHosts).Concat(NoAiAnswers.Handled.Select(s => $"{s}/search"));
        google = HasExtension(policyKey) ? google.Concat(AiModeAddresses(NoAiAnswers.Handled.Select(s => "www." + s))) : google.Concat(NoAiAnswers.Handled.Select(s => "www." + s));
        return Blocklist.Union(google).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// The allowlist for one browser. Never empty beside a blocklist: the browsers would then go by a list from somewhere else on the PC.
    /// </summary>
    public IReadOnlyList<string> AllowlistFor(string policyKey)
    {
        var allow = NoAiExtension is null ? Allowlist
            : Allowlist.Except(BlocklistFor(policyKey)).Union(PlainGoogle.SelectMany(s => HasExtension(policyKey) ? new[] { $"www.{s}/search" } : NoAiAnswers.NotSearch.Select(p => $"www.{s}{p}"))).Order(StringComparer.Ordinal).ToList();
        return allow.Count == 0 && BlocklistFor(policyKey).Count > 0 ? new[] { "about:*" } : allow;
    }

    /// <summary>
    /// What the browser should block right now. The browser goes by the most specific entry, the same as
    /// <see cref="RuleEngine.MatchSite"/>, so each domain goes on the list for its own state.
    /// </summary>
    /// <param name="opened">Sites opened lately, newest first. Those in a ready-made group go in the browser's lists too:
    /// that opens one whose time it is, and gives a blocked one the browser's proper page.</param>
    public static SitePolicy Build(LimiterConfig config, LimiterState state, DateTimeOffset now, TimeZoneInfo? zone = null,
        SiteLists? lists = null, IEnumerable<string>? opened = null) =>
        WithoutAiAnswers(WithSafeSearch(BuildLists(config, state, now, zone, lists, opened), config, state, now, zone, lists), config, state, now, zone, lists) with { GamesOff = config.Enabled && config.BrowserGamesOff };

    private static SitePolicy WithoutAiAnswers(SitePolicy policy, LimiterConfig config, LimiterState state, DateTimeOffset now, TimeZoneInfo? zone, SiteLists? lists)
    {
        if (!config.Enabled || !config.WebsitesOn || !config.NoAiAnswersOn || NoAiAnswers.Extension is not { } extension) return policy;
        var engine = new RuleEngine(config, state, zone, lists);
        return policy with
        {
            NoAiExtension = extension, Blocklist = policy.Blocklist.Union(NoAiAnswers.OtherSearches).Order(StringComparer.Ordinal).ToList(),
            Allowlist = policy.Allowlist.Except(NoAiAnswers.OtherSearches).Except(AiModeAddresses(GoogleSites)).ToList(),
            PlainGoogle = NoAiAnswers.Handled.Where(s => engine.EvaluateSite(s, now).Allowed).ToList(),
        };
    }

    private static SitePolicy WithSafeSearch(SitePolicy policy, LimiterConfig config, LimiterState state, DateTimeOffset now, TimeZoneInfo? zone, SiteLists? lists)
    {
        if (!config.Enabled || !config.WebsitesOn || !config.SafeSearchOn) return policy;
        var engine = new RuleEngine(config, state, zone, lists);
        var notCovered = Core.SafeSearch.NotCovered.Where(s => !engine.EvaluateSite(s, now).Allowed).ToList();
        // A parent can have allowed only part of one, such as uk.search.yahoo.com.
        var allowedPart = config.Rules.Where(r => r.Kind == RuleKind.Site).SelectMany(r => r.Domains).Select(SiteNames.Key)
            .Concat(state.Overrides.Where(o => o.Until > now && o.Kind == OverrideKind.UnlockItem).Select(o => SiteNames.FromId(o.RuleId) ?? ""))
            .Where(d => notCovered.Any(s => SiteNames.IsUnder(SiteNames.HostOf(d), s)) && engine.EvaluateSite(d, now).Allowed);
        return policy with
        {
            SafeSearch = true, Blocklist = policy.Blocklist.Union(Core.SafeSearch.OtherAddresses).Union(notCovered).Order(StringComparer.Ordinal).ToList(),
            Allowlist = policy.Allowlist.Except(Core.SafeSearch.OtherAddresses).Union(allowedPart).Order(StringComparer.Ordinal).ToList(), RedirectsSearch = Core.SafeSearch.Sites.Any(s => engine.EvaluateSite(s, now).Allowed),
        };
    }

    private static SitePolicy BuildLists(LimiterConfig config, LimiterState state, DateTimeOffset now, TimeZoneInfo? zone,
        SiteLists? lists, IEnumerable<string>? opened)
    {
        if (!config.Enabled || !config.WebsitesOn) return None;
        var engine = new RuleEngine(config, state, zone, lists);
        var listed = lists is null ? new List<string>()
            : (opened ?? Array.Empty<string>()).Where(s => engine.ListGroupOf(s) is { } g && g != SiteListGroups.School && g != SiteListGroups.Ai).Take(MostListed).ToList();
        if (engine.ActiveMode(now)?.Kind == OverrideKind.FreeTime)
        {
            if (lists is null || lists.IsEmpty) return None;
            // Free time opens everything except groups such as porn, and sites in them that a parent has blocked by hand.
            var ruled = config.Rules.Where(r => r.Kind == RuleKind.Site && r.Group == Group.Blocked).SelectMany(r => r.Domains).Select(SiteNames.Key);
            return new SitePolicy(listed.Concat(ruled).Concat(AiSites.Current.Sites).Distinct().Where(s => !engine.EvaluateSite(s, now).Allowed).Order(StringComparer.Ordinal).ToList(), Array.Empty<string>()) { ChecksLists = true };
        }

        var block = new SortedSet<string>(StringComparer.Ordinal);
        var allow = new SortedSet<string>(StringComparer.Ordinal);
        var domains = config.Rules.Where(r => r.Kind == RuleKind.Site).SelectMany(r => r.Domains).Select(SiteNames.Key)
            .Concat(state.Overrides.Where(o => o.Until > now && o.Kind == OverrideKind.UnlockItem).Select(o => SiteNames.FromId(o.RuleId) ?? ""))
            .Concat(SchoolSites.Current.Sites).Concat(SchoolSites.Current.SignIn).Concat(AiSites.Current.Sites).Concat(SiteCatalog.WaysRound).Concat(listed)
            .Concat(config.SiteLimits.SelectMany(SiteLimits.SitesOf).Where(s => !engine.EvaluateSite(s, now).Allowed))
            .Where(d => d.Length > 0).Distinct();
        foreach (var domain in domains)
            (engine.EvaluateSite(domain, now).Allowed ? allow : block).Add(domain);

        var unlistedAllowed = engine.EvaluateUnlistedSites(now).Allowed;
        if (!unlistedAllowed) block.Add("*");
        var checks = unlistedAllowed && lists is { IsEmpty: false };
        if (block.Count == 0 && !checks) return None;
        foreach (var page in BrowserPages) allow.Add(page);
        foreach (var game in BrowserGames) block.Add(game);
        var aiOff = !engine.AiHelpersAllowed(now);
        if (aiOff) foreach (var page in BrowserAi) block.Add(page);
        if (block.Contains(AiSites.GoogleAiMode)) block.UnionWith(AiModeAddresses(GoogleSites));
        if (block.Contains(AiSites.DuckAi)) block.UnionWith(DuckAiAddresses);
        if (allow.Contains(AiSites.DuckAi)) allow.UnionWith(DuckAiAddresses);
        if (allow.Contains(AiSites.GoogleAiMode)) allow.UnionWith(AiModeAddresses(GoogleSites.Take(2)));
        if (engine.EvaluateSite(SiteNames.LocalPages, now).Allowed) { allow.Add("localhost"); allow.Add("data:*"); }
        return new SitePolicy(block.ToList(), allow.ToList()) { ChecksLists = checks, AiOff = aiOff };
    }
}
