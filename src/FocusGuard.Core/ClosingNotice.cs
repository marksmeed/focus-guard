namespace FocusGuard.Core;

/// <summary>
/// How long before an app or website closes the child is first told, which a parent chooses. It has to be long enough to find
/// a parent and ask. Something opened when it isn't allowed gets only its short countdown (<see cref="GraceTracker"/>),
/// or more notice would be more time to play.
/// </summary>
public static class ClosingNotice
{
    /// <summary>In minutes.</summary>
    public const int Default = 10;
    public static readonly IReadOnlyList<int> Choices = new[] { 5, 10, 15, 20 };

    /// <summary>The most minutes that are added after the time something has left. A longer yes starts now.</summary>
    public const int MostAfter = 240;

    /// <summary>
    /// When extra time starts: once the time something still has is over, or asking early would lose what was left. A yes that
    /// reaches midnight starts now, because "all day" comes as the minutes until then and mustn't run into the next day.
    /// </summary>
    public static DateTimeOffset ExtraFrom(DateTimeOffset now, int minutes, DateTimeOffset? openUntil, TimeZoneInfo zone)
    {
        DateTime Day(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, zone).Date;
        // A minute spare, as a phone's clock and the way here can take a little off.
        return openUntil is { } end && end > now && minutes <= MostAfter && Day(now.AddMinutes(minutes + 1)) == Day(now) ? end : now;
    }

    public static TimeSpan Time(LimiterConfig config) => TimeSpan.FromMinutes(Math.Clamp(config.ClosingNotice, Choices[0], Choices[^1]));
}

/// <summary>How near something is to closing. Each is told once.</summary>
public enum ClosingStage
{
    /// <summary>The first warning, as early as the parent chose.</summary>
    First,
    /// <summary>The last 5 minutes. With 5 minutes' notice this is the first warning.</summary>
    Soon,
    /// <summary>The last minute.</summary>
    Last,
    /// <summary>Not allowed any more: in its countdown.</summary>
    Countdown,
}

public static class ClosingStages
{
    public static readonly TimeSpan SoonFrom = TimeSpan.FromMinutes(5);
    /// <summary>A little over a minute, because the tray only looks every few seconds.</summary>
    public static readonly TimeSpan LastFrom = TimeSpan.FromSeconds(75);
    /// <summary>A closing time this much later is a new one, e.g. because a parent gave more time.</summary>
    public static readonly TimeSpan NewTime = TimeSpan.FromMinutes(1);

    public static ClosingStage Of(ClosingSoon item, DateTimeOffset now) =>
        item.Grace ? ClosingStage.Countdown : item.At - now <= LastFrom ? ClosingStage.Last : item.At - now <= SoonFrom ? ClosingStage.Soon : ClosingStage.First;
}

/// <summary>Decides when the child's pop-up comes: once for each stage of each thing that is closing.</summary>
public sealed class CloseWarnings
{
    private readonly Dictionary<string, (ClosingStage Stage, DateTimeOffset At)> _told = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What the child hasn't been told yet, countdowns first. Call <see cref="Told"/> for what was shown; the rest comes again.</summary>
    public List<ClosingSoon> Due(IReadOnlyCollection<ClosingSoon> closing, DateTimeOffset now)
    {
        // A countdown that has ended may be shown again next time. Other things stay known until their time has passed,
        // because a website's tab can be left and opened again.
        foreach (var (key, told) in _told.ToList())
            if (!closing.Any(c => Same(Key(c), key) && (c.Grace || told.Stage != ClosingStage.Countdown)) && (told.Stage == ClosingStage.Countdown || told.At < now)) _told.Remove(key);

        var due = new List<ClosingSoon>();
        foreach (var c in closing.OrderByDescending(c => c.Grace))
        {
            // The end of a daily limit is worked out again at every look, so it moves a little.
            if (_told.TryGetValue(Key(c), out var told) && c.At - told.At <= ClosingStages.NewTime && ClosingStages.Of(c, now) <= told.Stage) _told[Key(c)] = told with { At = c.At };
            else due.Add(c);
        }
        return due;
    }

    public void Told(ClosingSoon item, DateTimeOffset now) => _told[Key(item)] = (ClosingStages.Of(item, now), item.At);

    private static string Key(ClosingSoon c) => c.RuleId + "|" + c.ItemName;
    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
