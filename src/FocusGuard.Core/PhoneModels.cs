using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FocusGuard.Core;

/// <summary>One parent's phone that can control this PC.</summary>
public sealed record PairedPhone
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public DateTimeOffset PairedAt { get; init; }
    /// <summary>Key for messages from the phone (base64url).</summary>
    public string UpKey { get; init; } = "";
    /// <summary>Key for messages to the phone (base64url).</summary>
    public string DownKey { get; init; } = "";
    /// <summary>The highest message number accepted, so no message works twice.</summary>
    public long LastNumber { get; init; }
    public PushSubscription? Push { get; init; }
    /// <summary>Don't send this phone the daily notification about what FocusGuard changed by itself.</summary>
    public bool NoChangeAlerts { get; init; }
    /// <summary>When it was last sent one. Kept, so a restart doesn't send it again.</summary>
    public DateTimeOffset? ChangesToldAt { get; init; }
    /// <summary>Don't send this phone the weekly summary.</summary>
    public bool NoWeekAlerts { get; init; }
    /// <summary>The Monday of the week it was last told about. Kept, so a restart doesn't send it again.</summary>
    public DateOnly? WeekTold { get; init; }
    /// <summary>Don't tell this phone when the PC said it was turning off and wasn't heard from for two days.</summary>
    public bool NoAwayAlerts { get; init; }
    /// <summary>The language the app is in on that phone, such as "de". Null for English, and for an app that doesn't say.</summary>
    public string? Language { get; init; }
    /// <summary>Hash of the phone's password at the relay, so the PC can put the phone back if the relay loses its data.</summary>
    public string TokenHash { get; init; } = "";
}

/// <summary>Where to send alerts for a phone, as given by its browser.</summary>
public sealed record PushSubscription(string Endpoint, string P256dh, string Auth)
{
    /// <summary>True if it can be used: an https address, a P-256 key and a 16-byte secret.</summary>
    public bool IsValid()
    {
        try
        {
            return Endpoint is { Length: <= 1000 } && Endpoint.StartsWith("https://", StringComparison.Ordinal) && Endpoint.All(c => c is > ' ' and < '\x7f')
                && P256dh is { Length: < 100 } && PhoneCrypto.Decode(P256dh) is { Length: 65 } key && key[0] == 4
                && Auth is { Length: < 40 } && PhoneCrypto.Decode(Auth).Length == 16;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

/// <summary>What the PC keeps about the phone link, in its own file away from the settings.</summary>
public sealed record PhoneLinkData
{
    /// <summary>This PC's random id and password at the relay. Null until a phone is first connected.</summary>
    public string? PcId { get; init; }
    public string? PcToken { get; init; }
    public List<PairedPhone> Phones { get; init; } = new();
    /// <summary>Phones removed here that the relay hasn't been told about yet.</summary>
    public List<string> Removed { get; init; } = new();
    /// <summary>Warnings that haven't reached a phone yet.</summary>
    public List<WaitingNews> Waiting { get; init; } = new();
    /// <summary>Set while the relay can't be reached.</summary>
    public CutOff? CutOff { get; init; }
    /// <summary>Set while this PC has the same rules as others.</summary>
    public RuleSharing? Sharing { get; init; }
}

/// <summary>A paired phone, as shown in the Parent panel.</summary>
public sealed record PhoneSummary(string Id, string Name, DateTimeOffset PairedAt, bool Alerts, bool ChangeAlerts = true, bool WeekAlerts = true, bool AwayAlerts = true);

/// <summary>A message from a phone, once opened.</summary>
public sealed record PhoneCommand
{
    /// <summary>Always rises; the phone's clock in milliseconds.</summary>
    public long N { get; init; }
    /// <summary>Lets the phone match the result to what it asked.</summary>
    public string Id { get; init; } = "";
    /// <summary>One of <see cref="IpcCommands"/>, or "setPush", "setChangeAlerts", "setWeekAlerts", "setAwayAlerts", "setPhoneLanguage", "invite", "removePhone", "shareRules" or "useRules".</summary>
    public string Do { get; init; } = "";
    public OverrideKind? Kind { get; init; }
    public string? Rule { get; init; }
    /// <summary>Several items in one answer, instead of Rule.</summary>
    public List<string>? Rules { get; init; }
    /// <summary>For "startOverride": the ones asked for together that the parent didn't allow.</summary>
    public List<string>? NotRules { get; init; }
    public int Minutes { get; init; }
    /// <summary>For setParentLock: when the lock ends by itself. 0 for not at all, null to leave that as it is.</summary>
    public int? EndMinutes { get; init; }
    /// <summary>For "setSiteLimit": the limit on Saturday and Sunday, when that is another one than Minutes. 0 for none.</summary>
    public int? WeekendMinutes { get; init; }
    public bool? On { get; init; }
    /// <summary>The app's id from the apps list (<see cref="PhoneSnapshots.AppId"/>).</summary>
    public string? App { get; init; }
    public Group? Group { get; init; }
    public string? GroupId { get; init; }
    /// <summary>For "setSiteGroup": a website, or a ready-made group of them ("group:porn").</summary>
    public string? Site { get; init; }
    public string? NewPin { get; init; }
    /// <summary>For "setParentPassword": the new password of the parent's Windows account.</summary>
    public string? Password { get; init; }
    /// <summary>For "allowPinReset" and "allowParentAccount": which new PIN or account the parent is allowing.</summary>
    public string? Ask { get; init; }
    /// <summary>For "sendReport": the report the parent was shown, by the id of the command that asked for it.</summary>
    public string? Report { get; init; }
    public string? Note { get; init; }
    public string? Email { get; init; }
    public string? Phone { get; init; }
    public PushSubscription? Push { get; init; }
    /// <summary>For "setPhoneLanguage".</summary>
    public string? Language { get; init; }
    /// <summary>For "changesSeen": the time of the newest change the parent saw.</summary>
    public DateTimeOffset? SeenUpTo { get; init; }
    /// <summary>For "shareRules" and "useRules": what this set of PCs is known by. Null in "useRules" for a PC with rules of its own.</summary>
    public string? Set { get; init; }
    /// <summary>For "shareRules": the other PCs in it.</summary>
    public List<SharedPc>? Pcs { get; init; }
    /// <summary>For "useRules": the rules (<see cref="SharedRules.Unpack"/>).</summary>
    public string? NewRules { get; init; }
    /// <summary>For "useRules": the fingerprint of each part as this PC had it when the parent said yes.</summary>
    public Dictionary<string, string>? Saw { get; init; }
    /// <summary>For "useRules": until when it still counts if the PC was off, in milliseconds.</summary>
    public long? Until { get; init; }
    /// <summary>For "useRules": the parent has been asked about every account locking.</summary>
    public bool Confirmed { get; init; }
}

/// <param name="Link">For "invite": the text for the QR code.</param>
public sealed record PhoneResult(string Id, bool Ok, string? Error = null, string? Link = null);

/// <summary>Builds the snapshots sent to phones: only what the app shows, with no file paths.</summary>
public static class PhoneSnapshots
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private const int MaxActivity = 200;
    private const int MaxApps = 600;
    /// <summary>How long the list of websites may be as JSON. Sealed, it has to fit in the relay's 256 KB.</summary>
    private const int MaxSitesLength = 170_000;

    /// <summary>The same for the rules PCs have in common. Part of them can't be left out: the phone has to show all that is different.</summary>
    private const int MaxRulesLength = 190_000;

    /// <summary>A short id for an app, so its file path stays on the PC.</summary>
    public static string AppId(string path) =>
        PhoneCrypto.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant()))[..9]);

    public static object Now(StatusInfo s, LimiterConfig config, string pcName, IEnumerable<PhoneSummary> phones, string phoneId, IEnumerable<PhoneResult> results, Weeks? weeks = null, bool quiet = false, SelfCheckInfo? check = null, DateTimeOffset? at = null, RuleSharing? sharing = null, string? language = null) => new
    {
        pc = pcName,
        // What this phone last said, so that the app can tell when it is in another one now.
        language = language ?? "en",
        child = config.EnforcedUsers.FirstOrDefault() is { Length: > 0 } user ? user.Split('\\').Last() : null,
        enabled = s.Enabled,
        mode = s.Mode,
        until = s.ModeUntil,
        // One app's copies and helpers are unlocked together, so they show once.
        unlocks = s.ActiveOverrides.Where(o => o.Kind == OverrideKind.UnlockItem)
            .Select(o => new { rule = o.RuleId, name = Asks.Short(RuleName(s, o.RuleId)), until = o.Until, same = s.Rules.FirstOrDefault(r => r.Id == o.RuleId)?.Same ?? o.RuleId })
            .GroupBy(u => (u.name.ToLowerInvariant(), u.same)).Select(g => g.OrderBy(u => u.until).First()).Select(u => new { u.rule, u.name, u.until }).ToList(),
        requests = s.PendingRequests.OrderByDescending(r => r.At).Select(r => new { rule = r.RuleId, name = Asks.Short(r.ItemName), minutes = r.Minutes, at = r.At, openUntil = r.OpenUntil }).ToList(),
        // Websites that were looked up, look fine and are blocked. Answered with "setSiteGroup" or "dismissSite".
        questions = s.SiteQuestions.Count == 0 ? null : s.SiteQuestions.Take(20).Select(q => new { site = q.Site, about = Words.In(language, q.About), groupId = q.GroupId, group = q.GroupName }).ToList(),
        groups = s.Groups.Select(g => new { id = g.Id, name = g.Name, limit = g.AlwaysAllowed ? null : s.LimitToday.TryGetValue(g.Id, out var l) ? l : (int?)null, always = g.AlwaysAllowed ? true : (bool?)null, homework = g.InHomework && !g.AlwaysAllowed ? true : (bool?)null, closedInHomework = g.AlwaysAllowed && !g.InHomework ? true : (bool?)null, used = s.UsedToday.GetValueOrDefault(g.Id) / 60 }).ToList(),
        // Websites with a daily limit of their own, and today's revision.
        siteLimits = !s.WebsitesOn || s.SiteLimitsToday.Count == 0 ? null : s.SiteLimitsToday.Where(l => l.LimitMinutes is not null).Select(l => new { name = l.Name, limit = l.LimitMinutes, used = l.UsedSeconds / 60 }).ToList(),
        reward = s.Day?.Reward is { } reward ? new { group = reward.Group, sites = reward.Websites, done = reward.DoneMinutes, of = reward.EarnMinutes, earns = reward.RewardMinutes, ready = reward.ReadyMinutes, all = reward.AllEarned ? true : (bool?)null } : null,
        // When homework mode runs by itself: until when it does now (also under free time), and when it next starts.
        homeworkTimes = s.Homework is { On: true } ? new { until = s.HomeworkTimeUntil, next = s.HomeworkStartsAt } : null,
        // Single apps, websites or website groups have a choice of their own for homework, so the groups don't say it all.
        homeworkChoices = HomeworkRules.HasChoices(config) ? true : (bool?)null,
        // Only when they apply. More time is a "startOverride" of kind UnlockItem with this rule.
        pcHours = s.Enabled && s.PcHours is { On: true } ? new { rule = PcHours.RuleId, allowed = s.PcAllowed, opens = s.PcOpensAt } : null,
        // Always there, so the app knows that this PC can do it.
        parentLock = new { on = s.ParentLock is not null, at = s.ParentLock?.At, by = s.ParentLock?.By, until = s.ParentLock?.Until, opens = s.ParentLock?.Until is null ? null : s.PcOpensAt, canEnd = true },
        pinOff = s.PinOff,
        // Nothing is enforced meanwhile, not even that lock.
        paused = s.MaintenanceUntil is { } paused ? new { until = paused, updating = s.UpdatingTo is not null } : null,
        seriousBlocked = s.SeriousBlocked ? true : (bool?)null,
        closedNow = s.ClosedNow.Select(c => new { name = c.Name, opens = c.OpensAt }).ToList(),
        next = s.Next is { } n ? new { name = n.Name, opens = n.Opens, at = n.At, homework = n.Homework ? true : (bool?)null } : null,
        maxMinutes = Override.MaxMinutes,
        // Always there too. The rules themselves are in a snapshot of their own.
        sharing = new { set = sharing?.Set, pcs = sharing?.With.Select(p => new { id = p.Id, name = p.Name }).ToList() },
        // The phone can set times, limits, rewards and holidays here ("useRules", also without other PCs), and needs to know them in this format.
        settings = SharedRules.Format,
        autoSort = s.AutoSortApps,
        previews = true, // This PC can send pictures of websites ("previewSite").
        pinResetAt = s.PinResetAt,
        pinResetReady = s.PinResetReady,
        // The other ways to change the PC PIN, so a parent notices one they didn't set up.
        pinWays = new { email = s.ParentEmailMasked, word = s.WordSet, authenticator = s.AuthenticatorOn },
        pinAsk = s.PinAsk is { } ask ? new { id = ask.Id, at = ask.At } : null,
        // Someone at the PC wants to make one. "from" is when this phone can allow it, if an older one has to for now.
        accountAsk = s.AccountAsk is { } account0 ? new { id = account0.Id, name = account0.Name, at = account0.At, from = ParentAccounts.MayAllowFrom(phones.ToList(), phoneId ?? "", config.FirstPhoneRemovedAt, at ?? DateTimeOffset.UtcNow) } : null,
        // The parent's own Windows account. "from" is when this phone can set its password, if it can't yet.
        parentAccount = config.ParentAccount is { } account ? new
        {
            name = account.Name, children = account.Children.Select(c => c.Name).ToList(),
            from = phones.FirstOrDefault(p => p.Id == phoneId) is { } me ? ParentAccounts.PhoneWaitsUntil(account, me, at ?? DateTimeOffset.UtcNow) : null,
            resetAt = account.Reset?.ReadyAt, resetReady = account.Reset?.IsOver(at ?? DateTimeOffset.UtcNow) == true ? true : (bool?)null,
        } : null,
        defaultGroup = s.DefaultGroup,
        // Only while learning, when apps on no list stay open whatever defaultGroup says. A phone may end it on a PC that says "early".
        learning = s.Learning is { } l ? new { until = l.Until, finished = l.Finished, early = l.Early, suggestions = l.NeedYou, unknown = l.Unknown, choose = l.Choose } : null,
        version = s.AppVersion,
        // Also tells the app that it can ask this PC to look ("checkForUpdates"). Without the percentage, which would be news every second.
        update = Words.In(language, s.UpdatePercent is null ? s.UpdateStatus : "Downloading a new version…"),
        phones = phones.Select(p => new { id = p.Id, name = p.Name, you = p.Id == phoneId, alerts = p.Alerts, changes = p.ChangeAlerts, week = p.WeekAlerts, away = p.AwayAlerts }).ToList(),
        // What FocusGuard changed by itself and nobody has looked at yet.
        changes = new { count = s.ChangesUnseen, upTo = s.ChangesUpTo },
        // When it was changes every 10 minutes, which isn't news on its own.
        check = check is null ? null : new
        {
            running = !quiet && check.Running, at = quiet ? null : check.Last?.At, summary = Words.In(language, Core.SelfCheck.Summary(check.Last)),
            lines = check.Last is null ? null : Core.SelfCheck.Lines(check.Last).Select(l => new { name = Words.In(language, l.Name), ok = l.Ok, said = Words.In(language, l.Said) }).ToList(),
        },
        // This week changes every minute, so it is left out when only looking whether there is news.
        weeks = weeks is null ? null : new { @this = quiet ? null : Week(weeks.This), last = Week(weeks.Last) },
        results = results.Select(r => r.Error is null ? r : r with { Error = Words.In(language, r.Error) }).ToList(),
    };

    private static object Week(WeekSummary w) => new
    {
        from = w.From,
        to = w.To,
        timeFrom = w.TimeFrom,
        groups = w.Groups.Select(g => new { name = g.Name, minutes = g.Minutes }).ToList(),
        appsClosed = w.AppsClosed,
        sitesClosed = w.SitesClosed,
        apps = w.Apps.Select(a => new { name = a.Name, times = a.Times }).ToList(),
        asked = w.Asked,
        allowed = w.Allowed,
        declined = w.Declined,
    };

    public static object Apps(StatusInfo s) => new
    {
        apps = s.SeenApps.Take(MaxApps).Select(a => new
        {
            id = AppId(a.Path),
            name = a.DisplayName,
            exe = a.ExeName,
            group = a.Group,
            groupId = a.GroupId,
            isNew = a.IsUnsorted ? true : (bool?)null,
            homework = a.InHomework ? true : (bool?)null,
        }).ToList(),
        rules = s.Rules.Where(r => !s.NeverCloses(r) && (r.Kind != RuleKind.Site || s.WebsitesOn)).Select(r => new { id = r.Id, name = r.Name, kind = r.Kind, groupId = r.Group == Group.Scheduled ? r.GroupId : null, same = r.Same })
            .Concat(s.OnlyLimited().Select(l => new { id = l.RuleId, name = l.Name, kind = RuleKind.Site, groupId = (string?)null, same = (string?)null })).ToList(),
    };

    /// <summary>The Websites page. Leaves out visits, which would mean sending the whole list again each time a page is opened.</summary>
    public static object Sites(StatusInfo s, string? language = null)
    {
        var room = MaxSitesLength;
        // Sites with a rule first, then the ones opened most recently, in case the list is too long.
        var sites = s.Sites.OrderBy(x => x.RuleId is null).ThenByDescending(x => x.RuleId is null ? x.LastSeen : null).Select(x => new
        {
            site = x.Site,
            name = x.Name,
            domains = string.Join(", ", x.Domains) is var all && all == x.Name ? null : all.Length <= 200 ? all : all[..199] + "…",
            group = x.Group,
            groupId = x.GroupId,
            rule = x.RuleId,
            list = x.ListName is { } inList ? Words.In(language, inList) : null,
            homework = x.InHomework ? true : (bool?)null,
        }).TakeWhile(x => (room -= JsonSerializer.Serialize(x, Json).Length + 1) > 0).OrderBy(x => x.site, StringComparer.Ordinal).ToList();
        return new
        {
            on = s.WebsitesOn,
            defaultGroup = s.SiteDefaultGroup,
            problem = s.SiteListsProblem is { } problem ? Words.In(language, problem) : null,
            // Browsers the rules don't work in that the parent has allowed, to mention before turning the rules on.
            otherBrowsers = Browsers.AllowedOthers(s.SeenApps),
            otherBrowsersBlocked = s.OtherBrowsersBlocked,
            // The rules work in Firefox too.
            firefox = FirefoxRules.Ready,
            lists = s.SiteLists.Select(l => new { site = l.Id, name = Words.In(language, l.Name), group = l.Group, groupId = l.GroupId, count = l.Count, homework = l.InHomework ? true : (bool?)null, serious = SiteListGroups.FromId(l.Id)?.Serious == true ? true : (bool?)null }).ToList(),
            sites,
        };
    }

    /// <summary>The rules of this PC, whole, so that the phone can show and change them, and compare them with those of others itself.</summary>
    /// <param name="sharing">Null when this PC has rules of its own.</param>
    /// <param name="locks">Every account on this PC, if account hours would lock all of them.</param>
    public static object Rules(RuleSharing? sharing, LimiterConfig config, List<string>? locks = null)
    {
        var rules = new { set = sharing?.Set, format = SharedRules.Format, changed = sharing?.Changed, prints = SharedRules.Fingerprints(config), parts = SharedRules.Read(config), locks };
        return JsonSerializer.SerializeToUtf8Bytes(rules, Json).Length <= MaxRulesLength ? rules : new { set = sharing?.Set, format = SharedRules.Format, tooBig = true };
    }

    public static object Activity(IEnumerable<ActivityEntry> entries, StatusInfo s, LimiterConfig config, string? language = null)
    {
        var closed = new ClosedItems(s, config);
        return new { items = entries.Take(MaxActivity).Select(e => Entry(e, closed.Find(e), language)).ToList() };
    }

    private static object Entry(ActivityEntry e, ClosedItems.Item? item, string? language) => new
    {
        at = e.At, kind = e.Kind, name = Asks.Short(e.ItemName), detail = e.Detail, undo = e.CanUndo ? e.RuleId : null, notThis = e.CanUndo && e.NotThis is { } not ? Words.In(language, not) : null,
        // The same in the language of the phone. The app shows these, and goes by the ones above, which are always in English.
        shownName = e.Kind is ActivityType.Visited or ActivityType.Searched ? null : Shown(Asks.Short(e.ItemName), language), shownDetail = Shown(e.Detail, language),
        // For something that was closed: what to unlock to allow it, or that it opens anyway by now, or that it isn't certain.
        rule = item?.RuleId, ruleName = item?.Name is { } name && Asks.Short(name) is var allows && allows != Asks.Short(e.ItemName) ? allows : null,
        open = item is { Open: true } ? true : (bool?)null, unsure = item is { Unsure: true } ? true : (bool?)null,
    };

    private static string? Shown(string? text, string? language) => text is not null && Words.In(language, text) is var words && words != text ? words : null;

    private static string RuleName(StatusInfo s, string? ruleId)
    {
        if (s.Rules.FirstOrDefault(r => r.Id == ruleId) is { } rule) return rule.Name;
        if (ruleId == PcHours.RuleId) return PcHours.MoreTime;
        if (SiteNames.FromId(ruleId) is { } site) return SiteNames.Display(site);
        if (Rewards.NameOf(s.Groups, ruleId) is { } earned) return earned;
        if (ruleId is null || ruleId == RuleEngine.UnlistedRuleId || !RuleEngine.IsUnlisted(ruleId)) return "Other apps and sites";
        // One app on no list: the name it gives itself, or its file name.
        var exe = ruleId[(RuleEngine.UnlistedRuleId.Length + 1)..];
        var seen = s.SeenApps.Where(a => string.Equals(a.ExeName, exe, StringComparison.OrdinalIgnoreCase)).MaxBy(a => a.LastSeen);
        return seen?.DisplayName is { Length: > 0 } name ? name : Path.GetFileNameWithoutExtension(exe);
    }
}
