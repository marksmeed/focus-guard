namespace FocusGuard.Core;

/// <summary>What the tray should do about one website that is open in a browser window.</summary>
/// <param name="Page">The site, with the path in it if there is one.</param>
/// <param name="Allowed">The rules allow it right now.</param>
/// <param name="CloseNow">The rules don't allow it and any countdown is over: reload the tab so the browser blocks it.</param>
/// <param name="JustListed">Allowed because of a ready-made group, so the browser may only now be hearing about it.</param>
public sealed record SiteVerdict(string Page, bool Allowed, bool CloseNow, bool JustListed = false);

/// <summary>What one look at the open websites found.</summary>
public sealed record SiteScan
{
    public List<SiteVerdict> Verdicts { get; init; } = new();
    /// <summary>Warnings and countdowns to show, the same as for apps.</summary>
    public List<ClosingSoon> ClosingSoon { get; init; } = new();
    /// <summary>Sites that have just been blocked, for the pop-up and the Activity page.</summary>
    public List<BlockEvent> Blocked { get; init; } = new();
    /// <summary>App groups whose daily time is being used by an open site, and websites with a limit of their own (<see cref="SiteLimit.UsageKey"/>).</summary>
    public HashSet<string> GroupsInUse { get; init; } = new();
    /// <summary>App groups with an open site, for the weekly summary (see <see cref="RuleEngine.GroupOpen"/>).</summary>
    public HashSet<string> GroupsOpen { get; init; } = new();
}

/// <summary>
/// Browser policies only stop new pages from loading: a page already open stays open when its time ends. This follows
/// the sites that are open and gives them the same warning and short countdown as apps before they close.
/// </summary>
public sealed class SiteWatch
{
    /// <summary>How long before a site's time ends the child is warned.</summary>
    public TimeSpan Notice { get; set; } = TimeSpan.FromMinutes(Core.ClosingNotice.Default);
    /// <summary>A site allowed this recently was really open, so it gets a countdown. Otherwise the browser never loaded it.</summary>
    private static readonly TimeSpan JustAllowed = TimeSpan.FromSeconds(10);

    private readonly GraceTracker _grace = new();
    private readonly Dictionary<string, DateTimeOffset> _allowedAt = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _blockedAt = new(StringComparer.Ordinal);

    /// <summary>
    /// What a page is followed and asked for by: its rule, or the site it is part of. Search such as search.yahoo.com can be
    /// blocked by itself, so it is a site of its own and doesn't take Yahoo Mail with it.
    /// </summary>
    public static string IdOf(Decision decision, string page) => decision.Rule?.Id ?? SiteNames.IdFor(SiteOf(page));

    private static string SiteOf(string page)
    {
        var host = SiteNames.HostOf(page);
        return SafeSearch.NotCoveredEntry(host) ?? SiteNames.MainSite(host);
    }

    /// <summary>Called every couple of seconds with every site showing in a browser window (possibly none).</summary>
    public SiteScan Check(RuleEngine engine, IEnumerable<string> hosts, DateTimeOffset now,
        Func<string, DateTimeOffset?> latestRequestAt, Func<string, string, bool> wantsCloseNow)
    {
        var scan = new SiteScan();
        var checkedKeys = new Dictionary<string, (bool Allowed, bool CloseNow)>(StringComparer.Ordinal);
        foreach (var host in hosts.Distinct())
        {
            var decision = engine.EvaluateSite(host, now);
            var id = IdOf(decision, host);
            scan.GroupsInUse.UnionWith(engine.SiteLimitsUsing(host, decision, now));
            if (!checkedKeys.TryGetValue(id, out var result))
                checkedKeys[id] = result = CheckOne(engine, host, id, decision, now, latestRequestAt, wantsCloseNow, scan);
            scan.Verdicts.Add(new SiteVerdict(host, result.Allowed, result.CloseNow, result.Allowed && engine.ListGroupOf(host) is not null));
        }
        _grace.EndScan(now);
        Forget(_allowedAt, now);
        Forget(_blockedAt, now);
        return scan;
    }

    private (bool Allowed, bool CloseNow) CheckOne(RuleEngine engine, string host, string id, Decision decision, DateTimeOffset now,
        Func<string, DateTimeOffset?> latestRequestAt, Func<string, string, bool> wantsCloseNow, SiteScan scan)
    {
        var name = decision.Rule?.Name is { Length: > 0 } n ? n : SiteNames.Display(SiteOf(host));
        if (decision.Allowed)
        {
            _allowedAt[id] = now;
            _blockedAt.Remove(id);
            _grace.Clear(id);
            if (engine.GroupUsingTime(decision.Rule, now) is { } group) scan.GroupsInUse.Add(group.Id);
            if (engine.GroupOpen(decision.Rule) is { } open) scan.GroupsOpen.Add(open.Id);
            if (engine.SiteEndsSoon(host, now, Notice) is var (until, limit)) scan.ClosingSoon.Add(new ClosingSoon(id, name, until, Limit: limit));
            return (true, false);
        }

        if (wantsCloseNow(id, name)) _grace.EndNow(id, now);
        // A website just found to be porn or the like gets no countdown.
        var atOnce = engine.WasFoundSerious(host);
        if (atOnce) _grace.Clear(id);
        var inGrace = _grace.IsActive(id);
        if (!atOnce && (inGrace || _allowedAt.TryGetValue(id, out var at) && now - at <= JustAllowed))
        {
            if (_grace.Check(id, now, latestRequestAt(id), Notice) is { } closeAt)
            {
                scan.ClosingSoon.Add(new ClosingSoon(id, name, closeAt, decision.Reason, Grace: true));
                return (false, false);
            }
            _allowedAt.Remove(id);
        }
        // Staying on the blocked page is one block, not one every couple of seconds.
        if (!_blockedAt.ContainsKey(id))
            scan.Blocked.Add(new BlockEvent(now, name, decision.Reason, decision.NextAllowedAt, id, Site: true));
        _blockedAt[id] = now;
        return (false, true);
    }

    private static void Forget(Dictionary<string, DateTimeOffset> times, DateTimeOffset now)
    {
        foreach (var id in times.Where(t => now - t.Value > JustAllowed).Select(t => t.Key).ToList()) times.Remove(id);
    }
}
