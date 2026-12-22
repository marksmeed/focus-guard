namespace FocusGuard.Core;

/// <summary>Adding, changing and removing website rules.</summary>
public static class SiteRules
{
    /// <summary>Chrome reads at most 1,000 entries per list, so stay well inside that.</summary>
    public const int MaxDomains = 500;

    /// <summary>
    /// Adds the starter websites once, so the parent has a list to look through before turning website rules on. Ones that
    /// came in a later version are added once too, and any that a parent has taken off stay off.
    /// Sites a parent has already listed are left alone. Returns the same instance when there is nothing to do.
    /// </summary>
    public static LimiterConfig Ensure(LimiterConfig config)
    {
        if (config.SitesStarted && config.SitesEdition >= SiteCatalog.Edition) return config;
        var have = config.SitesStarted ? config.SitesEdition : 0;
        config = AppGroups.Ensure(config);
        var rules = config.Rules.ToList();
        var listed = rules.Where(r => r.Kind == RuleKind.Site).SelectMany(r => r.Domains).Select(SiteNames.Key).ToHashSet();
        // On a PC in use, a parent's choice for a whole site also covers a part of it that is new here.
        var chosen = have == 0 ? new HashSet<string>() : listed.Select(SiteNames.HostOf).ToHashSet();
        foreach (var site in SiteCatalog.All.Where(s => s.Since > have))
        {
            if (site.Domains.Any(d => listed.Contains(d) || chosen.Contains(SiteNames.HostOf(d)))) continue;
            var timed = site.GroupId is { } id && config.Groups.Any(g => g.Id == id);
            rules.Add(NewRule(rules, site.Name, site.Domains) with
            {
                Group = timed ? Group.Scheduled : site.Blocked || site.GroupId is not null ? Group.Blocked : Group.Always,
                GroupId = timed ? site.GroupId : null,
                AutoSorted = true,
            });
        }
        return config with { Rules = rules, SitesStarted = true, SitesEdition = SiteCatalog.Edition };
    }

    /// <summary>
    /// Puts a website into a group. The rule that already lists it changes as a whole; otherwise a new one is added,
    /// with the other domains a well-known site needs.
    /// </summary>
    public static LimiterConfig Set(LimiterConfig config, string? address, Group group, string? groupId = null)
    {
        if (SiteListGroups.FromId(address) is { } listGroup) return SiteListGroups.Set(config, listGroup, group, groupId);
        config = AppGroups.Ensure(config);
        var host = SiteNames.ToAdd(address) ?? throw new ArgumentException("That doesn't look like a website. Try something like example.com.");
        if (groupId is not null && config.Groups.All(g => g.Id != groupId)) throw new ArgumentException("That group no longer exists.");

        var rules = config.Rules.ToList();
        // The list sends back a rule's own entry, which can be part of a site ("bbc.co.uk/iplayer").
        int Listing(string key) => rules.FindIndex(r => r.Kind == RuleKind.Site && r.Domains.Any(d => SiteNames.Key(d) == key));
        var index = Listing(SiteNames.Key(address!));
        if (index < 0) index = Listing(SiteNames.Key(host));
        if (index < 0)
        {
            var taken = rules.Where(r => r.Kind == RuleKind.Site).SelectMany(r => r.Domains).Select(SiteNames.Key).ToHashSet();
            var known = SiteCatalog.Find(host);
            var domains = (known?.Domains ?? new[] { host }).Where(d => !taken.Contains(d)).ToArray();
            if (taken.Count + domains.Length > MaxDomains) throw new ArgumentException($"The list is full ({MaxDomains} websites). Remove some first.");
            rules.Insert(0, NewRule(rules, known?.Name ?? SiteNames.Display(host), domains));
            index = 0;
        }
        var rule = rules[index];
        var timedId = group != Group.Scheduled ? null
            : groupId ?? (config.Groups.Any(g => g.Id == rule.GroupId && !g.AlwaysAllowed) ? rule.GroupId : AppGroups.DefaultFor(config)?.Id ?? throw new ArgumentException("Choose a group."));
        rules[index] = rule with { Group = group, GroupId = timedId, AutoSorted = false };
        return config with { Rules = rules };
    }

    /// <summary>Takes a website off the list, so it follows the setting for unlisted sites.</summary>
    public static LimiterConfig Remove(LimiterConfig config, string? ruleId)
    {
        if (config.Rules.All(r => r.Kind != RuleKind.Site || r.Id != ruleId)) throw new ArgumentException("That website is no longer on the list.");
        return config with { Rules = config.Rules.Where(r => r.Kind != RuleKind.Site || r.Id != ruleId).ToList() };
    }

    private static Rule NewRule(List<Rule> rules, string name, string[] domains)
    {
        var baseId = "web-" + domains[0].Replace('.', '-').Replace('/', '-');
        var id = baseId;
        for (var n = 2; rules.Any(r => r.Id == id); n++) id = $"{baseId}-{n}";
        return new Rule { Id = id, Name = name, Kind = RuleKind.Site, Domains = domains.ToList() };
    }
}
