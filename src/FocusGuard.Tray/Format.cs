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

    public static string Status(StatusInfo s) => !s.Enabled ? "Setup mode: blocking is off, so nothing is closed yet" : s.Mode switch
    {
        "FreeTime" => $"Free time until {When(s.ModeUntil!.Value)}",
        "HomeworkMode" => $"Homework mode until {When(s.ModeUntil!.Value)}",
        _ => s.MaintenanceUntil is { } m ? $"Paused for maintenance until {When(m)}" : "Normal rules",
    };

    public static string Block(BlockEvent e) =>
        e.Reason.StartsWith("Setup mode", StringComparison.Ordinal) ? $"{e.ItemName} is blocked. {e.Reason}." :
        e.NextAllowedAt is { } next
            ? $"{e.ItemName} was closed. {e.Reason}. Allowed again {When(next)}."
            : $"{e.ItemName} was closed. {e.Reason}.";
}
