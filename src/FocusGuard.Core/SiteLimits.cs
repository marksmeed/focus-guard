namespace FocusGuard.Core;

/// <summary>The most time one website can be used each day, e.g. an hour of YouTube. It counts as well as the website's own rule.</summary>
public sealed record SiteLimit
{
    /// <summary>The website, as a rule's entry: "youtube.com". A website that has a rule is limited together with everything in that rule.</summary>
    public string Site { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>Minutes a day on school days, and at weekends too unless <see cref="WeekendLimitMinutes"/> is set. Null or 0 means no limit.</summary>
    public int? DailyLimitMinutes { get; init; }
    /// <summary>The same for Saturday and Sunday. Null means the same as school days; 0 means no limit at weekends.</summary>
    public int? WeekendLimitMinutes { get; init; }

    public int? LimitOn(DayOfWeek day) => AppGroup.LimitOn(day, DailyLimitMinutes, WeekendLimitMinutes);

    /// <summary>What its time today is counted under, beside the app groups (see <see cref="GroupUsage.Seconds"/>).</summary>
    public static string UsageKey(string site) => SiteNames.IdFor(site);
}

/// <summary>A website's limit today, for the screens.</summary>
/// <param name="LimitMinutes">Null when it has none today.</param>
public sealed record SiteLimitToday(string Site, string Name, int? LimitMinutes, int UsedSeconds)
{
    /// <summary>What a request or an unlock for it goes by: its rule, or the website itself.</summary>
    public string RuleId { get; init; } = "";

    /// <summary>Whole minutes left, or null when there is no limit today.</summary>
    public int? LeftMinutes => LimitMinutes is { } most ? Math.Max(0, (most * 60 - UsedSeconds + 59) / 60) : null;
}

/// <summary>Adding, changing and taking out daily limits for websites.</summary>
public static class SiteLimits
{
    public const int Most = 50;

    /// <summary>Adds a limit, or changes the one the website has. Throws an <see cref="ArgumentException"/> with what to tell the parent.</summary>
    /// <param name="saved">The limit as it was saved: with the site it goes by and its name.</param>
    public static LimiterConfig Save(LimiterConfig config, SiteLimit limit, out SiteLimit saved)
    {
        if (limit.DailyLimitMinutes is < 0 or > 24 * 60 || limit.WeekendLimitMinutes is < 0 or > 24 * 60) throw new ArgumentException("Choose a limit of up to 24 hours.");
        if (limit.DailyLimitMinutes is null or 0 && limit.WeekendLimitMinutes is null or 0) throw new ArgumentException("Choose how long it can be used each day.");
        var (site, name) = Resolve(config, limit.Site);
        saved = limit with { Site = site, Name = name };
        var entry = saved;
        var limits = config.SiteLimits.Any(l => l.Site == site) ? config.SiteLimits.Select(l => l.Site == site ? entry : l).ToList() : config.SiteLimits.Append(entry).ToList();
        if (limits.Count > Most) throw new ArgumentException("That is as many as FocusCollie can keep. Remove one first.");
        return config with { SiteLimits = limits.OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ToList() };
    }

    public static LimiterConfig Remove(LimiterConfig config, string? site)
    {
        if (config.SiteLimits.All(l => l.Site != site)) throw new ArgumentException("That limit is no longer on the list.");
        return config with { SiteLimits = config.SiteLimits.Where(l => l.Site != site).ToList() };
    }

    /// <summary>
    /// The website a limit goes by, and what to call it. All of a rule's websites share one limit, because the rules treat them
    /// as one, and a website with no rule is limited as a whole.
    /// </summary>
    private static (string Site, string Name) Resolve(LimiterConfig config, string? address)
    {
        if (SiteNames.ToAdd(address) is not { } site) throw new ArgumentException("Type a website, such as youtube.com.");
        if (SiteNames.IsOnThisPc(site)) throw new ArgumentException("That isn't a website, so it can't have a limit.");
        if (new RuleEngine(config, new LimiterState()).RuleForSite(site) is { } rule)
            return (SiteNames.Key(rule.Domains[0]), rule.Name is { Length: > 0 } name ? name : SiteNames.Display(SiteNames.Key(rule.Domains[0])));
        if (AiSites.Current.Find(site) is var (helper, _)) return (helper.Sites[0], helper.Name);
        var main = SiteNames.MainSite(SiteNames.HostOf(site));
        if (SiteCatalog.Find(main) is { } known) return (known.Domains[0], known.Name);
        return (main, SiteNames.Display(main));
    }

    /// <summary>The addresses a limit covers when its website has no rule: youtu.be as well as youtube.com.</summary>
    public static IReadOnlyList<string> SitesOf(SiteLimit limit) => SiteCatalog.Find(limit.Site)?.Domains ?? new[] { limit.Site };

    /// <summary>Every limit with today's numbers, for the screens.</summary>
    public static List<SiteLimitToday> Today(LimiterConfig config, RuleEngine engine, DateTimeOffset now) =>
        config.SiteLimits.Select(l => new SiteLimitToday(l.Site, l.Name, engine.LimitToday(l, now), engine.UsedSeconds(SiteLimit.UsageKey(l.Site), now)) { RuleId = engine.RuleForSite(l.Site)?.Id ?? SiteNames.IdFor(l.Site) }).ToList();
}
