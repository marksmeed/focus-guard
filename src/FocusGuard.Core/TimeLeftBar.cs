namespace FocusGuard.Core;

/// <param name="Title">E.g. "Minecraft closes in 58 seconds".</param>
/// <param name="Announce">True once for each stage, when a sound should go with it.</param>
/// <param name="Urgent">The last minute.</param>
public sealed record TimeLeftNotice(string Title, bool Announce, bool Urgent);

/// <summary>
/// Decides what the bar in the corner of the screen says before something closes or the PC locks. The pop-up with the choices
/// can end up behind a full-screen game, so this shows the time left over the game as well: for a few seconds at the
/// first warning, and all through the last minute or a countdown.
/// </summary>
public sealed class TimeLeftBar
{
    /// <summary>How long the first warning stays up.</summary>
    public static readonly TimeSpan FirstShows = TimeSpan.FromSeconds(15);
    /// <summary>The last warning starts here, as it does for the pop-ups. A little over a minute, because the tray only looks every few seconds.</summary>
    public static readonly TimeSpan LastFrom = TimeSpan.FromSeconds(75);

    private enum Stage { First, Last, Closing }

    /// <summary>A closing time this much later is a new one, e.g. because a parent gave more time.</summary>
    private static readonly TimeSpan NewTime = TimeSpan.FromMinutes(1);

    private readonly Dictionary<string, (Stage Stage, DateTimeOffset Since, DateTimeOffset At)> _known = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="pcLocksAt">When the PC locks, if that is soon.</param>
    public TimeLeftNotice? Update(IEnumerable<ClosingSoon> closing, DateTimeOffset? pcLocksAt, DateTimeOffset now)
    {
        var all = closing.Select(c => (Id: c.RuleId + "|" + c.ItemName, Name: (string?)c.ItemName, c.At, c.Grace)).ToList();
        if (pcLocksAt is { } locks) all.Add((PcHours.RuleId, null, locks, false));
        // Not as soon as one is missing: a website's tab can be left and opened again, and that shouldn't announce it again.
        foreach (var past in _known.Where(k => k.Value.At < now && !all.Any(i => string.Equals(i.Id, k.Key, StringComparison.OrdinalIgnoreCase))).Select(k => k.Key).ToList()) _known.Remove(past);

        var announce = false;
        var shown = new List<(string? Name, DateTimeOffset At)>();
        foreach (var item in all)
        {
            var known = _known.TryGetValue(item.Id, out var was) && item.At - was.At <= NewTime;
            // The time left can move by a second between two looks, which shouldn't bring the last warning twice.
            var last = LastFrom + (known && was.Stage == Stage.Last ? TimeSpan.FromSeconds(15) : TimeSpan.Zero);
            var stage = item.Grace ? Stage.Closing : item.At - now <= last ? Stage.Last : Stage.First;
            if (!known || was.Stage != stage)
            {
                announce |= !known || stage > was.Stage;
                was = (stage, now, item.At);
            }
            _known[item.Id] = was with { At = item.At };
            if (stage != Stage.First || now - was.Since < FirstShows) shown.Add((item.Name, item.At));
        }
        if (shown.Count == 0) return null;

        var at = shown.Min(s => s.At);
        // What closes together is named together. The PC locking matters more than an app closing at the same moment.
        var next = shown.Where(s => s.At - at <= TimeSpan.FromSeconds(2)).ToList();
        var left = at <= now ? "now" : "in " + NoticeGroup.Left(at, now);
        var names = next.Where(s => s.Name is not null).Select(s => s.Name!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var title = next.Any(s => s.Name is null) ? $"Your account locks {left}"
            : names.Count == 1 ? $"{names[0]} closes {left}"
            : names.Count == 2 ? $"{names[0]} and {names[1]} close {left}"
            : $"{names[0]} and {names.Count - 1} more close {left}";
        return new TimeLeftNotice(title, announce, at - now <= LastFrom);
    }
}
