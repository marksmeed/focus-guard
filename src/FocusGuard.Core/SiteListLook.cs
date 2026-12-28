namespace FocusGuard.Core;

/// <summary>What is in a ready-made group, for the parent.</summary>
public sealed record SiteListContents
{
    /// <summary>For a short list, every website in it. For a long one, only the website that was asked about, when it is in the group.</summary>
    public List<SiteSummary> Sites { get; init; } = new();
    /// <summary>The programs that go with the group, by name.</summary>
    public List<string> Apps { get; init; } = new();
    /// <summary>The answer about the website that was asked about, or null when none was.</summary>
    public string? Answer { get; init; }
}

/// <summary>
/// Looks inside a ready-made group. FocusGuard's own lists are short enough to read. The downloaded ones hold up to hundreds of
/// thousands of websites, and only a number for each is kept (<see cref="SiteLists"/>), so there it answers for one at a time.
/// </summary>
public static class SiteListLook
{
    /// <summary>The whole list can be shown.</summary>
    public static bool IsShort(SiteListGroup group) => group == SiteListGroups.School || group == SiteListGroups.Ai;

    /// <param name="asked">A website to look for, as the parent typed it.</param>
    public static SiteListContents Look(LimiterConfig config, SiteLists? lists, SiteListGroup group, string? asked)
    {
        var engine = new RuleEngine(config, new LimiterState(), lists: lists);
        if (group == SiteListGroups.Ai)
            return new()
            {
                Sites = AiSites.Current.Helpers.SelectMany(h => HelperRows(config, engine, h)).ToList(),
                Apps = AiSites.Current.Apps.Select(a => a.Name).ToList(),
            };
        if (group == SiteListGroups.School)
            return new() { Sites = SchoolSites.Current.Sites.Select(s => Row(config, engine, s, SiteNames.Display(s), new() { s })).ToList() };

        if (string.IsNullOrWhiteSpace(asked)) return new();
        if (SiteNames.ToAdd(asked) is not { } host) return new() { Answer = "That doesn’t look like a website. Try something like example.com." };
        if (lists is null || lists.CountOf(group) == 0) return new() { Answer = "This list hasn’t been downloaded yet. It downloads when website rules are on." };

        var site = SiteLists.NameFor(SiteNames.HostOf(host), lists);
        // A part of the site can have a setting of its own, and that is what applies to the address that was typed.
        if (engine.RuleForSite(host) is { } own && own.Id != engine.RuleForSite(site)?.Id) site = host;
        if (GroupOf(host, lists) is not { } listed) return new() { Answer = $"{site} isn’t in this group, or in any other." };
        if (listed != group) return new() { Answer = $"{site} isn’t in this group. It’s in {listed.Name}." };
        var row = Row(config, engine, site, SiteNames.Display(site), new() { site });
        return new() { Sites = new() { row }, Answer = $"{site} is in this group" +
            (row.ListName is not null ? "." : row.RuleId is not null ? ", but its own setting is used instead." : $", but your setting for {string.Join(", ", row.Domains)} is used instead.") };
    }

    /// <summary>The group a website is listed in, whatever a parent has chosen for the website itself.</summary>
    private static SiteListGroup? GroupOf(string host, SiteLists lists)
    {
        if (AiSites.Current.Find(host) is not null) return SiteListGroups.Ai;
        var listed = lists.Find(SiteNames.HostOf(host));
        return listed is not { Serious: true } && SchoolSites.Current.EntryFor(SiteNames.HostOf(host)) is not null ? SiteListGroups.School : listed;
    }

    /// <summary>An AI helper is one row, and any of its addresses that has a different setting is another.</summary>
    private static IEnumerable<SiteSummary> HelperRows(LimiterConfig config, RuleEngine engine, AiHelper helper) =>
        helper.Sites.GroupBy(s => engine.RuleForSite(s)?.Id)
            .Select((sites, i) => Row(config, engine, sites.First(), i == 0 ? helper.Name : $"{helper.Name} ({SiteNames.Display(sites.First())})", sites.ToList()));

    /// <summary>One website with what applies to it now: its own setting (ListName is null), or the group's.</summary>
    private static SiteSummary Row(LimiterConfig config, RuleEngine engine, string site, string name, List<string> domains)
    {
        var rule = engine.RuleForSite(site);
        var listed = rule is null ? engine.ListGroupOf(site) : null;
        var choice = listed is null ? null : SiteListGroups.ChoiceFor(config, listed);
        var group = rule?.Group ?? choice?.Group ?? config.SiteDefaultGroup;
        var times = config.Groups.FirstOrDefault(g => g.Id == (rule is null ? choice?.GroupId : rule.GroupId));
        return new SiteSummary
        {
            Site = site, Name = name, ListName = listed?.Name,
            // A setting can be for several addresses, and changing or removing it is for all of them.
            Domains = rule?.Domains.ToList() ?? domains,
            // A setting for something bigger, such as all of google.com, can't be taken off from here.
            RuleId = rule is not null && SiteRules.Find(config, site)?.Id == rule.Id ? rule.Id : null,
            Group = group, GroupId = times?.Id, GroupName = times?.Name, GroupAlways = times?.AlwaysAllowed == true,
            InHomework = rule is null ? HomeworkRules.Works(config, choice?.AllowInHomework, group, choice?.GroupId) : HomeworkRules.Works(config, rule),
        };
    }
}
