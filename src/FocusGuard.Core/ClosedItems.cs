namespace FocusGuard.Core;

/// <summary>
/// Works out what a parent has to unlock to allow something on the Activity page that was closed. The entry has the rule
/// from when it was closed, and since then the app may have been sorted, or its rule deleted. Unlocking the old one would
/// say "allowed" and open nothing.
/// </summary>
public sealed class ClosedItems
{
    /// <param name="RuleId">What to unlock. Null when it opens anyway.</param>
    /// <param name="Open">It is always allowed by now, so there's nothing to unlock.</param>
    public sealed record Item(string? RuleId, bool Open = false);

    private static readonly Item Opens = new(null, Open: true);
    private readonly StatusInfo _status;
    private readonly RuleEngine _rules;
    private readonly Dictionary<string, Item?> _known = new();

    public ClosedItems(StatusInfo status, LimiterConfig config)
    {
        _status = status;
        _rules = new RuleEngine(config, new LimiterState());
    }

    /// <summary>Null for other kinds of entry, and when it isn't certain which app it was.</summary>
    public Item? Find(ActivityEntry entry)
    {
        if (entry.RuleId is not { } id || !IsClosed(entry)) return null;
        if (!_known.TryGetValue(id, out var item)) _known[id] = item = Now(id);
        return item;
    }

    private static bool IsClosed(ActivityEntry entry) =>
        entry.Kind == ActivityType.Blocked || (entry.Kind == ActivityType.Alert && entry.Detail is { } detail && AppReport.IsCannotClose(detail));

    private Item? Now(string id)
    {
        if (_status.Rules.FirstOrDefault(r => r.Id == id) is { } rule) return Of(rule);
        if (SiteNames.FromId(id) is { } site)
            return !_status.WebsitesOn ? Opens : _rules.RuleForSite(site) is { } own ? OfRule(own.Id) : new Item(id);
        if (!RuleEngine.IsUnlisted(id) || id == RuleEngine.UnlistedRuleId) return null;
        // An app on no list goes by its file name, and it may be on one now.
        var exe = id[(RuleEngine.UnlistedRuleId.Length + 1)..];
        var rules = _status.SeenApps.Where(a => string.Equals(a.ExeName, exe, StringComparison.OrdinalIgnoreCase)).Select(a => a.RuleId).Distinct().ToList();
        return rules.Count == 0 || rules.Contains(null) ? new Item(id) : rules.Count == 1 ? OfRule(rules[0]!) : null;
    }

    private Item? OfRule(string id) => _status.Rules.FirstOrDefault(r => r.Id == id) is { } rule ? Of(rule) : null;

    private Item Of(RuleSummary rule) =>
        _status.NeverCloses(rule) || (rule.Kind == RuleKind.Site && !_status.WebsitesOn) ? Opens : new Item(rule.Id);
}
