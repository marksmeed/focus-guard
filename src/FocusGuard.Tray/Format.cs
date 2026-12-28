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

    /// <summary>Where a program's name has got to, for the parent. Empty when there is nothing to say.</summary>
    public static string Of(NameStatus name, bool signed) => name.Stage switch
    {
        NameStage.Private => signed ? "Its name isn’t sent, because it may be private." : "No company has signed it, so its name isn’t sent.",
        NameStage.Off => "Its name isn’t sent, because sending is off.",
        NameStage.LeftOut => "You took its name off the list, so it isn’t sent.",
        NameStage.Due when name.Due > DateTimeOffset.Now => $"Its name will be sent to us after {When(name.Due.Value)}.",
        NameStage.Due => "Its name is waiting its turn to be sent to us.",
        NameStage.Waiting => "Its name was sent to us and is waiting for an answer.",
        NameStage.Answered => "We looked this one up after its name was sent.",
        NameStage.NotFound => "You can choose where it goes.",
        _ => "",
    };

    /// <summary>The same in a few words, for the small line under the name of one FocusGuard doesn't recognise.</summary>
    public static string Short(FoundItem item, NameStatus name) => name.Stage switch
    {
        NameStage.Private => item.Company is null ? "No company has signed it, so its name isn’t sent" : "Its name may be private, so it isn’t sent",
        NameStage.Off => UnknownPrograms.Clues(item.Send) ?? item.Company ?? "Its name isn’t sent",
        NameStage.LeftOut => "You took its name off the list",
        NameStage.Due when name.Due > DateTimeOffset.Now => $"Name to be sent after {When(name.Due.Value)}",
        NameStage.Due => "Waiting its turn to be sent",
        NameStage.Waiting => "Waiting for an answer",
        NameStage.NotFound when UnknownPrograms.Clues(item.Send) is { } clues => "We couldn’t find out what it does. " + clues,
        _ when item.StillLooking => "The Microsoft Store hasn’t told us what it is yet",
        _ => item.What,
    };

    /// <summary>"Ends at 17:30.", "Ends at midnight." or "Ends tomorrow at 09:00."</summary>
    public static string EndsAt(DateTimeOffset at)
    {
        var local = at.ToLocalTime();
        if (local.TimeOfDay == TimeSpan.Zero && local.Date == DateTime.Today.AddDays(1)) return "Ends at midnight.";
        if (local.Date == DateTime.Today) return $"Ends at {local:HH:mm}.";
        if (local.Date == DateTime.Today.AddDays(1)) return $"Ends tomorrow at {local:HH:mm}.";
        return $"Ends on {local:dddd} at {local:HH:mm}.";
    }

    /// <summary>"until 16:00" for a time today, as in "closed until 16:00".</summary>
    public static string Until(DateTimeOffset at) => at.ToLocalTime() is var l && l.TimeOfDay == TimeSpan.Zero ? "until midnight" : $"until {l:HH:mm}";

    public static string Status(StatusInfo s) => !s.Enabled ? "Blocking is off, so nothing is closed" : s.Mode switch
    {
        "FreeTime" => $"Everything allowed until {When(s.ModeUntil!.Value)}",
        "HomeworkMode" => $"Homework mode until {When(s.ModeUntil!.Value)}",
        _ when s.MaintenanceUntil is { } m => $"Paused for maintenance until {When(m)}",
        _ when s.Learning is { Early: true } => Learning.ReadyTitle,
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
