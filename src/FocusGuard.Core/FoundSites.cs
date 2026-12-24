using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace FocusGuard.Core;

/// <summary>How it was found out what a website is.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FoundBy
{
    /// <summary>Its own front page says that it is for adults only.</summary>
    Label,
    /// <summary>Its address says it plainly.</summary>
    Name,
    /// <summary>Its name was looked up, as a parent said yes to that (see <see cref="UnknownSites"/>).</summary>
    LookUp,
}

/// <summary>A website on none of the downloaded lists that was found to belong in a ready-made group.</summary>
/// <param name="Group">The group's id, e.g. "porn".</param>
public sealed record FoundSite(string Site, string Group, FoundBy By, DateTimeOffset At);

/// <summary>A website that was looked at, so it isn't looked at again for a while.</summary>
public sealed record CheckedSite(string Site, DateTimeOffset At);

public sealed record FoundSitesData
{
    public List<FoundSite> Found { get; init; } = new();
    public List<CheckedSite> Checked { get; init; } = new();
}

/// <summary>
/// Websites that this PC worked out for itself (<see cref="PageLook"/>). Kept only on this PC. They count as part of a
/// ready-made group, but can only ever make a website harder to open (see <see cref="RuleEngine"/>).
/// </summary>
public sealed class FoundSites
{
    private static readonly TimeSpan LookAgainAfter = TimeSpan.FromDays(30), TryAgainAfter = TimeSpan.FromHours(1);
    private const int MostFound = 2000, MostChecked = 1000;

    private readonly Dictionary<string, FoundSite> _found;
    private readonly Dictionary<string, DateTimeOffset> _checked;
    /// <summary>Websites that couldn't be reached. Not kept: after a restart they can be tried again.</summary>
    private readonly Dictionary<string, DateTimeOffset> _failed = new();

    public FoundSites(FoundSitesData? saved = null)
    {
        _found = (saved?.Found ?? new()).Where(f => SiteListGroups.Find(f.Group) is not null).DistinctBy(f => f.Site).ToDictionary(f => f.Site);
        _checked = (saved?.Checked ?? new()).DistinctBy(c => c.Site).ToDictionary(c => c.Site, c => c.At);
    }

    public FoundSitesData Snapshot() => new() { Found = _found.Values.ToList(), Checked = _checked.Select(c => new CheckedSite(c.Key, c.Value)).ToList() };

    /// <summary>The found websites for each group, the way <see cref="SiteLists"/> keeps them.</summary>
    public Dictionary<string, ulong[]> Keys() =>
        _found.Values.GroupBy(f => f.Group).ToDictionary(g => g.Key, g => g.Select(f => SiteLists.KeyOf(f.Site)).Order().ToArray());

    /// <summary>
    /// The website to look at for a page that is open, or null when there is no need: a parent or a list has already said what
    /// it is, it was looked at lately, or it isn't on the internet.
    /// </summary>
    public string? ToCheck(string page, RuleEngine engine, DateTimeOffset now)
    {
        if (SiteNames.IsOnThisPc(page) || engine.RuleForSite(page) is not null || engine.ListGroupOf(page) is not null) return null;
        var site = SiteNames.MainSite(SiteNames.HostOf(page));
        if (!CanBeFound(site) || engine.RuleForSite(site) is not null || engine.ListGroupOf(site) is not null) return null;
        // A clock that was wrong for a while mustn't put a look off for ever.
        bool Lately(Dictionary<string, DateTimeOffset> when, TimeSpan wait) => when.TryGetValue(site, out var at) && at <= now && now - at < wait;
        return Lately(_checked, LookAgainAfter) || Lately(_failed, TryAgainAfter) ? null : site;
    }

    /// <summary>False for websites that no guess may ever close, and names that aren't on the internet.</summary>
    public static bool CanBeFound(string site) =>
        site.Any(char.IsLetter) && PageLook.IsPublicName(site) && !Official.IsMatch(site) && SiteLists.CanBeListed(site) && SiteCatalog.Find(site) is null && SchoolSites.Current.EntryFor(site) is null && !SchoolSites.Current.IsSignIn(site);

    private static readonly Regex Official = new(@"\.(sch|ac|gov|nhs|police|mod)\.uk$|\.(gov|edu|mil)$|^(gov|nhs|police)\.uk$", RegexOptions.CultureInvariant);

    public void CouldNotLook(string site, DateTimeOffset now) => _failed[site] = now;

    /// <summary>Notes what a look found: a group's id, or null for nothing.</summary>
    public FoundSite? Note(string site, (string Group, FoundBy By)? what, DateTimeOffset now)
    {
        _failed.Remove(site);
        _checked[site] = now;
        foreach (var old in _checked.OrderBy(c => c.Value).Take(_checked.Count - MostChecked).ToList()) _checked.Remove(old.Key);
        if (what is not var (group, by) || SiteListGroups.Find(group) is null || !CanBeFound(site)) return null;
        var found = _found[site] = new FoundSite(site, group, by, now);
        foreach (var old in _found.Values.OrderBy(f => f.At).Take(_found.Count - MostFound).ToList()) _found.Remove(old.Site);
        return found;
    }

    public FoundSite? Find(string? site) => site is null ? null : _found.GetValueOrDefault(site);

    /// <summary>Takes back what was found out about a website. Given a way it was found, only when it was found that way.</summary>
    public bool Forget(string site, FoundBy? by = null) => _found.TryGetValue(site, out var found) && (by is null || found.By == by) && _found.Remove(site);

    /// <summary>Its line on the Activity page.</summary>
    public static ActivityEntry Entry(FoundSite found) => new(found.At, ActivityType.Sorted, found.Site,
        $"Put in {SiteListGroups.Find(found.Group)?.Name}, because " + (found.By switch
        {
            FoundBy.Label => "the website says it’s for adults only",
            FoundBy.Name => "of its address",
            _ => "we looked it up",
        }), Site: true) { RuleId = SiteNames.IdFor(found.Site) };

    /// <summary>Marks the newest entry about each website whose finding still counts, so that a parent can say it is wrong.</summary>
    public List<ActivityEntry> MarkUndoable(IEnumerable<ActivityEntry> newestFirst, LimiterConfig config)
    {
        var done = new HashSet<string>();
        return newestFirst.Select(e => e is { Kind: ActivityType.Sorted, Site: true, RuleId: { } id } && done.Add(id) && Find(SiteNames.FromId(id)) is { } found && SiteRules.Find(config, found.Site) is null
            ? e with { CanUndo = true, NotThis = $"It isn’t {SiteListGroups.Find(found.Group)!.OneOf}" } : e).ToList();
    }
}

/// <summary>What a website says about itself, worked out on this PC. Nothing is sent to FocusGuard for it.</summary>
public static class PageLook
{
    /// <summary>As much of a front page as is read. The label is near the top.</summary>
    public const int MostRead = 512 * 1024;
    private const string Porn = "porn";

    private static readonly Regex Private = new(@"\.(local|lan|home|internal|localdomain|arpa|test|example|invalid|localhost|corp|onion)$", RegexOptions.CultureInvariant);

    /// <summary>False for names that only mean something on a home, school or office network, and for bare numbers.</summary>
    public static bool IsPublicName(string host) => host.Any(char.IsLetter) && !Private.IsMatch(host);

    private static readonly Regex Meta = new(@"<meta\b[^>]{0,2000}>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex Attribute = new(@"\b(name|http-equiv|content)\s*=\s*(""([^""]*)""|'([^']*)'|([^\s""'>]+))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>The word that says it, unless one of these is what it is part of: French towns, photos of food or landscapes, and help to stop.</summary>
    private static readonly Regex AdultWord = new(@"porn|hentai|(^|[-.])xxx($|[-.])", RegexOptions.CultureInvariant);
    private static readonly Regex NotAdultWord = new(@"pornic|pornainen|spornitz|(food|earth|word|book|map)-?porn|(^|[-.])(stop|quit|no|anti|against|beat|end|leave|fight|life-?after|free-?from)-?porn|porn-?(addict|help|recover|block|harm)", RegexOptions.CultureInvariant);

    /// <summary>The two labels that websites for adults put on their own pages. See Google's guidelines for explicit websites.</summary>
    public static bool IsAdultLabel(string? rating) => rating?.Trim() is { } r &&
        (r.Equals("adult", StringComparison.OrdinalIgnoreCase) || r.Contains("RTA-5042-1996-1400-1577-RTA", StringComparison.OrdinalIgnoreCase));

    public static bool HasAdultLabel(string html)
    {
        try
        {
            foreach (Match tag in Meta.Matches(html))
            {
                string? name = null, content = null;
                foreach (Match a in Attribute.Matches(tag.Value))
                {
                    var value = a.Groups[3].Success ? a.Groups[3].Value : a.Groups[4].Success ? a.Groups[4].Value : a.Groups[5].Value;
                    if (a.Groups[1].Value.Equals("content", StringComparison.OrdinalIgnoreCase)) content ??= value;
                    else name ??= value;
                }
                if (name?.Trim().Equals("rating", StringComparison.OrdinalIgnoreCase) == true && IsAdultLabel(content)) return true;
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // Not a page worth more time.
        }
        return false;
    }

    /// <summary>An address that says it plainly, e.g. "freeporn.example". Only the clearest words, because a mistake closes a website.</summary>
    public static bool HasAdultName(string site) => AdultWord.IsMatch(site) && !NotAdultWord.IsMatch(site);

    /// <summary>What the front page and the address say, or null.</summary>
    /// <param name="rating">The page's "Rating" header, where a website can put the label too.</param>
    public static (string Group, FoundBy By)? Judge(string site, string? rating, string? html) =>
        IsAdultLabel(rating) || (html is not null && HasAdultLabel(html)) ? (Porn, FoundBy.Label) : HasAdultName(site) ? (Porn, FoundBy.Name) : null;
}
