namespace FocusGuard.Core;

/// <summary>Facts about a running process that rules can match on.</summary>
/// <param name="Sha256">The file's fingerprint, only worked out when a rule needs it (see <see cref="Rule.Sha256"/>).</param>
public sealed record AppInfo(string FullPath, string? Publisher = null, string? Sha256 = null)
{
    public string ExeName => Path.GetFileName(FullPath.Replace('/', '\\').Split('\\').Last());
}

/// <summary>Folder matching for app rules, ignoring version folders so a rule still matches after the app updates.</summary>
public static class AppFolders
{
    private static readonly System.Text.RegularExpressions.Regex VersionSegment =
        new(@"^(app-\d+(\.\d+)*|version-[0-9a-z]+|v?\d+(\.\d+)+)([-_+.][0-9a-z.]*)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    private static readonly System.Text.RegularExpressions.Regex PackageVersion =
        new(@"_\d+(\.\d+)+_", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>The folder of a program path, ending in a backslash, with version folders taken out.</summary>
    public static string Of(string exePath)
    {
        var path = exePath.Replace('/', '\\');
        var cut = path.LastIndexOf('\\');
        return cut < 0 ? "" : Normalize(path[..(cut + 1)]);
    }

    /// <summary>
    /// A folder or fragment in the same form: backslashes, version folders taken out. A whole folder ends in a
    /// backslash; without one the last part is the start of a folder name (e.g. "\\WindowsApps\\Microsoft.Office.").
    /// </summary>
    public static string Normalize(string folder)
    {
        var parts = folder.Replace('/', '\\').Split('\\');
        var kept = parts.Select((p, i) => VersionSegment.IsMatch(p) && i > 0 ? null : PackageVersion.Replace(p, "_*_"))
            .Where(p => p is not null);
        return string.Join('\\', kept);
    }

    /// <summary>
    /// Folder entries may start with %ProgramFiles% or %ProgramFiles(x86)%, so they stand for the real
    /// Program Files folders and not a folder of the same name anywhere on the disk.
    /// </summary>
    public static string? Expand(string entry)
    {
        foreach (var (token, value) in Roots)
            if (entry.StartsWith(token, StringComparison.OrdinalIgnoreCase))
                return value.Length == 0 ? null : value.TrimEnd('\\') + entry[token.Length..];
        return entry;
    }

    private static readonly (string Token, string Value)[] Roots =
    {
        ("%ProgramFiles%", Root(Environment.SpecialFolder.ProgramFiles, @"C:\Program Files")),
        ("%ProgramFiles(x86)%", Root(Environment.SpecialFolder.ProgramFilesX86, @"C:\Program Files (x86)")),
    };

    private static string Root(Environment.SpecialFolder folder, string elsewhere) =>
        OperatingSystem.IsWindows() ? Environment.GetFolderPath(folder) : elsewhere;

    public static bool Matches(Rule rule, string exePath)
    {
        if (rule.Folders.Count == 0) return true;
        var folder = Of(exePath);
        foreach (var raw in rule.Folders)
        {
            if (raw.Length == 0 || Expand(raw) is not { } entry) continue;
            var f = Normalize(entry);
            // A whole path must be where the program's folder starts, not somewhere in the middle of it.
            var whole = f.Length > 1 && f[1] == ':';
            if (whole ? folder.StartsWith(f, StringComparison.OrdinalIgnoreCase) : folder.Contains(f, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>True if the rule needs no signature, or the program is validly signed by one it names.</summary>
    public static bool SignedOk(Rule rule, AppInfo app) =>
        rule.SignedBy.Count == 0 || rule.SignedBy.Any(s => IsSignedBy(app.Publisher, s));

    /// <summary>Compares a certificate subject with one entry of <see cref="Rule.SignedBy"/>.</summary>
    public static bool IsSignedBy(string? publisher, string entry) =>
        publisher is { Length: > 0 } && (entry.StartsWith("O=", StringComparison.OrdinalIgnoreCase)
            ? Signers.IsBy(publisher, entry[2..]) : entry.Length > 0 && publisher.Contains(entry, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Decides whether an app or website is allowed right now, given the config and active overrides.
/// Pure logic with no Windows dependencies, so it is fully unit tested.
/// </summary>
public sealed class RuleEngine
{
    public const string UnlistedRuleId = "*unlisted*";

    /// <summary>The id for one app that is on no list, e.g. "*unlisted*:game.exe", so a parent can unlock just that app.</summary>
    public static string UnlistedAppId(string exePath) =>
        UnlistedRuleId + ":" + new AppInfo(exePath).ExeName.ToLowerInvariant();

    /// <summary>True for "*unlisted*" and for the id of one unlisted app.</summary>
    public static bool IsUnlisted(string? ruleId) =>
        ruleId == UnlistedRuleId || ruleId?.StartsWith(UnlistedRuleId + ":", StringComparison.Ordinal) == true;

    private readonly LimiterConfig _config;
    private readonly LimiterState _state;
    private readonly TimeZoneInfo _zone;
    private readonly SiteLists? _lists;

    /// <param name="lists">The ready-made website groups, when they have been downloaded.</param>
    public RuleEngine(LimiterConfig config, LimiterState state, TimeZoneInfo? zone = null, SiteLists? lists = null)
    {
        _lists = lists;
        _config = config;
        _state = state;
        _zone = zone ?? TimeZoneInfo.Local;
    }

    /// <summary>Finds the app rule for a process. Rules are checked in config order; the first match wins.</summary>
    public Rule? MatchApp(AppInfo app)
    {
        var exe = app.ExeName;
        foreach (var rule in _config.Rules)
        {
            if (rule.Kind != RuleKind.App) continue;
            if (rule.ExeNames.Any(e => string.Equals(e, exe, StringComparison.OrdinalIgnoreCase)) &&
                AppFolders.Matches(rule, app.FullPath) && AppFolders.SignedOk(rule, app) &&
                (rule.Sha256 is null || string.Equals(rule.Sha256, app.Sha256, StringComparison.OrdinalIgnoreCase))) return rule;
            if (rule.PathContains.Any(p => p.Length > 0 && app.FullPath.Contains(p, StringComparison.OrdinalIgnoreCase))) return rule;
            if (app.Publisher is { Length: > 0 } pub &&
                rule.Publishers.Any(p => p.Length > 0 && pub.Contains(p, StringComparison.OrdinalIgnoreCase))) return rule;
        }
        return null;
    }

    /// <summary>
    /// Finds the rule for a website or a page on it. The most specific entry wins, the same as in the browsers' own
    /// lists: "music.youtube.com" beats "youtube.com", and "bbc.co.uk/iplayer" beats "bbc.co.uk".
    /// </summary>
    public Rule? MatchSite(string page) => BestSiteRule(page).Rule;

    /// <summary>How exact an entry is, for finding the one that wins: first by the length of its site, then of its path.</summary>
    internal static int Exactness(string entry) => SiteNames.HostOf(entry).Length * 1000 + entry.Length;

    private (Rule? Rule, int Exactness) BestSiteRule(string page)
    {
        page = SiteNames.Key(page);
        var host = SiteNames.HostOf(page);
        var path = page[host.Length..];
        Rule? best = null;
        var bestLength = -1;
        foreach (var rule in _config.Rules)
        {
            if (rule.Kind != RuleKind.Site) continue;
            foreach (var raw in rule.Domains)
            {
                var entry = SiteNames.Key(raw);
                var domain = SiteNames.HostOf(entry);
                if (domain.Length == 0) continue;
                var matches = host == domain || host.EndsWith("." + domain, StringComparison.Ordinal);
                if (!matches || !IsPathUnder(path, entry[domain.Length..])) continue;
                var length = Exactness(entry);
                if (length > bestLength)
                {
                    best = rule;
                    bestLength = length;
                }
            }
        }
        return (best, bestLength);
    }

    /// <summary>
    /// The AI helper a page belongs to, or null. A rule for something bigger, such as all of google.com, doesn't settle what
    /// applies to an AI helper on it. A parent's rule for the helper itself does.
    /// </summary>
    private AiHelper? AiHelperOf(string page)
    {
        page = SiteNames.Key(page);
        return AiSites.Current.Find(page) is var (helper, entry) && BestSiteRule(page).Exactness < Exactness(entry) ? helper : null;
    }

    /// <summary>The rule a website goes by, or null for one that goes by a ready-made group or is on no list.</summary>
    public Rule? RuleForSite(string page) => AiHelperOf(page) is null ? MatchSite(page) : null;

    /// <summary>Whether the AI helpers as a whole are allowed now, for the AI buttons built into the browsers.</summary>
    public bool AiHelpersAllowed(DateTimeOffset now) => Evaluate(AiRule(AiSites.Current.Helpers[0]) with { Id = "" }, now, now, null).Allowed;

    private Rule AiRule(AiHelper helper)
    {
        var choice = SiteListGroups.ChoiceFor(_config, SiteListGroups.Ai);
        return new Rule { Id = SiteNames.IdFor(helper.Sites[0]), Name = helper.Name, Kind = RuleKind.Site, Group = choice.Group, GroupId = choice.GroupId, AllowInHomework = choice.AllowInHomework };
    }

    /// <summary>"/iplayer" covers "/iplayer/live" but not "/iplayer-other", which can be someone else's page.</summary>
    internal static bool IsPathUnder(string path, string part) =>
        path.StartsWith(part, StringComparison.OrdinalIgnoreCase) && (path.Length == part.Length || path[part.Length] == '/');

    public Decision EvaluateApp(AppInfo app, DateTimeOffset now)
    {
        var rule = MatchApp(app);
        return Evaluate(rule, now, now, rule is null ? UnlistedAppId(app.FullPath) : null);
    }

    public Decision EvaluateSite(string host, DateTimeOffset now) => EvaluateSite(host, now, now);

    private Decision EvaluateSite(string host, DateTimeOffset at, DateTimeOffset from)
    {
        var decision = SiteByRules(host, at, from);
        return _config.SiteLimits.Count == 0 ? decision : WithSiteLimit(decision, host, at, from);
    }

    // ---------- Daily limits for websites ----------

    private List<(SiteLimit Limit, Rule? Rule, AiHelper? Helper)>? _limited;

    /// <summary>
    /// The daily limits that a page counts towards. A limit covers everything its website's rule does, or for a website with no
    /// rule the whole website. It leaves out sign-in pages and school websites that are part of something bigger.
    /// </summary>
    /// <param name="only">Which limits matter. Asked first, because working out what a page belongs to takes much longer.</param>
    private IEnumerable<SiteLimit> SiteLimitsOn(string page, Func<SiteLimit, bool>? only = null)
    {
        if (!_config.WebsitesOn || !_config.SiteLimits.Any(l => only?.Invoke(l) != false)) return Array.Empty<SiteLimit>();
        _limited ??= _config.SiteLimits.Select(l => (l, RuleForSite(l.Site), AiHelperOf(l.Site))).ToList();
        var host = NormalizeHost(page);
        if (SchoolSites.Current.IsSignIn(host) && !HasOwnRule(host)) return Array.Empty<SiteLimit>();
        var (rule, helper, school) = (RuleForSite(page), AiHelperOf(page), SchoolSites.Current.EntryFor(host));
        return _limited.Where(l => only?.Invoke(l.Limit) != false).Where(l => helper is not null || l.Helper is not null ? helper == l.Helper
            : rule is not null || l.Rule is not null ? rule is not null && rule.Id == l.Rule?.Id && !(school is not null && school.Length > SiteNames.HostOf(l.Limit.Site).Length)
            : SiteLimits.SitesOf(l.Limit).Any(s => SiteNames.IsUnder(host, s)) && !(school is not null && school.Length > l.Limit.Site.Length)).Select(l => l.Limit).ToList();
    }

    /// <summary>The website's limit in minutes for the day it is now, or null for none.</summary>
    public int? LimitToday(SiteLimit limit, DateTimeOffset now) => limit.LimitOn(RuleDay(TimeZoneInfo.ConvertTime(now, _zone).Date));

    /// <summary>The website's time for today has been used.</summary>
    /// <param name="more">Seconds that will have been used on top by then.</param>
    public bool IsUsedUp(SiteLimit limit, DateTimeOffset at, int more = 0) => LimitToday(limit, at) is { } minutes && UsedSeconds(SiteLimit.UsageKey(limit.Site), at) + more >= minutes * 60;

    /// <summary>A parent, or extra time the child earned, has opened this website for now, so its limit doesn't count.</summary>
    private bool IsOpened(Rule? rule, string page, DateTimeOffset at) => IsUnlockedSite(NormalizeHost(page), at) || HasGroupTime(rule, at) ||
        _state.Overrides.Any(o => o.Until > at && o.Kind == OverrideKind.UnlockItem && o.RuleId == (rule?.Id ?? UnlistedRuleId));

    /// <summary>What an allowed page's daily time counts towards now, as keys for <see cref="GroupUsage.Seconds"/>. The same as for app groups, free time and a parent's unlock don't count.</summary>
    public IEnumerable<string> SiteLimitsUsing(string page, Decision decision, DateTimeOffset now) =>
        !decision.Allowed || ActiveMode(now)?.Kind == OverrideKind.FreeTime ? Array.Empty<string>()
        : SiteLimitsOn(page).ToList() is { Count: > 0 } limits && !IsOpened(decision.Rule, page, now) ? limits.Select(l => SiteLimit.UsageKey(l.Site)) : Array.Empty<string>();

    private Decision WithSiteLimit(Decision decision, string page, DateTimeOffset at, DateTimeOffset from)
    {
        // Homework mode has its own choices, and the time still counts, the same as for app groups.
        if (SiteLimitsOn(page, l => IsUsedUp(l, at, ExtraSeconds(from, at))).FirstOrDefault() is not { } limit
            || ActiveMode(at) is not null || IsOpened(decision.Rule, page, at)) return decision;
        var midnight = Midnight(at);
        DateTimeOffset? Next() => SiteByRules(page, midnight, midnight) is var tomorrow && tomorrow.Allowed ? midnight : tomorrow.NextAllowedAt;
        if (decision.Allowed) return Decision.Block(LimitReason(limit.Name), decision.Rule).WithNext(Next);
        return decision.WithNext(() => decision.NextAllowedAt is { } next && next < midnight ? Next() : decision.NextAllowedAt);
    }

    /// <summary>Extra time the child earned is running for this rule's app group.</summary>
    private bool HasGroupTime(Rule? rule, DateTimeOffset at) => rule is { Group: Group.Scheduled, GroupId: { } id } &&
        _state.Overrides.Any(o => o.Until > at && o.Kind == OverrideKind.UnlockItem && o.RuleId == Rewards.UnlockId(id));

    /// <summary>What the rules say about a website, before its own daily limit.</summary>
    private Decision SiteByRules(string host, DateTimeOffset at, DateTimeOffset from)
    {
        if (SchoolSites.Current.IsSignIn(SiteNames.HostOf(host)) && !HasOwnRule(SiteNames.HostOf(host))) return Decision.Allow("Needed to sign in", null);
        if (AiHelperOf(host) is { } helper)
        {
            var answer = Evaluate(AiRule(helper), at, from, null);
            // Allowing AI helpers doesn't open one on a site that is itself blocked now, such as Grok on X, or one that is in
            // another ready-made group as well.
            var unlocked = _state.Overrides.Any(o => o.Until > at && o.Kind == OverrideKind.UnlockItem && o.RuleId == answer.Rule?.Id);
            return answer.Allowed && !unlocked && WithoutAiGroup(host, at, from) is { Allowed: false } closed ? closed : answer;
        }
        if (MatchSite(host) is { } rule)
        {
            var own = Evaluate(rule, at, from, null);
            // Blocking one site by hand must not make it easier to open than its group is.
            return own.Allowed && rule.Group == Group.Blocked && ActiveMode(at)?.Kind == OverrideKind.FreeTime &&
                !_state.Overrides.Any(o => o.Until > at && o.Kind == OverrideKind.UnlockItem && o.RuleId == rule.Id) &&
                _lists?.Find(NormalizeHost(host)) is { Serious: true } group && SiteListGroups.ChoiceFor(_config, group).Group == Group.Blocked
                    ? Decision.Block($"{group.Name} websites are blocked", rule) : own;
        }
        host = NormalizeHost(host);

        // A parent can unlock one site that is on no list, without unlocking all the others.
        if (IsUnlockedSite(host, at)) return Decision.Allow("Unlocked by a parent", null);
        if (LacksSafeSearch(host)) return Decision.Block("Safe search doesn't work on it", null);
        if (ListRule(host) is var (listRule, listed)) return EvaluateListed(host, listRule, listed, at, from);
        var decision = Evaluate(null, at, from, null, _config.SiteDefaultGroup);
        if (decision.Allowed && ActiveMode(at)?.Kind != OverrideKind.FreeTime && SiteCatalog.WaysRound.Any(d => SiteNames.IsUnder(host, d)))
            return Decision.Block("It can be used to get round the rules", null);
        return decision;
    }

    private bool IsUnlockedSite(string host, DateTimeOffset at) => _state.Overrides.Any(o => o.Until > at && o.Kind == OverrideKind.UnlockItem &&
        SiteNames.FromId(o.RuleId) is { } site && SiteNames.IsUnder(host, site));

    /// <summary>Safe search is on and doesn't cover this search engine. Only for sites a parent has no rule for.</summary>
    private bool LacksSafeSearch(string host) =>
        _config.WebsitesOn && _config.SafeSearchOn && SafeSearch.NotCoveredEntry(host) is not null;

    /// <summary>What a parent's rule or another ready-made group says about the site an AI helper is on, or null when nothing does.</summary>
    private Decision? WithoutAiGroup(string host, DateTimeOffset at, DateTimeOffset from)
    {
        if (MatchSite(host) is { } rule) return Evaluate(rule, at, from, null);
        host = NormalizeHost(host);
        if (LacksSafeSearch(host) && !IsUnlockedSite(host, at)) return Decision.Block("Safe search doesn't work on it", null);
        if (_lists?.Find(host) is not { } listed) return null;
        var choice = SiteListGroups.ChoiceFor(_config, listed);
        var site = SiteLists.NameFor(host, _lists);
        return EvaluateListed(host, new Rule { Id = SiteNames.IdFor(site), Name = SiteNames.Display(site), Kind = RuleKind.Site, Group = choice.Group, GroupId = choice.GroupId, AllowInHomework = choice.AllowInHomework }, listed, at, from);
    }

    private Decision EvaluateListed(string host, Rule rule, SiteListGroup listed, DateTimeOffset at, DateTimeOffset from)
    {
        // Pictures and videos kept at an address of their own go with the site they belong to.
        foreach (var owner in SiteListGroups.OwnersOf(host))
            if (EvaluateSite(owner, at, from) is { Allowed: true } allowed) return allowed;
        if (listed.Serious && rule.Group == Group.Blocked) return Decision.Block($"{listed.Name} websites are blocked", rule);
        var decision = Evaluate(rule, at, from, null);
        // What was found out about a website can be wrong, or what somebody wanted it to be. It must never open one that would
        // be blocked without it.
        return decision.Allowed && _lists?.IsOnlyFound(host) == true && Evaluate(null, at, from, null, _config.SiteDefaultGroup) is { Allowed: false } closed ? closed : decision;
    }

    /// <summary>The ready-made group for a site that no rule covers, or null.</summary>
    public SiteListGroup? ListGroupOf(string host)
    {
        if (AiHelperOf(host) is not null) return SiteListGroups.Ai;
        if (MatchSite(host) is not null) return null;
        host = NormalizeHost(host);
        var listed = _lists?.Find(host);
        // A school site's name can lapse and be bought for something else entirely.
        return listed is not { Serious: true } && SchoolSites.Current.EntryFor(host) is not null ? SiteListGroups.School : listed;
    }

    /// <summary>On no list, but found out to be in a group such as porn.</summary>
    public bool WasFoundSerious(string host) => _lists?.IsOnlyFound(NormalizeHost(host)) == true && ListGroupOf(host) is { Serious: true };

    /// <summary>A parent has a rule for exactly this address, not only for the site it is part of.</summary>
    private bool HasOwnRule(string host) => _config.Rules.Any(r => r.Kind == RuleKind.Site && r.Domains.Any(d => SiteNames.Key(d) == host));

    /// <summary>
    /// A stand-in rule for a site in a ready-made group. It has the site's own id and name, so asking for it or
    /// allowing it is about that one site and never the whole group.
    /// </summary>
    private (Rule Rule, SiteListGroup Listed)? ListRule(string host)
    {
        if (AiHelperOf(host) is { } helper) return (AiRule(helper), SiteListGroups.Ai);
        if (ListGroupOf(host) is not { } listed) return null;
        var choice = SiteListGroups.ChoiceFor(_config, listed);
        var site = SiteLists.NameFor(NormalizeHost(host), _lists);
        return (new Rule { Id = SiteNames.IdFor(site), Name = SiteNames.Display(site), Kind = RuleKind.Site, Group = choice.Group, GroupId = choice.GroupId, AllowInHomework = choice.AllowInHomework }, listed);
    }

    // The Activity page finds the setting behind a closed app by these words.
    internal const string HomeworkReason = "Homework mode is on";
    internal static string LimitReason(string group) => $"{group} limit reached for today";
    internal static string TimesReason(string group) => $"Outside {group} time";

    /// <summary>Evaluates websites on no list as a whole.</summary>
    public Decision EvaluateUnlistedSites(DateTimeOffset now) => Evaluate(null, now, now, null, _config.SiteDefaultGroup);

    /// <summary>Evaluates a matched rule, or the default group when <paramref name="rule"/> is null.</summary>
    public Decision Evaluate(Rule? rule, DateTimeOffset now) => Evaluate(rule, now, now, null);

    /// <summary>
    /// Evaluates a matched rule, or for an app on no list (<paramref name="rule"/> null) the default group, where a
    /// parent's unlock of that one app (<paramref name="unlistedAppId"/>) counts as well as an unlock of all of them.
    /// </summary>
    public Decision Evaluate(Rule? rule, DateTimeOffset now, string? unlistedAppId) => Evaluate(rule, now, now, unlistedAppId);

    /// <summary>
    /// Evaluates at <paramref name="at"/>, assuming the app keeps running from <paramref name="from"/> until then,
    /// so the time in between counts towards its group's daily limit.
    /// </summary>
    private Decision Evaluate(Rule? rule, DateTimeOffset at, DateTimeOffset from, string? unlistedAppId, Group? unlisted = null)
    {
        var decision = Judge(rule, at, from, unlistedAppId, unlisted, out var limitUsed);
        return decision.Allowed ? decision : decision.WithNext(() => NextAllowed(rule, at, unlistedAppId, unlisted, limitUsed));
    }

    /// <summary>
    /// When something blocked now is next allowed, up to a week ahead, going by homework mode as well as its own times: games
    /// from 16:00 with homework until 18:00 are allowed at 18:00. Null when only a parent can allow it.
    /// </summary>
    private DateTimeOffset? NextAllowed(Rule? rule, DateTimeOffset now, string? unlistedAppId, Group? unlisted, bool limitUsed)
    {
        // With today's limit used up, nothing before midnight counts.
        var at = limitUsed ? Midnight(now) : now;
        if (limitUsed && Judge(rule, at, at, unlistedAppId, unlisted, out _).Allowed) return at;
        var end = now.AddDays(8);
        for (var step = 0; step < 100; step++)
        {
            var next = Changes(rule, at).Where(t => t > at).Order().Cast<DateTimeOffset?>().FirstOrDefault();
            if (next is not { } t || t > end) return null;
            if (Judge(rule, t, t, unlistedAppId, unlisted, out var used).Allowed) return t;
            at = used ? Midnight(t).AddTicks(-1) : t;
        }
        return null;
    }

    /// <summary>The next moments at which what is allowed can change: a mode ends, homework or the item's own times start or end.</summary>
    private IEnumerable<DateTimeOffset> Changes(Rule? rule, DateTimeOffset at)
    {
        foreach (var o in _state.Overrides) yield return o.Until;
        if (HomeworkTimes is { } homework)
        {
            if (NextWindowStart(homework, at, homework: true) is { } start) yield return start;
            if (HomeworkUntil(at) is { } over) yield return over;
        }
        if (ScheduleOf(rule) is { Count: > 0 } windows && NextWindowStart(windows, at) is { } opens) yield return opens;
        if (GroupOf(rule) is { } group && (group.LimitOn(DayOfWeek.Monday) ?? group.LimitOn(DayOfWeek.Sunday)) is not null) yield return Midnight(at);
    }

    private DateTimeOffset Midnight(DateTimeOffset now)
    {
        var next = TimeZoneInfo.ConvertTime(now, _zone).Date.AddDays(1);
        return new DateTimeOffset(next, _zone.GetUtcOffset(next));
    }

    /// <summary>Whether it is allowed, and why. Leaves out when it is next allowed.</summary>
    /// <param name="limitUsed">It is blocked because today's time is used up.</param>
    private Decision Judge(Rule? rule, DateTimeOffset at, DateTimeOffset from, string? unlistedAppId, Group? unlisted, out bool limitUsed)
    {
        limitUsed = false;
        var now = at;
        var mode = ActiveMode(now);
        var homework = mode?.Kind == OverrideKind.HomeworkMode;
        var group = unlisted is not null && rule is null ? unlisted.Value : GroupFor(rule, unlistedAppId);
        // Learning leaves apps on no list open, but not in homework mode: a game FocusGuard doesn't know would stay open.
        if (homework && rule is null && unlisted is null && _config.Learning is not null && group == Group.Always) group = _config.DefaultGroup;
        var ruleId = rule?.Id ?? UnlistedRuleId;
        var active = _state.Overrides.Where(o => o.Until > now).ToList();

        // The choice made for homework decides in homework mode, even for something that is always allowed otherwise.
        var works = !homework || (rule is null ? group == Group.Always : HomeworkRules.Works(_config, rule));
        if ((group == Group.Always || IsAlways(rule)) && works)
            return Decision.Allow("Always allowed", rule);

        // A parent unlocking this specific item wins over homework mode: it is the more specific instruction.
        if (active.Any(o => o.Kind == OverrideKind.UnlockItem &&
                (o.RuleId == ruleId || (rule is null && unlistedAppId is not null && o.RuleId == unlistedAppId))))
            return Decision.Allow("Unlocked by a parent", rule);

        if (homework)
            return works
                ? Decision.Allow(rule is { AllowInHomework: null } && GroupOf(rule) is { } allowed ? $"{allowed.Name} is allowed in homework mode" : "Allowed in homework mode", rule)
                : Decision.Block(HomeworkReason, rule);
        if (mode?.Kind == OverrideKind.FreeTime)
            return Decision.Allow("Everything allowed", rule);

        if (HasGroupTime(rule, now)) return Decision.Allow("Extra time that was earned", rule);

        if (group == Group.Scheduled)
        {
            var schedule = ScheduleOf(rule);
            var appGroup = GroupOf(rule);
            if (IsInSchedule(schedule, now))
            {
                if (appGroup is not null && LimitToday(appGroup, now) is { } minutes &&
                    UsedSeconds(appGroup.Id, now) + ExtraSeconds(from, now) >= minutes * 60)
                {
                    limitUsed = true;
                    return Decision.Block(LimitReason(appGroup.Name), rule);
                }
                return Decision.Allow(appGroup is null ? "Inside its allowed time" : $"{appGroup.Name} time", rule);
            }
            return Decision.Block(appGroup is null ? "Outside its allowed time" : TimesReason(appGroup.Name), rule);
        }

        if (rule is null && IsBlockedBrowser(unlistedAppId))
            return Decision.Block(Browsers.HasRules(unlistedAppId![(UnlistedRuleId.Length + 1)..]) ? "Blocked until a parent allows this browser" : "Website rules don't work in this browser", null);
        return Decision.Block(rule is null ? "Not on the allowed list" : "Blocked unless a parent allows it", rule);
    }

    /// <summary>
    /// Evaluates a part of an app that only belongs to it while the app started it. When the app didn't, the part must
    /// be allowed both by the app's rule and as an app on no list. Returns the rule the answer comes from.
    /// </summary>
    public (Rule? Rule, Decision Decision) EvaluatePart(Rule rule, DateTimeOffset now, string unlistedAppId, Func<bool> startedByItsApp)
    {
        var decision = Evaluate(rule, now);
        return !decision.Allowed || startedByItsApp() ? (rule, decision) : (null, Evaluate(null, now, unlistedAppId));
    }

    /// <summary>True for a rule that is always allowed, by itself or because its app group is.</summary>
    public bool IsAlways(Rule? rule) => rule is { Group: Group.Always } || (rule is { Group: Group.Scheduled } && GroupOf(rule) is { AlwaysAllowed: true });

    /// <summary>
    /// The group an app is in: its rule's, or the one for apps on no list. Unless a parent turns that off, browsers the
    /// website rules can't reach are blocked until a parent lists them, even when other apps on no list are allowed.
    /// </summary>
    public Group GroupFor(Rule? rule, string? unlistedAppId) =>
        rule?.Group ?? (IsBlockedBrowser(unlistedAppId) ? Group.Blocked : _config.UnlistedGroup);

    /// <summary>The same for a program file, given the rule it matches.</summary>
    public Group GroupForPath(Rule? rule, string path) => GroupFor(rule, rule is null ? UnlistedAppId(path) : null);

    private bool IsBlockedBrowser(string? unlistedAppId) =>
        _config.BlocksOtherBrowsers && unlistedAppId is not null && Browsers.IsUncontrolled(unlistedAppId[(UnlistedRuleId.Length + 1)..]);

    /// <summary>The group's limit in minutes for the local day it is now (school day or weekend), or null for none.</summary>
    public int? LimitToday(AppGroup group, DateTimeOffset now) => group.LimitOn(RuleDay(TimeZoneInfo.ConvertTime(now, _zone).Date));

    /// <summary>The local day key used for daily limits, e.g. "2026-12-21".</summary>
    public string DayKey(DateTimeOffset now) =>
        TimeZoneInfo.ConvertTime(now, _zone).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Seconds this app group has been used today.</summary>
    public int UsedSeconds(string groupId, DateTimeOffset now) =>
        _state.Usage.Day == DayKey(now) && _state.Usage.Seconds.TryGetValue(groupId, out var s) ? s : 0;

    /// <summary>Time assumed to be used between two moments on the same day (none across midnight).</summary>
    private int ExtraSeconds(DateTimeOffset from, DateTimeOffset at) =>
        at > from && DayKey(from) == DayKey(at) ? (int)Math.Ceiling((at - from).TotalSeconds) : 0;

    /// <summary>
    /// The app group whose daily time this rule is using right now: allowed only by its group's times,
    /// not by free time or a parent's unlock (those don't count towards the limit). Null otherwise.
    /// </summary>
    public AppGroup? GroupUsingTime(Rule? rule, DateTimeOffset now)
    {
        if (rule is not { Group: Group.Scheduled } || GroupOf(rule) is not { AlwaysAllowed: false } group) return null;
        if (_state.Overrides.Any(o => o.Until > now && o.Kind == OverrideKind.UnlockItem && o.RuleId == rule.Id) || HasGroupTime(rule, now)) return null;
        // In homework mode an app allowed for homework keeps counting towards its daily limit, but isn't closed by it.
        if (ActiveMode(now) is { } mode) return mode.Kind == OverrideKind.HomeworkMode && HomeworkRules.Works(_config, rule) ? group : null;
        return IsInSchedule(group.Schedule, now) ? group : null;
    }

    /// <summary>
    /// The group that something open counts towards in the weekly summary, however it was allowed: free time and a parent's
    /// unlock count too. Null for a group that is always allowed.
    /// </summary>
    public AppGroup? GroupOpen(Rule? rule) =>
        rule is { Group: Group.Scheduled } && GroupOf(rule) is { AlwaysAllowed: false } group ? group : null;

    /// <summary>The app group a rule takes its times from, if any.</summary>
    public AppGroup? GroupOf(Rule? rule) =>
        rule?.GroupId is { } id ? _config.Groups.FirstOrDefault(g => g.Id == id) : null;

    /// <summary>The allowed times for a rule: its app group's, or (older configs) its own.</summary>
    public List<ScheduleWindow> ScheduleOf(Rule? rule) =>
        GroupOf(rule)?.Schedule ?? rule?.Schedule ?? new List<ScheduleWindow>();

    /// <summary>What <see cref="Override.Source"/> says for homework mode that started by itself.</summary>
    public const string FromTimes = "times";

    /// <summary>
    /// The mode that is on now, if any: the latest one a parent started, or else homework mode at its set times. Free time
    /// started by a parent wins over those times, and homework mode started by hand never ends before they do.
    /// </summary>
    public Override? ActiveMode(DateTimeOffset now)
    {
        var started = _state.Overrides.LastOrDefault(o => o.Until > now && o.Kind is OverrideKind.FreeTime or OverrideKind.HomeworkMode);
        if (started is { Kind: OverrideKind.FreeTime } || HomeworkUntil(now) is not { } until) return started;
        return started is null ? new Override { Kind = OverrideKind.HomeworkMode, Until = until, Source = FromTimes }
            : started.Until >= until ? started : started with { Until = until };
    }

    /// <summary>The weekly homework times while they apply.</summary>
    private List<ScheduleWindow>? HomeworkTimes => _config is { Enabled: true, Homework: { On: true, Schedule: { Count: > 0 } times } } ? times : null;

    /// <summary>When the homework time running now ends. Null outside those times, or when a parent has ended this one early.</summary>
    public DateTimeOffset? HomeworkUntil(DateTimeOffset now)
    {
        if (HomeworkTimes is not { } times || (_state.HomeworkEndedUntil is { } ended && ended > now && ended < now.AddDays(8)) || !IsInSchedule(times, now, homework: true)) return null;
        // One time can lead straight into another, as at midnight, so carry on from each end to the next.
        var at = now;
        while (at < now.AddDays(7) && WindowEnds(times, at, homework: true).Cast<DateTimeOffset?>().Max() is { } end && end > at) at = end;
        return at;
    }

    /// <summary>When homework mode next starts by itself, or null when it has no set times.</summary>
    public DateTimeOffset? HomeworkStartsAt(DateTimeOffset now) => HomeworkTimes is { } times ? NextWindowStart(times, now, homework: true) : null;

    /// <summary>The day whose times and limits apply on this date: a weekday in a holiday goes by Saturday's.</summary>
    private DayOfWeek RuleDay(DateTime date) =>
        date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || !SpecialDays.Includes(_config, date) ? date.DayOfWeek : DayOfWeek.Saturday;

    /// <summary>Whether a window starts on this date. The set homework times (<paramref name="homework"/>) never start in a holiday.</summary>
    private bool StartsOn(ScheduleWindow window, DateTime date, bool homework) =>
        window.Days.Contains(RuleDay(date)) && !(homework && SpecialDays.Includes(_config, date));

    public bool IsInSchedule(IEnumerable<ScheduleWindow> windows, DateTimeOffset now, bool homework = false)
    {
        var local = TimeZoneInfo.ConvertTime(now, _zone);
        var time = TimeOnly.FromDateTime(local.DateTime);

        foreach (var w in windows)
        {
            var overnight = w.End <= w.Start;
            if (StartsOn(w, local.Date, homework) && time >= w.Start && (overnight || time < w.End)) return true;
            if (overnight && StartsOn(w, local.Date.AddDays(-1), homework) && time < w.End) return true;
        }
        return false;
    }

    /// <summary>When the next schedule window opens, looking up to a week ahead. Null if there are no windows.</summary>
    public DateTimeOffset? NextWindowStart(IEnumerable<ScheduleWindow> windows, DateTimeOffset now, bool homework = false)
    {
        var local = TimeZoneInfo.ConvertTime(now, _zone);
        DateTimeOffset? best = null;
        for (var offset = 0; offset <= 7; offset++)
        {
            var date = local.Date.AddDays(offset);
            foreach (var w in windows)
            {
                if (!StartsOn(w, date, homework)) continue;
                var startLocal = date + w.Start.ToTimeSpan();
                var start = new DateTimeOffset(startLocal, _zone.GetUtcOffset(startLocal));
                if (start > now && (best is null || start < best)) best = start;
            }
        }
        return best;
    }

    /// <summary>
    /// If the item is allowed now but that ends within <paramref name="horizon"/>, the moment it stops being allowed.
    /// Null when it is blocked now, or stays allowed past the horizon. Used to warn before an app is closed.
    /// </summary>
    public DateTimeOffset? AllowedUntil(Rule? rule, DateTimeOffset now, TimeSpan horizon, string? unlistedAppId = null) =>
        EndsSoon(rule, now, horizon, unlistedAppId)?.At;

    /// <summary>The same, and whether it's a daily limit that ends it.</summary>
    public (DateTimeOffset At, bool Limit)? EndsSoon(Rule? rule, DateTimeOffset now, TimeSpan horizon, string? unlistedAppId = null) =>
        EndsSoon(rule, now, horizon, at => Evaluate(rule, at, now, unlistedAppId));

    /// <summary>The same as <see cref="AllowedUntil(Rule?, DateTimeOffset, TimeSpan, string?)"/>, for a website.</summary>
    public DateTimeOffset? SiteAllowedUntil(string host, DateTimeOffset now, TimeSpan horizon) => SiteEndsSoon(host, now, horizon)?.At;

    public (DateTimeOffset At, bool Limit)? SiteEndsSoon(string host, DateTimeOffset now, TimeSpan horizon) =>
        EndsSoon(RuleForSite(host) ?? ListRule(host)?.Rule, now, horizon, at => EvaluateSite(host, at, now),
            SiteLimitsOn(host).Where(l => LimitToday(l, now) is not null).Select(l => now.AddSeconds(Math.Max(LimitToday(l, now)!.Value * 60 - UsedSeconds(SiteLimit.UsageKey(l.Site), now), 0))));

    /// <param name="limitEnds">Other moments when today's time could be used up.</param>
    private (DateTimeOffset At, bool Limit)? EndsSoon(Rule? rule, DateTimeOffset now, TimeSpan horizon, Func<DateTimeOffset, Decision> evaluate, IEnumerable<DateTimeOffset>? limitEnds = null)
    {
        if (!evaluate(now).Allowed) return null;
        var limit = now + horizon;

        // Permission can only change when an override ends or a schedule window closes, so check just those moments.
        var candidates = _state.Overrides.Where(o => o.Until > now && o.Until <= limit).Select(o => o.Until).ToList();
        var limits = (limitEnds ?? Array.Empty<DateTimeOffset>()).Where(t => t > now && t <= limit).ToList();
        if (ScheduleOf(rule) is { Count: > 0 } windows)
            candidates.AddRange(WindowEnds(windows, now).Where(t => t > now && t <= limit));
        // Homework mode starting closes what isn't for homework, and ending it closes what is only for homework.
        if (HomeworkTimes is not null)
            candidates.AddRange(new[] { HomeworkStartsAt(now), HomeworkUntil(now) }.OfType<DateTimeOffset>().Where(t => t <= limit));
        if (GroupUsingTime(rule, now) is { } limited && LimitToday(limited, now) is { } todays)
        {
            var left = todays * 60 - UsedSeconds(limited.Id, now);
            var end = now.AddSeconds(Math.Max(left, 0));
            if (end <= limit) limits.Add(end);
        }

        foreach (var t in candidates.Concat(limits).Distinct().OrderBy(t => t))
            if (!evaluate(t).Allowed) return (t, !candidates.Contains(t));
        return null;
    }

    /// <summary>
    /// Whether a limited account can use the PC at this moment. Free time and a parent's extra time count;
    /// unlocking one app doesn't. Nothing but unlocking it ends a parent's own lock.
    /// </summary>
    public bool PcAllowed(DateTimeOffset at) => _config.ParentLock?.Holds(at) != true && InPcHours(at);

    private bool InPcHours(DateTimeOffset at) =>
        !_config.Enabled || _config.PcHours is not { On: true } hours || IsInSchedule(hours.Schedule, at) ||
        ActiveMode(at)?.Kind == OverrideKind.FreeTime ||
        _state.Overrides.Any(o => o.Until > at && o.Kind == OverrideKind.UnlockItem && o.RuleId == PcHours.RuleId);

    /// <summary>When the PC stops being allowed, if that is within <paramref name="horizon"/>. Null when it isn't allowed now.</summary>
    public DateTimeOffset? PcAllowedUntil(DateTimeOffset now, TimeSpan horizon)
    {
        if (_config.PcHours is not { On: true } hours || !PcAllowed(now)) return null;
        // One time can lead straight into another, so carry on from each end to the next.
        for (var at = now; ;)
        {
            var next = WindowEnds(hours.Schedule, at).Concat(_state.Overrides.Select(o => o.Until)).Where(t => t > at).Order().Cast<DateTimeOffset?>().FirstOrDefault();
            if (next is not { } end || end > now + horizon) return null;
            if (!PcAllowed(end)) return end;
            at = end;
        }
    }

    /// <summary>When the PC can next be used. Null while a parent has locked it without saying until when.</summary>
    public DateTimeOffset? PcOpensAt(DateTimeOffset now)
    {
        if (_config.ParentLock is { } locked && locked.Holds(now))
        {
            if (locked.Until is not { } end) return null;
            if (InPcHours(end)) return end;
            now = end; // The lock ends outside the hours, so it opens when those start.
        }
        return NextWindowStart(_config.PcHours?.Schedule ?? new(), now);
    }

    /// <summary>End times of the schedule windows that contain <paramref name="now"/>.</summary>
    private IEnumerable<DateTimeOffset> WindowEnds(IEnumerable<ScheduleWindow> windows, DateTimeOffset now, bool homework = false)
    {
        var local = TimeZoneInfo.ConvertTime(now, _zone);
        foreach (var w in windows)
        {
            if (!IsInSchedule(new[] { w }, now, homework)) continue;
            var overnight = w.End <= w.Start;
            var endDate = overnight && TimeOnly.FromDateTime(local.DateTime) >= w.Start ? local.Date.AddDays(1) : local.Date;
            var endLocal = endDate + w.End.ToTimeSpan();
            yield return new DateTimeOffset(endLocal, _zone.GetUtcOffset(endLocal));
        }
    }

    public static string NormalizeHost(string host)
    {
        host = host.Trim().ToLowerInvariant();
        host = host[SiteNames.SchemeLength(host)..];
        var cut = host.IndexOfAny(new[] { '/', '\\', '?', '#' });
        if (cut >= 0) host = host[..cut];
        host = host[(host.LastIndexOf('@') + 1)..]; // "name@example.com" goes to example.com
        if (host.IndexOf(':') is >= 0 and var port) host = host[..port];
        if (host.StartsWith("*.")) host = host[2..];
        if (host.StartsWith("www.")) host = host[4..];
        return host.TrimEnd('.');
    }
}
