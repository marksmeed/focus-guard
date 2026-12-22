namespace FocusGuard.Core;

/// <summary>
/// The website rules as Chrome and Edge policies: URLBlocklist and URLAllowlist. The browser itself refuses blocked
/// pages before any connection is made, so a VPN or a different DNS server makes no difference.
/// </summary>
public sealed record SitePolicy(IReadOnlyList<string> Blocklist, IReadOnlyList<string> Allowlist)
{
    /// <summary>No restrictions: the policies are removed.</summary>
    public static readonly SitePolicy None = new(Array.Empty<string>(), Array.Empty<string>());

    /// <summary>The browser's own pages, and files on this PC such as saved homework.</summary>
    private static readonly string[] BrowserPages = { "chrome://*", "edge://*", "brave://*", "about:*", "devtools://*", "file://*" };

    /// <summary>The games built into Edge and Chrome.</summary>
    private static readonly string[] BrowserGames = { "edge://surf", "chrome://dino", "brave://dino" };

    public bool IsNone => Blocklist.Count == 0;

    /// <summary>
    /// What the browser should block right now. The browser goes by the most specific entry, the same as
    /// <see cref="RuleEngine.MatchSite"/>, so each domain goes on the list for its own state.
    /// </summary>
    public static SitePolicy Build(LimiterConfig config, LimiterState state, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        if (!config.Enabled || !config.WebsitesOn) return None;
        var engine = new RuleEngine(config, state, zone);
        if (engine.ActiveMode(now)?.Kind == OverrideKind.FreeTime) return None;

        var block = new SortedSet<string>(StringComparer.Ordinal);
        var allow = new SortedSet<string>(StringComparer.Ordinal);
        var domains = config.Rules.Where(r => r.Kind == RuleKind.Site).SelectMany(r => r.Domains).Select(SiteNames.Key)
            .Concat(state.Overrides.Where(o => o.Until > now && o.Kind == OverrideKind.UnlockItem).Select(o => SiteNames.FromId(o.RuleId) ?? ""))
            .Concat(SiteCatalog.WaysRound)
            .Where(d => d.Length > 0).Distinct();
        foreach (var domain in domains)
            (engine.EvaluateSite(domain, now).Allowed ? allow : block).Add(domain);

        if (!engine.EvaluateUnlistedSites(now).Allowed) block.Add("*");
        if (block.Count == 0) return None;
        foreach (var page in BrowserPages) allow.Add(page);
        foreach (var game in BrowserGames) block.Add(game);
        if (engine.EvaluateSite(SiteNames.LocalPages, now).Allowed) { allow.Add("localhost"); allow.Add("data:*"); }
        return new SitePolicy(block.ToList(), allow.ToList());
    }
}
