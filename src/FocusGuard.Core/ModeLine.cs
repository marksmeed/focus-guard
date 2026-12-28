namespace FocusGuard.Core;

/// <summary>A group whose times are closed now, and when they next open today (null if not today).</summary>
public sealed record ClosedGroup(string Name, DateTimeOffset? OpensAt);

/// <summary>The next time today that a group's times open or close, for the Now page's "Next" chip.</summary>
public sealed record NextChange(string Name, bool Opens, DateTimeOffset At)
{
    /// <summary>Homework mode starting by itself, rather than a group's times.</summary>
    public bool Homework { get; init; }

    /// <summary>"Games times at 16:00", "Games times end at 19:30" or "homework at 16:00".</summary>
    public string Text(string time) => Homework ? $"homework at {time}" : Opens ? $"{Name} times at {time}" : $"{Name} times end at {time}";
}

/// <summary>What the Now page and the phone say about the normal rules right now, worked out from the groups' times.</summary>
public static class ModeLine
{
    /// <summary>
    /// Groups on set times (not always allowed) that are closed now. One whose daily limit is used up
    /// (<paramref name="usedUp"/>) is closed for the rest of today, whatever its times say.
    /// </summary>
    /// <param name="days">The settings, for their holidays and one-off days.</param>
    /// <param name="homework">Whether homework mode runs by itself at a time, when a group only opens if it works in homework mode.</param>
    public static List<ClosedGroup> Closed(IEnumerable<AppGroup> groups, DateTimeOffset now, TimeZoneInfo zone, Func<AppGroup, bool>? usedUp = null, Func<DateTimeOffset, bool>? homework = null, LimiterConfig? days = null)
    {
        var engine = new RuleEngine(Holidays(days), new LimiterState(), zone);
        return groups.Where(g => !g.AlwaysAllowed && (usedUp?.Invoke(g) == true || !engine.IsInSchedule(g.Schedule, now)))
            .Select(g => new ClosedGroup(g.Name, usedUp?.Invoke(g) == true ? null
                : Changes(g, now, zone, homework, days).Where(c => c.Opens).Select(c => (DateTimeOffset?)c.At).FirstOrDefault()))
            .ToList();
    }

    /// <summary>
    /// The first time later today that homework mode starts by itself, or any group's times open or close, leaving out
    /// groups whose limit is used up.
    /// </summary>
    public static NextChange? Next(IEnumerable<AppGroup> groups, DateTimeOffset now, TimeZoneInfo zone, Func<AppGroup, bool>? usedUp = null, Func<DateTimeOffset, bool>? homework = null, LimiterConfig? days = null)
    {
        var starts = homework is null || homework(now) ? new() : Steps(now, zone).Where(homework).Take(1).Select(at => new NextChange("Homework", true, at) { Homework = true }).ToList();
        // Homework first: at the same time as a group's change, it is the one that decides.
        return starts.Concat(groups.Where(g => !g.AlwaysAllowed && usedUp?.Invoke(g) != true).SelectMany(g => Changes(g, now, zone, homework, days))).OrderBy(c => c.At).FirstOrDefault();
    }

    /// <summary>The rest of today in half hours, which match the Group times page's grid; times painted there always fall on them.</summary>
    private static IEnumerable<DateTimeOffset> Steps(DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone);
        for (var step = local.Date.AddMinutes(Math.Floor(local.TimeOfDay.TotalMinutes / 30) * 30 + 30); step < local.Date.AddDays(1); step = step.AddMinutes(30))
            yield return new DateTimeOffset(step, zone.GetUtcOffset(step));
    }

    /// <summary>When a group's times open and close later today, in order. Back-to-back windows count as one.</summary>
    private static IEnumerable<NextChange> Changes(AppGroup group, DateTimeOffset now, TimeZoneInfo zone, Func<DateTimeOffset, bool>? homework, LimiterConfig? days)
    {
        var engine = new RuleEngine(Holidays(days), new LimiterState(), zone);
        bool IsOpen(DateTimeOffset at) => homework?.Invoke(at) == true ? group.InHomework : engine.IsInSchedule(group.Schedule, at);
        var inside = IsOpen(now);
        foreach (var at in Steps(now, zone))
        {
            var open = IsOpen(at);
            if (open == inside) continue;
            inside = open;
            yield return new NextChange(group.Name, open, at);
        }
    }

    /// <summary>Only the holidays from the settings, which change what day's times apply.</summary>
    private static LimiterConfig Holidays(LimiterConfig? config) => new() { SpecialDays = config?.SpecialDays ?? new() };

    /// <summary>"Games" or "Games and Videos" or "Games, Videos and Social".</summary>
    public static string List(IReadOnlyList<string> names) =>
        names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];
}
