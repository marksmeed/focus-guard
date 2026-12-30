using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FocusGuard.Core;

/// <summary>Another PC with the same rules as this one.</summary>
public sealed record SharedPc(string Id, string Name);

/// <summary>What this PC keeps about having the same rules as others (see "One set of rules" in docs/phone-link.md).</summary>
public sealed record RuleSharing
{
    /// <summary>The same on every PC that has these rules.</summary>
    public string Set { get; init; } = "";
    /// <summary>The others.</summary>
    public List<SharedPc> With { get; init; } = new();
    /// <summary>A fingerprint of each part as a parent's phone last left it or it was last noticed, to see a change made at this PC.</summary>
    public Dictionary<string, string> Seen { get; init; } = new();
    public int SitesEdition { get; init; }
    /// <summary>What <see cref="Seen"/> was made with (<see cref="SharedRules.Format"/>).</summary>
    public int Format { get; init; }
    /// <summary>Parts changed at this PC that no parent has yet used on the others or put back, and since when.</summary>
    public Dictionary<string, DateTimeOffset> Changed { get; init; } = new();
    /// <summary>Set until the phones have been told of the last of those.</summary>
    public DateTimeOffset? ToTell { get; init; }
}

/// <summary>
/// The rules that a child's PCs can have in common: the times of the app groups, websites, homework times, account hours and
/// holidays. Which of its apps are in which group stays with each PC, because each has its own apps, and so does the time used.
/// PCs never talk to each other: a parent's phone carries the rules, after showing what changes.
/// </summary>
public static class SharedRules
{
    /// <summary>A PC refuses rules in a format it doesn't know, instead of using half of them. Raise it, and FORMAT in phone/rules.js,
    /// when anything in the shared records changes: a test fails until then.</summary>
    public const int Format = 1;
    /// <summary>The other PCs one PC can share with.</summary>
    public const int MostPcs = 9;
    public const string Groups = "groups", Websites = "websites", Limits = "siteLimits", RevisionRewards = "rewards",
        Hours = "hours", Homework = "homework", Holidays = "holidays", Notice = "notice";

    /// <summary>In the order they are used: the rest can name a group.</summary>
    public static readonly IReadOnlyList<string> Parts = new[] { Groups, Websites, Limits, RevisionRewards, Hours, Homework, Holidays, Notice };

    /// <summary>The settings that go with the parts. A test fails when a new setting is neither here nor known to stay on the PC.</summary>
    public static readonly IReadOnlySet<string> Settings = new HashSet<string>
    {
        nameof(LimiterConfig.Groups), nameof(LimiterConfig.WebsitesOn), nameof(LimiterConfig.SiteDefaultGroup), nameof(LimiterConfig.SiteLists), nameof(LimiterConfig.SitesEdition),
        nameof(LimiterConfig.SafeSearchOn), nameof(LimiterConfig.NoAiAnswersOn), nameof(LimiterConfig.BrowserGamesOff), nameof(LimiterConfig.OtherBrowsersBlocked),
        nameof(LimiterConfig.SiteLimits), nameof(LimiterConfig.Rewards), nameof(LimiterConfig.PcHours), nameof(LimiterConfig.Homework), nameof(LimiterConfig.SpecialDays), nameof(LimiterConfig.ClosingNotice),
        nameof(LimiterConfig.Rules), // Only websites.
    };

    private const int MostGroups = 60, MostWindows = 400, LongestName = 100;
    /// <summary>Unpacked. Far more than 500 websites take.</summary>
    private const int MostBytes = 1_000_000;

    // Anything unknown means that the other PC has a newer version, whose rules this one can't be sure to understand.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    private sealed record SiteEntry(string Id, string Name, List<string> Domains, Group Group, string? GroupId, bool? AllowInHomework, bool AutoSorted);
    private sealed record SitesPart(bool On, Group Unsorted, List<SiteEntry> Sites, List<SiteListChoice> Lists, int Edition, bool? OtherBrowsersBlocked, bool SafeSearch, bool NoAiAnswers, bool BrowserGamesOff);
    private sealed record Bundle(int Format, Dictionary<string, JsonElement> Parts);

    /// <summary>"Homework times and holidays".</summary>
    public static string Names(IEnumerable<string> parts)
    {
        var names = Parts.Where(parts.Contains).Select(p => p switch
        {
            Groups => "times for app groups", Websites => "website rules", Limits => "daily limits for websites", RevisionRewards => "extra time for revision",
            Hours => "account hours", Homework => "homework times", Holidays => "holidays", _ => "the warning before closing",
        }).ToList();
        if (names.Count == 0) return "";
        var text = names.Count == 1 ? names[0] : $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}";
        return char.ToUpperInvariant(text[0]) + text[1..];
    }

    // ---------- What this PC has ----------

    /// <summary>Every part as this PC has it, for a phone to compare.</summary>
    public static Dictionary<string, JsonElement> Read(LimiterConfig config)
    {
        config = Settled(config);
        return Parts.ToDictionary(p => p, p => p switch
        {
            Groups => Element(config.Groups),
            Websites => Element(new SitesPart(config.WebsitesOn, config.SiteDefaultGroup,
                config.Rules.Where(r => r.Kind == RuleKind.Site).Select(r => new SiteEntry(r.Id, r.Name, r.Domains, r.Group, r.GroupId, r.AllowInHomework, r.AutoSorted)).ToList(),
                config.SiteLists, config.SitesEdition, config.OtherBrowsersBlocked, config.SafeSearchOn, config.NoAiAnswersOn, config.BrowserGamesOff)),
            Limits => Element(config.SiteLimits),
            RevisionRewards => Element(config.Rewards),
            Hours => Element(config.PcHours),
            Homework => Element(config.Homework),
            Holidays => Element(config.SpecialDays),
            _ => Element(config.ClosingNotice),
        });
    }

    /// <summary>What names a group that is gone, as it works anyway: blocked, and no extra time. So another PC never gets a group's id without the group.</summary>
    private static LimiterConfig Settled(LimiterConfig config)
    {
        bool Gone(Group group, string? id) => group == Group.Scheduled && !config.Groups.Any(g => g.Id == id);
        return config with
        {
            Rules = config.Rules.Select(r => Gone(r.Group, r.GroupId) ? r with { Group = Group.Blocked, GroupId = null } : r).ToList(),
            SiteLists = config.SiteLists.Select(l => Gone(l.Group, l.GroupId) ? l with { Group = Group.Blocked, GroupId = null } : l).ToList(),
            Rewards = config.Rewards is { On: true } plan && !config.Groups.Any(g => g.Id == plan.GroupId && !g.AlwaysAllowed) ? plan with { On = false } : config.Rewards,
        };
    }

    private static JsonElement Element<T>(T value) => JsonSerializer.SerializeToElement(value, Json);

    /// <summary>Of every part, as <see cref="Read"/> gives them.</summary>
    public static Dictionary<string, string> Fingerprints(LimiterConfig config) =>
        Read(config).ToDictionary(p => p.Key, p => PhoneCrypto.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(p.Value.GetRawText()))[..16]));

    /// <summary>What it looks like when a parent's phone has just put these PCs together.</summary>
    public static RuleSharing Start(string set, List<SharedPc> with, LimiterConfig config) => new() { Set = set, With = with, Seen = Fingerprints(config), SitesEdition = config.SitesEdition, Format = Format };

    /// <summary>Notes what was changed at this PC since the last look. The same instance when nothing was.</summary>
    public static RuleSharing Look(RuleSharing sharing, LimiterConfig config, DateTimeOffset now)
    {
        var prints = Fingerprints(config);
        // An update changed how rules are written down, not the rules.
        if (sharing.Format != Format) return sharing with { Seen = prints, SitesEdition = config.SitesEdition, Format = Format };
        var parts = Parts.Where(p => sharing.Seen.GetValueOrDefault(p) != prints[p]).ToList();
        if (parts.Count == 0) return sharing;
        // A new version of FocusGuard brings websites of its own. The other PCs get those with the same version, so no parent is asked.
        if (config.SitesEdition > sharing.SitesEdition) parts.Remove(Websites);
        var next = sharing with { Seen = prints, SitesEdition = config.SitesEdition };
        if (parts.Count == 0) return next;
        var changed = new Dictionary<string, DateTimeOffset>(sharing.Changed);
        foreach (var part in parts) changed[part] = now;
        return next with { Changed = changed, ToTell = now };
    }

    /// <summary>After a parent's phone changed something here, which is no news to the parent.</summary>
    /// <param name="settled">Parts the phone has just sent, so whatever was changed here before is dealt with.</param>
    public static RuleSharing Settle(RuleSharing sharing, LimiterConfig config, IEnumerable<string> settled)
    {
        var changed = sharing.Changed.Where(c => !settled.Contains(c.Key)).ToDictionary(c => c.Key, c => c.Value);
        return sharing with { Seen = Fingerprints(config), SitesEdition = config.SitesEdition, Changed = changed, ToTell = changed.Count == 0 ? null : sharing.ToTell };
    }

    // ---------- What a phone sends ----------

    /// <summary>Unpacks what a phone sent: gzip in base64url. Throws an <see cref="ArgumentException"/> with what to tell the parent.</summary>
    public static Dictionary<string, JsonElement> Unpack(string packed)
    {
        try
        {
            using var zip = new GZipStream(new MemoryStream(PhoneCrypto.Decode(packed)), CompressionMode.Decompress);
            using var plain = new MemoryStream();
            var buffer = ArrayPool<byte>.Shared.Rent(16_384);
            for (int read; (read = zip.Read(buffer)) > 0;)
            {
                if (plain.Length + read > MostBytes) throw new InvalidDataException("Too long.");
                plain.Write(buffer, 0, read);
            }
            ArrayPool<byte>.Shared.Return(buffer);
            var bundle = JsonSerializer.Deserialize<Bundle>(plain.ToArray(), Json);
            if (bundle?.Format != Format) throw new ArgumentException(Newer);
            if (bundle.Parts is not { Count: > 0 } parts) throw new InvalidDataException("Empty.");
            if (parts.Keys.Any(k => !Parts.Contains(k))) throw new ArgumentException(Newer);
            return parts;
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or JsonException)
        {
            throw new ArgumentException("The rules didn't arrive in one piece. Try again.", ex);
        }
    }

    private const string NoGroup = "Some of these rules are for an app group that isn't on this PC, so nothing was changed. Look at what's different again.";
    private const string Newer = "Your PCs have different versions of FocusCollie. Nothing was changed. Update them, then try again.";

    /// <summary>
    /// The settings with these parts in place of this PC's own. All of them or, with an <see cref="ArgumentException"/> that says
    /// what to tell the parent, none.
    /// </summary>
    /// <param name="saw">The fingerprints of what the parent saw being replaced. A yes from before a newer change here, made with
    /// the PIN or on another phone, mustn't undo that.</param>
    public static LimiterConfig Use(LimiterConfig config, IReadOnlyDictionary<string, JsonElement> parts, IReadOnlyDictionary<string, string> saw)
    {
        var prints = Fingerprints(config);
        if (parts.Keys.Any(p => saw.GetValueOrDefault(p) != prints.GetValueOrDefault(p))) throw new ArgumentException("The rules on this PC were changed since you looked, so nothing was replaced. Look at what's different again.");
        config = AppGroups.Ensure(config);
        foreach (var part in Parts.Where(parts.ContainsKey))
        {
            try { config = Use(config, part, parts[part]); }
            catch (JsonException ex) { throw new ArgumentException(Newer, ex); }
            catch (Exception ex) when (ex is InvalidDataException or NullReferenceException or ArgumentNullException) { throw new ArgumentException($"{Names(new[] { part })} couldn't be used on this PC. Nothing was changed.", ex); }
        }
        return config;
    }

    private static LimiterConfig Use(LimiterConfig config, string part, JsonElement value)
    {
        switch (part)
        {
            case Groups:
                return UseGroups(config, Get<List<AppGroup>>(value));
            case Websites:
                return UseSites(config, Get<SitesPart>(value));
            case Limits:
                var limits = Get<List<SiteLimit>>(value);
                Check(limits.Count <= Core.SiteLimits.Most && limits.All(l => l is not null && IsName(l.Name) && IsSite(l.Site) && IsLimit(l.DailyLimitMinutes) && IsLimit(l.WeekendLimitMinutes)));
                Check(limits.Select(l => l.Site).Distinct().Count() == limits.Count);
                return config with { SiteLimits = limits };
            case RevisionRewards:
                if (value.ValueKind == JsonValueKind.Null) return config with { Rewards = null };
                var plan = Get<RewardPlan>(value);
                Check(plan.Sites is not null && plan.Sites.All(s => s is not null) && plan.GroupId is not null);
                if (plan.On && !config.Groups.Any(g => g.Id == plan.GroupId)) throw new ArgumentException(NoGroup);
                return Rewards.Save(config, plan);
            case Hours:
                if (value.ValueKind == JsonValueKind.Null) return config with { PcHours = null };
                var hours = Get<PcHours>(value);
                CheckTimes(hours.Schedule);
                return PcHours.Save(config, hours);
            case Homework:
                if (value.ValueKind == JsonValueKind.Null) return config with { Homework = null };
                var times = Get<HomeworkTimes>(value);
                CheckTimes(times.Schedule);
                return HomeworkTimes.Save(config, times);
            case Holidays:
                var days = Get<List<SpecialDay>>(value);
                Check(days.Count <= SpecialDays.Most && days.All(d => d is not null && IsName(d.Id) && IsName(d.Name) && d.To >= d.From && d.To.DayNumber - d.From.DayNumber < SpecialDays.MaxLength));
                Check(days.Select(d => d.Id).Distinct().Count() == days.Count);
                return config with { SpecialDays = days };
            default:
                var notice = Get<int>(value);
                Check(ClosingNotice.Choices.Contains(notice));
                return config with { ClosingNotice = notice };
        }
    }

    /// <summary>
    /// Each app here keeps its group when the group is still there, or one with the same name is. A group that is gone leaves its
    /// apps as deleting it at this PC would: blocked, or always allowed if the whole group was.
    /// </summary>
    private static LimiterConfig UseGroups(LimiterConfig config, List<AppGroup> groups)
    {
        Check(groups.Count is > 0 and <= MostGroups);
        foreach (var g in groups)
        {
            Check(g is not null && IsName(g.Id) && IsName(g.Name) && IsLimit(g.DailyLimitMinutes) && IsLimit(g.WeekendLimitMinutes));
            CheckTimes(g!.Schedule);
        }
        Check(groups.Select(g => g.Id).Distinct().Count() == groups.Count);

        var now = config.Groups.ToDictionary(g => g.Id, g => Same(g, groups) is { } same ? (Group: Group.Scheduled, Id: same.Id) : (Group: g.AlwaysAllowed ? Group.Always : Group.Blocked, Id: (string?)null));
        (Group, string?) For(string? id) => id is not null && now.TryGetValue(id, out var to) ? to : (Group.Blocked, null);
        return config with
        {
            Groups = groups,
            Rules = config.Rules.Select(r => r.Group != Group.Scheduled ? r : For(r.GroupId) is var (group, id) && group == r.Group && id == r.GroupId ? r : r with { Group = For(r.GroupId).Item1, GroupId = For(r.GroupId).Item2 }).ToList(),
            SiteLists = config.SiteLists.Select(l => l.Group != Group.Scheduled ? l : l with { Group = For(l.GroupId).Item1, GroupId = For(l.GroupId).Item2 }).ToList(),
            Rewards = config.Rewards is { } plan && For(plan.GroupId) is var (_, to) ? to is null ? plan with { On = false } : plan with { GroupId = to } : config.Rewards,
        };
    }

    /// <summary>What a group is on a PC with these. Two PCs can have given different ids to "Music", or one id to different groups. The same in phone/rules.js.</summary>
    private static AppGroup? Same(AppGroup old, List<AppGroup> groups) =>
        groups.FirstOrDefault(g => g.Id == old.Id) is var same && same is not null && SameName(same, old) ? same : groups.FirstOrDefault(g => SameName(g, old)) ?? same;

    /// <summary>Time used and extra time go with a group whose id changed, or today's daily limit would start again.</summary>
    public static LimiterState Carry(LimiterState state, LimiterConfig before, LimiterConfig after)
    {
        var moved = before.Groups.Select(g => (From: g.Id, To: Same(g, after.Groups)?.Id)).Where(m => m.To is not null && m.To != m.From).ToDictionary(m => m.From, m => m.To!);
        if (moved.Count == 0) return state;
        GroupUsage Moved(GroupUsage day) => day with { Seconds = day.Seconds.GroupBy(s => moved.GetValueOrDefault(s.Key, s.Key)).ToDictionary(g => g.Key, g => g.Sum(s => s.Value)) };
        const string extra = "group:";
        return state with
        {
            Usage = Moved(state.Usage),
            OpenTime = state.OpenTime.Select(Moved).ToList(),
            Overrides = state.Overrides.Select(o => o.RuleId?.StartsWith(extra) == true && moved.TryGetValue(o.RuleId[extra.Length..], out var to) ? o with { RuleId = extra + to } : o).ToList(),
        };
    }

    private static bool SameName(AppGroup a, AppGroup b) => string.Equals(a.Name.Trim(), b.Name.Trim(), StringComparison.OrdinalIgnoreCase);

    private static LimiterConfig UseSites(LimiterConfig config, SitesPart part)
    {
        Check(part.Sites is not null && part.Lists is not null && Enum.IsDefined(part.Unsorted) && part.Unsorted != Group.Scheduled && part.Edition is > 0 and < 100_000);
        Check(part.Sites!.All(s => s is not null && IsName(s.Id) && IsName(s.Name) && Enum.IsDefined(s.Group) && s.Domains is { Count: > 0 } && s.Domains.All(IsSite)));
        Check(part.Sites!.Sum(s => s.Domains.Count) <= SiteRules.MaxDomains && part.Sites!.Select(s => s.Id).Distinct().Count() == part.Sites!.Count);
        Check(part.Lists!.All(l => l is not null && Enum.IsDefined(l.Group)) && part.Lists!.Select(l => l.Id).Distinct().Count() == part.Lists!.Count);
        // A list this version hasn't got can't be blocked here, so the parent mustn't be told that it is.
        if (part.Lists!.Any(l => SiteListGroups.Find(l.Id) is null)) throw new ArgumentException(Newer);

        // Blocking these instead would leave the PCs different for good, and nobody would know why.
        if (part.Sites!.Select(s => (s.Group, s.GroupId)).Concat(part.Lists!.Select(l => (l.Group, l.GroupId))).Any(s => s.Group == Group.Scheduled && !config.Groups.Any(g => g.Id == s.GroupId))) throw new ArgumentException(NoGroup);
        (Group Group, string? Id) Sorted(Group group, string? id) => (group, group == Group.Scheduled ? id : null);
        var apps = config.Rules.Where(r => r.Kind != RuleKind.Site).ToList();
        var taken = apps.Select(r => r.Id).ToHashSet();
        var sites = part.Sites!.Select(s =>
        {
            var (group, id) = Sorted(s.Group, s.GroupId);
            return new Rule { Id = taken.Contains(s.Id) ? $"{s.Id}-web" : s.Id, Name = s.Name, Kind = RuleKind.Site, Domains = s.Domains, Group = group, GroupId = id, AllowInHomework = s.AllowInHomework, AutoSorted = s.AutoSorted };
        });
        config = config with
        {
            Rules = sites.Concat(apps).ToList(),
            SiteLists = part.Lists!.Select(l => Sorted(l.Group, l.GroupId) is var (group, id) ? l with { Group = group, GroupId = id } : l).ToList(),
            WebsitesOn = part.On, SiteDefaultGroup = part.Unsorted, OtherBrowsersBlocked = part.OtherBrowsersBlocked, SafeSearchOn = part.SafeSearch, NoAiAnswersOn = part.NoAiAnswers, BrowserGamesOff = part.BrowserGamesOff,
            SitesStarted = true, SitesEdition = Math.Min(part.Edition, SiteCatalog.Edition),
        };
        // This PC may know websites that came in a later version than the other one has.
        return SiteRules.Ensure(config);
    }

    private static T Get<T>(JsonElement value) => value.Deserialize<T>(Json) ?? throw new InvalidDataException("Missing.");
    private static void Check(bool ok) { if (!ok) throw new InvalidDataException("Not something a parent could have chosen."); }
    private static bool IsName(string? text) => text is { Length: > 0 and <= LongestName } && !text.Any(c => char.IsControl(c) || c is (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069')); // Those last turn text round.
    private static bool IsLimit(int? minutes) => minutes is null or (>= 0 and <= 24 * 60);
    private static bool IsSite(string? entry) => entry is { Length: > 0 and <= 300 } && !entry.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)) && SiteNames.Key(entry).Length > 0;

    private static void CheckTimes(List<ScheduleWindow>? times)
    {
        Check(times is { Count: <= MostWindows } && times.All(w => w?.Days is { Count: <= 7 } && w.Days.All(Enum.IsDefined)));
    }
}
