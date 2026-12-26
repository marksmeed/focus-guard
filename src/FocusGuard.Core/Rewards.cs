namespace FocusGuard.Core;

/// <summary>Extra time a child can earn by revising: so long on the chosen websites gives so long in an app group.</summary>
public sealed record RewardPlan
{
    public bool On { get; init; }
    /// <summary>The websites that count, such as "go4schools.com".</summary>
    public List<string> Sites { get; init; } = new();
    public int EarnMinutes { get; init; } = 60;
    public int RewardMinutes { get; init; } = 20;
    /// <summary>The most extra time that can be earned in one day.</summary>
    public int MaxMinutesADay { get; init; } = 60;
    /// <summary>The app group the extra time is for.</summary>
    public string GroupId { get; init; } = "";
    /// <summary>The time is the child's as soon as it is earned. Off, the usual, means that a parent says yes to each one.</summary>
    public bool Automatic { get; init; }
}

/// <summary>What has been earned.</summary>
public sealed record RewardState
{
    /// <summary>The day that <see cref="Given"/> and <see cref="GivenMinutes"/> are about, as yyyy-MM-dd.</summary>
    public string Day { get; init; } = "";
    /// <summary>How many rewards were earned that day, whatever a parent said to them.</summary>
    public int Given { get; init; }
    public int GivenMinutes { get; init; }
    /// <summary>Extra time that is the child's to start. It can be kept until the end of the day after <see cref="ReadyDay"/>.</summary>
    public int ReadyMinutes { get; init; }
    public string ReadyDay { get; init; } = "";
}

/// <summary>Everything rewards are worked out from, as it is kept beside the protected settings.</summary>
/// <param name="Day">The day that <paramref name="Seconds"/> of revision are about, as yyyy-MM-dd.</param>
/// <param name="Waiting">The requests a parent hasn't answered yet.</param>
public sealed record RewardRecord(RewardState Reward, string Day, int Seconds, List<TimeRequest> Waiting);

/// <summary>The rewards as the child sees them.</summary>
/// <param name="DoneMinutes">Minutes done towards the next reward.</param>
/// <param name="WaitingMinutes">Extra time a parent hasn't answered yet.</param>
/// <param name="ReadyMinutes">Extra time that can be started.</param>
/// <param name="CanStart">Nothing stands in the way of starting it now.</param>
/// <param name="AllEarned">Everything that can be earned today has been.</param>
/// <param name="Until">When the extra time running now ends, such as "17:20", or null.</param>
public sealed record RewardCard(string Group, string Websites, int EarnMinutes, int RewardMinutes, int DoneMinutes, int WaitingMinutes, int ReadyMinutes, bool CanStart, bool AllEarned, string? Until, string Title, string Detail);

/// <summary>A website, or several that belong together, that a parent can choose for rewards.</summary>
public sealed record RewardWebsite(string Name, IReadOnlyList<string> Sites);

/// <summary>
/// Counting revision and giving extra time for it. Only the time is counted: nothing is read from the websites themselves.
/// Pure logic, so it is fully unit tested.
/// </summary>
public static class Rewards
{
    public const int MostSites = 20;
    /// <summary>What today's revision is counted under, beside the app groups (see <see cref="GroupUsage.Seconds"/>).</summary>
    public const string UsageKey = "*revision*";
    /// <summary>What <see cref="Override.Source"/> says for extra time the child started.</summary>
    public const string Source = "reward";

    private const string RequestPrefix = "reward:", GroupPrefix = "group:";

    /// <summary>The id of a request to allow a reward, e.g. "reward:games".</summary>
    public static string RequestId(string groupId) => RequestPrefix + groupId;
    public static bool IsRequest(string? ruleId) => ruleId?.StartsWith(RequestPrefix, StringComparison.Ordinal) == true;

    /// <summary>The id of an unlock that opens a whole app group, e.g. "group:games".</summary>
    public static string UnlockId(string groupId) => GroupPrefix + groupId;
    public static string? GroupFromUnlock(string? ruleId) => ruleId?.StartsWith(GroupPrefix, StringComparison.Ordinal) == true ? ruleId[GroupPrefix.Length..] : null;

    /// <summary>The websites offered to a parent. Any other can be typed in.</summary>
    public static readonly IReadOnlyList<RewardWebsite> Websites = new RewardWebsite[]
    {
        new("GO 4 Schools", new[] { "go4schools.com" }),
        new("Sparx", new[] { "sparx-learning.com", "sparxmaths.uk", "sparxmaths.com", "sparxreader.com", "sparxscience.com", "sparxhomework.uk", "sparx.co.uk" }),
    };

    /// <summary>What a reward id is called, or null for any other id.</summary>
    public static string? NameOf(IEnumerable<AppGroup> groups, string? ruleId)
    {
        var id = IsRequest(ruleId) ? ruleId![RequestPrefix.Length..] : GroupFromUnlock(ruleId);
        return id is null ? null : groups.FirstOrDefault(g => g.Id == id)?.Name ?? "Extra time";
    }

    /// <summary>The plan and its group while revision counts, or null. It needs the website rules, because they notice which website is open.</summary>
    public static (RewardPlan Plan, AppGroup Group)? Active(LimiterConfig config) =>
        config is { Enabled: true, WebsitesOn: true, Rewards: { On: true } plan } && config.Groups.FirstOrDefault(g => g.Id == plan.GroupId) is { AlwaysAllowed: false } group ? (plan, group) : null;

    /// <summary>Whether time on this page counts.</summary>
    public static bool Counts(RewardPlan plan, string page)
    {
        var host = SiteNames.HostOf(page);
        return plan.Sites.Any(s => SiteNames.HostOf(s) is var site && SiteNames.IsUnder(RuleEngine.NormalizeHost(host), site) && RuleEngine.IsPathUnder(page[host.Length..], s[site.Length..]));
    }

    /// <summary>What to keep safe, or null when nothing has been earned or counted.</summary>
    public static RewardRecord? Keep(LimiterState state)
    {
        var record = new RewardRecord(state.Reward, state.Usage.Day, state.Usage.Seconds.GetValueOrDefault(UsageKey), state.PendingRequests.Where(r => IsRequest(r.RuleId)).ToList());
        return record is { Seconds: 0, Waiting.Count: 0 } && record.Reward == new RewardState() ? null : record;
    }

    /// <summary>The state with its rewards as they were kept, whatever it says about them itself.</summary>
    public static LimiterState Restore(LimiterState state, RewardRecord? kept)
    {
        var usage = WithoutRevision(state.Usage);
        if (kept is { Seconds: > 0 } && (usage.Day == kept.Day || usage.Day.Length == 0))
            usage = new GroupUsage { Day = kept.Day, Seconds = new(usage.Seconds) { [UsageKey] = kept.Seconds } };
        return state with
        {
            Reward = kept?.Reward ?? new(), Usage = usage,
            PendingRequests = state.PendingRequests.Where(r => !IsRequest(r.RuleId)).Concat(kept?.Waiting ?? new()).ToList(),
        };
    }

    /// <summary>The time used, without the revision.</summary>
    public static GroupUsage WithoutRevision(GroupUsage usage) =>
        usage.Seconds.ContainsKey(UsageKey) ? usage with { Seconds = usage.Seconds.Where(s => s.Key != UsageKey).ToDictionary(s => s.Key, s => s.Value) } : usage;

    /// <summary>Checks and saves a parent's choices. Throws an <see cref="ArgumentException"/> with what to tell them.</summary>
    public static LimiterConfig Save(LimiterConfig config, RewardPlan plan)
    {
        var sites = new List<string>();
        foreach (var typed in plan.Sites.Where(s => !string.IsNullOrWhiteSpace(s)))
        {
            // Part of a website stays that part: the rest of bbc.co.uk isn't revision because Bitesize is.
            var host = SiteNames.FromAddress(typed) ?? throw new ArgumentException($"“{typed.Trim()}” isn’t a website. Type one such as bbc.co.uk.");
            var key = SiteNames.Key(typed);
            var site = key.Contains('/') ? host + key[key.IndexOf('/')..] : host;
            if (site.Length > 300) throw new ArgumentException("That address is too long. Type only the start of it.");
            if (!sites.Contains(site)) sites.Add(site);
        }
        if (sites.Count > MostSites) throw new ArgumentException($"Choose up to {MostSites} websites.");
        if (plan.EarnMinutes is < 5 or > 8 * 60) throw new ArgumentException("Choose between 5 minutes and 8 hours of revision.");
        if (plan.RewardMinutes is < 1 or > 4 * 60) throw new ArgumentException("Choose between 1 minute and 4 hours of extra time.");
        if (plan.MaxMinutesADay is < 1 or > 12 * 60) throw new ArgumentException("Choose up to 12 hours for the most in a day.");
        if (plan.On)
        {
            if (sites.Count == 0) throw new ArgumentException("Choose at least one website that counts as revision.");
            if (plan.MaxMinutesADay < plan.RewardMinutes) throw new ArgumentException("The most in a day is less than one reward.");
            if (config.Groups.FirstOrDefault(g => g.Id == plan.GroupId) is not { } group) throw new ArgumentException("Choose what the extra time is for.");
            if (group.AlwaysAllowed) throw new ArgumentException($"{group.Name} is always allowed, so extra time wouldn’t change anything. Choose another group.");
        }
        return config with { Rewards = plan with { Sites = sites } };
    }

    /// <summary>After the plan changes, a reward that is waiting for a parent follows it: to another group, or away when rewards are off.</summary>
    public static LimiterState Refit(LimiterConfig config, LimiterState state)
    {
        if (!state.PendingRequests.Any(r => IsRequest(r.RuleId))) return state;
        var active = Active(config);
        return state with
        {
            PendingRequests = state.PendingRequests.Where(r => active is not null || !IsRequest(r.RuleId))
                .Select(r => IsRequest(r.RuleId) && active is var (_, group) ? r with { RuleId = RequestId(group.Id), ItemName = RequestName(group, r.Minutes / active.Value.Plan.RewardMinutes, active.Value.Plan) } : r).ToList(),
        };
    }

    /// <summary>What the Activity page calls it.</summary>
    public static string ActivityName(AppGroup group) => $"Extra time for {group.Name}";

    private static string RequestName(AppGroup group, int times, RewardPlan plan) => $"{group.Name} for {ActivityLog.Duration(plan.EarnMinutes * Math.Max(1, times))} of revision";

    /// <summary>Gives what has been earned since the last look. Returns the minutes, or 0 for nothing new.</summary>
    public static (LimiterState State, int Minutes) Earn(LimiterConfig config, LimiterState state, RuleEngine engine, DateTimeOffset now)
    {
        if (Active(config) is not var (plan, group)) return (state, 0);
        var day = engine.DayKey(now);
        var soFar = state.Reward.Day == day ? state.Reward : state.Reward with { Day = day, Given = 0, GivenMinutes = 0 };
        var more = Math.Min(engine.UsedSeconds(UsageKey, now) / (plan.EarnMinutes * 60) - soFar.Given, (plan.MaxMinutesADay - soFar.GivenMinutes) / plan.RewardMinutes);
        if (more <= 0) return (state, 0);
        var minutes = more * plan.RewardMinutes;
        state = state with { Reward = soFar with { Given = soFar.Given + more, GivenMinutes = soFar.GivenMinutes + minutes } };
        if (plan.Automatic) return (AddReady(state, engine, minutes, now), minutes);
        // One a parent hasn't answered yet grows, so there is only ever one to answer.
        var id = RequestId(group.Id);
        var waiting = state.PendingRequests.Where(r => r.RuleId == id).Sum(r => r.Minutes);
        return (state with { PendingRequests = state.PendingRequests.Where(r => r.RuleId != id)
            .Append(new TimeRequest(now, id, RequestName(group, waiting / plan.RewardMinutes + more, plan), waiting + minutes)).ToList() }, minutes);
    }

    /// <summary>A parent said yes: the time is the child's to start.</summary>
    public static LimiterState AddReady(LimiterState state, RuleEngine engine, int minutes, DateTimeOffset now) =>
        state with { Reward = state.Reward with { ReadyMinutes = Math.Min(Override.MaxMinutes, Ready(state, engine, now) + minutes), ReadyDay = engine.DayKey(now) } };

    /// <summary>Extra time that can still be started. It is kept until the end of the next day.</summary>
    public static int Ready(LimiterState state, RuleEngine engine, DateTimeOffset now) =>
        state.Reward.ReadyDay is { Length: > 0 } day && (day == engine.DayKey(now) || day == engine.DayKey(now.AddDays(-1))) ? state.Reward.ReadyMinutes : 0;

    /// <summary>How long a reward waits for a parent: longer than other requests, because it was earned.</summary>
    public static readonly TimeSpan RequestLife = TimeSpan.FromHours(36);

    /// <summary>
    /// The child starts their extra time. It stops when homework mode or the end of the account's hours would close things, and
    /// what is left is kept. Throws an <see cref="ArgumentException"/> with what to tell the child.
    /// </summary>
    public static (LimiterState State, AppGroup Group, int Minutes) Start(LimiterConfig config, LimiterState state, RuleEngine engine, DateTimeOffset now)
    {
        if (Active(config) is not var (_, group) || Ready(state, engine, now) is not (> 0 and var ready)) throw new ArgumentException("There is no extra time to start.");
        if (WhyNot(config, state, engine, group, now) is { } why) throw new ArgumentException(why);
        var id = UnlockId(group.Id);
        var from = state.Overrides.Where(o => o.Kind == OverrideKind.UnlockItem && o.RuleId == id && o.Until > now).Select(o => o.Until).Append(now).Max();
        var until = new[] { from.AddMinutes(ready), engine.HomeworkStartsAt(now), engine.PcAllowedUntil(now, TimeSpan.FromDays(2)) }.OfType<DateTimeOffset>().Min();
        var minutes = (int)Math.Ceiling((until - from).TotalMinutes);
        if (minutes <= 0) throw new ArgumentException("There is no time for it before things close. Keep it for later.");
        return (state with
        {
            Overrides = state.Overrides.Where(o => o.RuleId != id).Append(new Override { Kind = OverrideKind.UnlockItem, RuleId = id, Until = until, Source = Source }).ToList(),
            Reward = state.Reward with { ReadyMinutes = ready - minutes },
        }, group, minutes);
    }

    /// <summary>With this long or less before the group closes, the extra time can already be started, so nothing has to close in between.</summary>
    private static readonly TimeSpan NearlyClosed = TimeSpan.FromMinutes(5);

    /// <summary>The group is open anyway, and so is every website in it, so extra time would be wasted.</summary>
    private static bool OpenAnyway(LimiterConfig config, LimiterState state, RuleEngine engine, AppGroup group, DateTimeOffset now) =>
        engine.IsInSchedule(group.Schedule, now) && engine.IsInSchedule(group.Schedule, now + NearlyClosed)
        && !(engine.LimitToday(group, now) is { } most && engine.UsedSeconds(group.Id, now) + NearlyClosed.TotalSeconds >= most * 60)
        && !state.Overrides.Any(o => o.Until > now && o.RuleId == UnlockId(group.Id))
        && !config.SiteLimits.Any(l => engine.IsUsedUp(l, now) && engine.RuleForSite(l.Site)?.GroupId == group.Id);

    private static string? WhyNot(LimiterConfig config, LimiterState state, RuleEngine engine, AppGroup group, DateTimeOffset now) => engine.ActiveMode(now)?.Kind switch
    {
        OverrideKind.HomeworkMode => "Homework mode is on. You can start it after that.",
        OverrideKind.FreeTime => "It’s free time now, so you can keep it for later.",
        _ when !engine.PcAllowed(now) => "This account can’t be used right now. You can start it later.",
        _ => OpenAnyway(config, state, engine, group, now) ? $"{group.Name} can be used now anyway, so keep this for later." : null,
    };

    /// <summary>The names of the websites that count, e.g. "GO 4 Schools and Sparx".</summary>
    public static string Names(RewardPlan plan)
    {
        var known = Websites.Where(w => w.Sites.Any(plan.Sites.Contains)).ToList();
        return ModeLine.List(known.Select(w => w.Name).Concat(plan.Sites.Where(s => !known.Any(w => w.Sites.Contains(s))).Select(SiteNames.Display)).DefaultIfEmpty("").ToList());
    }

    /// <summary>What the child's page shows. Null while there are no rewards.</summary>
    /// <param name="time">Writes a time of day the way the page does.</param>
    public static RewardCard? Card(LimiterConfig config, LimiterState state, RuleEngine engine, DateTimeOffset now, Func<DateTimeOffset, string> time)
    {
        if (Active(config) is not var (plan, group)) return null;
        var today = state.Reward.Day == engine.DayKey(now) ? state.Reward : new RewardState();
        var all = today.GivenMinutes + plan.RewardMinutes > plan.MaxMinutesADay;
        var done = all ? 0 : Math.Clamp(engine.UsedSeconds(UsageKey, now) / 60 - today.Given * plan.EarnMinutes, 0, plan.EarnMinutes);
        var waiting = state.PendingRequests.Where(r => r.RuleId == RequestId(group.Id)).Sum(r => r.Minutes);
        var ready = Ready(state, engine, now);
        var running = state.Overrides.LastOrDefault(o => o.Until > now && o.Kind == OverrideKind.UnlockItem && o.RuleId == UnlockId(group.Id))?.Until;
        var why = ready > 0 ? WhyNot(config, state, engine, group, now) : null;
        var next = $"{ActivityLog.Duration(plan.EarnMinutes)} on {Names(plan)} earns {ActivityLog.Duration(plan.RewardMinutes)} of {group.Name}.";
        var (title, detail) =
            running is { } until ? ($"{group.Name} until {time(until)}", ready > 0 ? $"You have {ActivityLog.Duration(ready)} more to use." : "This is the extra time you earned.")
            : ready > 0 ? ($"{ActivityLog.Duration(ready)} of {group.Name} earned", why ?? "Start it when you like, today or tomorrow. It can’t be paused.")
            : waiting > 0 ? ($"{ActivityLog.Duration(waiting)} of {group.Name} earned", "Your parent has been asked to say yes.")
            : all ? ("Well done", "You have earned all of today’s extra time.")
            : ($"{done} of {plan.EarnMinutes} minutes done", next);
        return new RewardCard(group.Name, Names(plan), plan.EarnMinutes, plan.RewardMinutes, done, waiting, ready, ready > 0 && why is null, all, running is { } end ? time(end) : null, title, detail);
    }
}
