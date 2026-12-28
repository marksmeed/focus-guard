using System.Text.Json;

namespace FocusGuard.Core;

/// <summary>What the child asked for in one go: one app, or several that opened together.</summary>
public sealed record Ask(DateTimeOffset At, List<TimeRequest> Items)
{
    public int Minutes => Items[0].Minutes;
    public string Names => Asks.Names(Items.Select(i => i.ItemName));

    /// <summary>"Minecraft", "3 apps", "2 websites" or "3 apps and websites".</summary>
    public string What
    {
        get
        {
            if (Items.Count == 1) return Items[0].ItemName;
            var sites = Items.Count(i => SiteNames.FromId(i.RuleId) is not null);
            return $"{Items.Count} {(sites == 0 ? "apps" : sites == Items.Count ? "websites" : "apps and websites")}";
        }
    }
}

public static class Asks
{
    /// <summary>The most items one ask or answer can name.</summary>
    public const int MaxItems = 50;

    /// <summary>The longest id a request can have: longer than any website or program name.</summary>
    public const int MaxIdLength = 260;
    private const int MaxNameLength = 80;
    private const int MaxTextLength = 20_000;

    /// <summary>A name cut to a length that fits on a phone.</summary>
    public static string Short(string name) => name.Length <= MaxNameLength ? name : name[..(MaxNameLength - 1)] + "…";

    /// <summary>
    /// The ids that can be asked for: known rules, single apps on no list and websites. "Everything on no list" only counts
    /// on its own, so it can't be missed in a list of apps.
    /// </summary>
    public static List<string> Allowed(IEnumerable<string> ids, IReadOnlySet<string> rules)
    {
        var list = ids.Where(id => id.Length <= MaxIdLength && id != RuleEngine.UnlistedRuleId + ":"
            && (rules.Contains(id) || RuleEngine.IsUnlisted(id) || SiteNames.FromId(id) is not null)).ToList();
        if (list.Count > 1) list.Remove(RuleEngine.UnlistedRuleId);
        return list;
    }

    /// <summary>Whether this many can wait at once: a parent can look through them, and they fit in one message to a phone.</summary>
    public static bool Fit(IReadOnlyCollection<TimeRequest> waiting) =>
        waiting.Count <= MaxItems && waiting.Sum(r => JsonEncodedText.Encode(r.RuleId).Value.Length + JsonEncodedText.Encode(Short(r.ItemName)).Value.Length) <= MaxTextLength;

    /// <summary>
    /// Puts requests made in one go back together, keeping the order. They carry exactly the same time, which also holds
    /// after they are saved, and requests from before this existed simply stand alone.
    /// </summary>
    public static List<Ask> From(IEnumerable<TimeRequest> requests) =>
        requests.GroupBy(r => r.At).Select(g => new Ask(g.Key, g.ToList())).ToList();

    /// <summary>"Steam", "Steam and Minecraft", or "Steam, Minecraft and 2 more".</summary>
    public static string Names(IEnumerable<string> names)
    {
        var list = names.ToList();
        return list.Count switch
        {
            0 => "",
            1 => list[0],
            2 => $"{list[0]} and {list[1]}",
            3 => $"{list[0]}, {list[1]} and {list[2]}",
            _ => $"{list[0]}, {list[1]} and {list.Count - 2} more",
        };
    }
}

/// <summary>How often the child can ask: plenty for a person, not for a script.</summary>
public sealed class AskLimit
{
    public const int MaxAsks = 10;
    public static readonly TimeSpan Period = TimeSpan.FromMinutes(5);
    private readonly List<DateTimeOffset> _times = new();

    /// <summary>Counts one more, unless there have been too many.</summary>
    public bool TryAsk(DateTimeOffset now)
    {
        lock (_times)
        {
            _times.RemoveAll(t => now - t >= Period || t > now);
            if (_times.Count >= MaxAsks) return false;
            _times.Add(now);
            return true;
        }
    }
}

/// <summary>What the parent has left out of the waiting requests. It stays left out until the request is answered, even if the child asks again.</summary>
public sealed class LeftOut
{
    private readonly HashSet<string> _rules = new();

    public bool Has(string ruleId) => _rules.Contains(ruleId);

    public void Set(string ruleId, bool leftOut)
    {
        if (leftOut) _rules.Add(ruleId); else _rules.Remove(ruleId);
    }

    /// <summary>Forgets the ones that are no longer waiting. Called with every new list.</summary>
    public void Update(IEnumerable<TimeRequest> waiting) => _rules.IntersectWith(waiting.Select(r => r.RuleId));
}

/// <summary>A yes from a parent's phone, for the message on the child's screen.</summary>
public sealed record AskAnswer(string Title, string Text)
{
    private const int MaxTitleName = 24;

    /// <summary>
    /// What was allowed between two looks at the PC. Only from a phone: with the PIN at this PC, the parent is there to say so.
    /// The time can be shorter than was asked for, so it is always given.
    /// </summary>
    public static List<AskAnswer> Between(StatusInfo? before, StatusInfo after, DateTimeOffset now)
    {
        if (before is null) return new();
        var waiting = after.PendingRequests.Select(r => r.RuleId).ToHashSet();
        var answers = new List<AskAnswer>();
        // Extra time for revision, whoever said yes: the child starts it, so they need to know where.
        if (after.Day?.Reward is { } reward && before.Day?.Reward is { } earlier && reward.ReadyMinutes > earlier.ReadyMinutes)
            answers.Add(new("You earned extra time", $"{ActivityLog.Duration(reward.ReadyMinutes)} of {reward.Group}. Click the FocusCollie shield by the clock to start it."));
        foreach (var ask in Asks.From(before.PendingRequests))
        {
            var yes = ask.Items.Where(r => !waiting.Contains(r.RuleId))
                .Select(r => (Request: r, Until: after.ActiveOverrides.LastOrDefault(o => o.Kind == OverrideKind.UnlockItem && o.RuleId == r.RuleId && o.Source == "phone"
                    && o.Until > now && !before.ActiveOverrides.Any(b => b.RuleId == o.RuleId && b.Until == o.Until))?.Until))
                .Where(y => y.Until is not null).ToList();
            if (yes.Count == 0) continue;
            var allowed = ask with { Items = yes.Select(y => y.Request).ToList() };
            var name = allowed.What.Length <= MaxTitleName ? allowed.What : allowed.What[..(MaxTitleName - 1)].TrimEnd() + "…";
            var until = yes[0].Until!.Value;
            var minutes = Math.Max(1, (int)Math.Ceiling((until - now).TotalMinutes - 0.05)); // The PC's clock and this moment differ a little.
            var local = until.ToLocalTime();
            var midnight = local.AddMinutes(1).Date > now.ToLocalTime().Date && (local.TimeOfDay < TimeSpan.FromMinutes(1) || local.TimeOfDay > new TimeSpan(23, 59, 0));
            answers.Add(new($"{name} {(yes.Count == 1 ? "is" : "are")} allowed", midnight ? "Until midnight." : $"For {ActivityLog.Duration(minutes)}, until {local:HH:mm}."));
        }
        return answers;
    }
}
