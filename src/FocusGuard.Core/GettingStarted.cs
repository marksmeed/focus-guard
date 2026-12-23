namespace FocusGuard.Core;

/// <summary>
/// The four first steps shown on the Now page until they're done: sort the apps, look at the app times, connect a
/// phone and start blocking. Worked out from the status, so a PC that has done them all never sees the card.
/// </summary>
public static class GettingStarted
{
    public enum Step { SortApps, AppTimes, Phone, StartBlocking }

    public sealed record Item(Step Step, string Text, bool Done);

    /// <param name="timesSeen">The parent has opened the app times page on this PC.</param>
    public static List<Item> For(StatusInfo status, bool timesSeen) => new()
    {
        new(Step.SortApps, "Sort the apps", !status.SeenApps.Any(a => a.IsUnsorted)),
        new(Step.AppTimes, "Set app times", timesSeen || TimesChanged(status.Groups)),
        new(Step.Phone, "Connect a phone", status.Phones.Count > 0),
        new(Step.StartBlocking, "Start blocking", status.Enabled && status.Learning is null),
    };

    /// <summary>Shown while any step is left, unless the parent has hidden it.</summary>
    public static bool Show(List<Item> items, bool hidden) => !hidden && items.Any(i => !i.Done);

    /// <summary>Any group with times, limits or a homework tick other than a fresh install's, or groups added or removed.</summary>
    public static bool TimesChanged(IEnumerable<AppGroup> groups)
    {
        var starter = AppGroups.AddUtilities(AppGroups.Ensure(DefaultConfig.Create())).Groups.ToDictionary(g => g.Id);
        var list = groups.ToList();
        if (list.Count != starter.Count) return true;
        return list.Any(g => !starter.TryGetValue(g.Id, out var s) || g.DailyLimitMinutes != s.DailyLimitMinutes || g.WeekendLimitMinutes != s.WeekendLimitMinutes
                             || g.AlwaysAllowed != s.AlwaysAllowed || g.AllowInHomework != s.AllowInHomework || !SameTimes(g.Schedule, s.Schedule));
    }

    private static bool SameTimes(List<ScheduleWindow> a, List<ScheduleWindow> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.Start == p.Second.Start && p.First.End == p.Second.End && p.First.Days.SequenceEqual(p.Second.Days));
}
