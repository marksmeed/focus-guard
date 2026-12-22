using FocusGuard.Core;

namespace FocusGuard.Tray;

internal static class Format
{
    /// <summary>A short length of time, e.g. "45m", "1h" or "1h 30m".</summary>
    public static string Minutes(int minutes) =>
        minutes < 60 ? $"{minutes}m" : minutes % 60 == 0 ? $"{minutes / 60}h" : $"{minutes / 60}h {minutes % 60}m";

    public static string When(DateTimeOffset at)
    {
        var local = at.ToLocalTime();
        var today = DateTime.Today;
        if (local.Date == today) return local.ToString("HH:mm");
        if (local.Date == today.AddDays(1)) return "tomorrow " + local.ToString("HH:mm");
        return local.ToString("ddd HH:mm");
    }

    public static string Status(StatusInfo s) => !s.Enabled ? "Blocking is off, so nothing is closed" : s.Mode switch
    {
        "FreeTime" => $"Free time until {When(s.ModeUntil!.Value)}",
        "HomeworkMode" => $"Homework mode until {When(s.ModeUntil!.Value)}",
        _ when s.MaintenanceUntil is { } m => $"Paused for maintenance until {When(m)}",
        _ when s.Learning is { Finished: true } => "Finished learning about this PC",
        _ when s.Learning is not null => "Learning about this PC",
        _ => "Normal rules",
    };

    public static string Block(BlockEvent e) =>
        e.Reason.StartsWith("Blocking is off", StringComparison.Ordinal) ? $"{e.ItemName} is blocked. {e.Reason}." :
        e.NextAllowedAt is { } next
            ? $"{e.ItemName} was closed. {e.Reason}. Allowed again {When(next)}."
            : $"{e.ItemName} was closed. {e.Reason}.";

    /// <summary>One stretch of allowed time, such as Mon–Fri 16:00–19:30.</summary>
    public static string Times(ScheduleWindow w)
    {
        var order = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday };
        var idx = w.Days.Select(d => Array.IndexOf(order, d)).OrderBy(i => i).ToList();
        string Day(int i) => order[i].ToString()[..3];
        var days = idx.Count > 2 && idx.Last() - idx.First() == idx.Count - 1
            ? $"{Day(idx.First())}–{Day(idx.Last())}"
            : string.Join(", ", idx.Select(Day));
        var end = w.End == TimeOnly.MinValue ? "midnight" : w.End.ToString("HH:mm");
        return $"{days} {w.Start:HH:mm}–{end}";
    }
}
