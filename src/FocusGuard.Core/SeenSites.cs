namespace FocusGuard.Core;

/// <summary>A website opened on this PC. Only the site's name is kept, never the page.</summary>
public sealed record SeenSite(string Site, DateTimeOffset LastSeen, int Visits)
{
    /// <summary>For a browser extension: what it calls itself.</summary>
    public string? Extension { get; init; }
}

/// <summary>A website in the parent's list: one with a rule, or one that was opened and is on no list.</summary>
public sealed record SiteSummary
{
    /// <summary>The site to show and to send back when its group changes, e.g. "youtube.com".</summary>
    public string Site { get; init; } = "";
    public string Name { get; init; } = "";
    public List<string> Domains { get; init; } = new();
    /// <summary>Null when the site is on no list.</summary>
    public string? RuleId { get; init; }
    public Group Group { get; init; }
    public string? GroupId { get; init; }
    public string? GroupName { get; init; }
    /// <summary>See <see cref="SeenApp.GroupAlways"/>.</summary>
    public bool GroupAlways { get; init; }
    /// <summary>It works in homework mode (see <see cref="HomeworkRules"/>).</summary>
    public bool InHomework { get; init; }
    public bool AutoSorted { get; init; }
    /// <summary>For a site no rule covers: the ready-made group it is in, e.g. "Online games".</summary>
    public string? ListName { get; init; }
    public DateTimeOffset? LastSeen { get; init; }
    public int Visits { get; init; }
}

/// <summary>Remembers which sites were opened in the last 30 days, so the parent can sort them.</summary>
public sealed class SeenSitesTracker
{
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);
    private const int MaxSites = 500;
    /// <summary>Coming back to a site after this long counts as another visit.</summary>
    private static readonly TimeSpan NewVisitAfter = TimeSpan.FromMinutes(5);

    private readonly Dictionary<string, SeenSite> _sites = new(StringComparer.Ordinal);

    public SeenSitesTracker(IEnumerable<SeenSite>? existing = null)
    {
        foreach (var s in existing ?? Enumerable.Empty<SeenSite>())
        {
            _sites[s.Site] = s;
            if (SiteNames.ExtensionId(s.Site) is { } id) BrowserExtensions.Remember(id, s.Extension);
        }
    }

    /// <summary>Notes an open site. Returns true when the list changed in a way worth saving.</summary>
    /// <param name="lists">The ready-made groups: when only part of a site is in one, that part is noted by its own name.</param>
    /// <param name="open">False for a site only known to be in a tab that isn't showing, which is noted once and isn't a visit.</param>
    public bool Observe(string host, DateTimeOffset now, SiteLists? lists = null, bool open = true)
    {
        // An AI helper can be a part of a site: Google's AI Mode isn't the same as Google.
        var part = AiSites.Current.Find(host) is var (_, entry) && entry.Contains('/') ? entry : null;
        var site = part ?? SiteLists.NameFor(SiteNames.HostOf(host), lists);
        if (_sites.TryGetValue(site, out var seen))
        {
            if (!open) return false;
            if (now - seen.LastSeen < TimeSpan.FromMinutes(1) && now >= seen.LastSeen) return false;
            _sites[site] = seen with { LastSeen = now, Visits = now - seen.LastSeen >= NewVisitAfter ? seen.Visits + 1 : seen.Visits };
            return true;
        }
        _sites[site] = new SeenSite(site, now, 1);
        foreach (var old in _sites.Values.Where(s => now - s.LastSeen > KeepFor).ToList()) _sites.Remove(old.Site);
        foreach (var old in _sites.Values.OrderBy(s => s.LastSeen).Take(_sites.Count - MaxSites).ToList()) _sites.Remove(old.Site);
        return true;
    }

    public List<SeenSite> Snapshot(DateTimeOffset now) =>
        _sites.Values.Where(s => now - s.LastSeen <= KeepFor).OrderByDescending(s => s.LastSeen)
            .Select(s => SiteNames.ExtensionId(s.Site) is { } id ? s with { Extension = BrowserExtensions.NameOf(id) } : s).ToList();

    /// <summary>The parent's list: every website rule, then opened sites that no rule covers.</summary>
    public List<SiteSummary> Summarise(LimiterConfig config, DateTimeOffset now, SiteLists? lists = null)
    {
        var engine = new RuleEngine(config, new LimiterState(), lists: lists);
        var seen = Snapshot(now).Select(s => (Seen: s, Rule: engine.RuleForSite(s.Site))).ToList();
        var list = new List<SiteSummary>();
        foreach (var rule in config.Rules.Where(r => r.Kind == RuleKind.Site && r.Domains.Count > 0))
        {
            var visits = seen.Where(s => s.Rule?.Id == rule.Id).Select(s => s.Seen).ToList();
            list.Add(new SiteSummary
            {
                Site = SiteNames.Key(rule.Domains[0]), Name = rule.Name, Domains = rule.Domains.ToList(), RuleId = rule.Id,
                Group = rule.Group, GroupId = rule.GroupId, GroupName = engine.GroupOf(rule)?.Name, GroupAlways = engine.GroupOf(rule)?.AlwaysAllowed == true, AutoSorted = rule.AutoSorted, InHomework = HomeworkRules.Works(config, rule),
                LastSeen = visits.Count > 0 ? visits.Max(v => v.LastSeen) : null, Visits = visits.Sum(v => v.Visits),
            });
        }
        foreach (var (site, _) in seen.Where(s => s.Rule is null))
        {
            var listed = engine.ListGroupOf(site.Site);
            var choice = listed is null ? null : SiteListGroups.ChoiceFor(config, listed);
            list.Add(new SiteSummary
            {
                Site = site.Site, Name = SiteNames.Display(site.Site), Domains = new() { site.Site }, ListName = listed?.Name,
                Group = choice?.Group ?? config.SiteDefaultGroup, GroupId = choice?.GroupId,
                GroupName = config.Groups.FirstOrDefault(g => g.Id == choice?.GroupId)?.Name,
                GroupAlways = config.Groups.FirstOrDefault(g => g.Id == choice?.GroupId)?.AlwaysAllowed == true,
                InHomework = HomeworkRules.Works(config, choice?.AllowInHomework, choice?.Group ?? config.SiteDefaultGroup, choice?.GroupId),
                LastSeen = site.LastSeen, Visits = site.Visits,
            });
        }
        return list;
    }
}
