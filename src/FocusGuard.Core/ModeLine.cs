namespace FocusGuard.Core;

/// <summary>A group whose times are closed now, and when they next open today (null if not today).</summary>
public sealed record ClosedGroup(string Name, DateTimeOffset? OpensAt);

/// <summary>The next time today that a group's times open or close, for the Now page's "Next" chip.</summary>
public sealed record NextChange(string Name, bool Opens, DateTimeOffset At)
{
    /// <summary>"Games times at 16:00" or "Games times end at 19:30".</summary>
    public string Text(string time) => Opens ? $"{Name} times at {time}" : $"{Name} times end at {time}";
}

/// <summary>What the Now page and the phone say about the normal rules right now, worked out from the groups' times.</summary>
public static class ModeLine
{
    /// <summary>
    /// Groups on set times (not always allowed) that are closed now. One whose daily limit is used up
    /// (<paramref name="usedUp"/>) is closed for the rest of today, whatever its times say.
    /// </summary>
    public static List<ClosedGroup> Closed(IEnumerable<AppGroup> groups, DateTimeOffset now, TimeZoneInfo zone, Func<AppGroup, bool>? usedUp = null)
    {
        var engine = new RuleEngine(new LimiterConfig(), new LimiterState(), zone);
        return groups.Where(g => !g.AlwaysAllowed && (usedUp?.Invoke(g) == true || !engine.IsInSchedule(g.Schedule, now)))
            .Select(g => new ClosedGroup(g.Name, usedUp?.Invoke(g) == true ? null
                : Changes(g, now, zone).Where(c => c.Opens).Select(c => (DateTimeOffset?)c.At).FirstOrDefault()))
            .ToList();
    }

    /// <summary>The first time later today that any group's times open or close, leaving out groups whose limit is used up.</summary>
    public static NextChange? Next(IEnumerable<AppGroup> groups, DateTimeOffset now, TimeZoneInfo zone, Func<AppGroup, bool>? usedUp = null) =>
        groups.Where(g => !g.AlwaysAllowed && usedUp?.Invoke(g) != true).SelectMany(g => Changes(g, now, zone)).OrderBy(c => c.At).FirstOrDefault();

    /// <summary>When a group's times open and close later today, in order. Back-to-back windows count as one.</summary>
    private static IEnumerable<NextChange> Changes(AppGroup group, DateTimeOffset now, TimeZoneInfo zone)
    {
        var engine = new RuleEngine(new LimiterConfig(), new LimiterState(), zone);
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var inside = engine.IsInSchedule(group.Schedule, now);
        // Half-hour steps match the Schedule page's grid; times painted there always fall on them.
        var step = local.Date.AddMinutes(Math.Floor(local.TimeOfDay.TotalMinutes / 30) * 30 + 30);
        for (; step < local.Date.AddDays(1); step = step.AddMinutes(30))
        {
            var at = new DateTimeOffset(step, zone.GetUtcOffset(step));
            var open = engine.IsInSchedule(group.Schedule, at);
            if (open == inside) continue;
            inside = open;
            yield return new NextChange(group.Name, open, at);
        }
    }

    /// <summary>"Games" or "Games and Videos" or "Games, Videos and Social".</summary>
    public static string List(IReadOnlyList<string> names) =>
        names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];
}
