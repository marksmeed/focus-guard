using System.Globalization;

namespace FocusGuard.Core;

/// <summary>What the screen shown outside the account hours says, and whether it shows the night sky.</summary>
/// <param name="Greeting">"Good morning, Sam".</param>
/// <param name="Say">Above the time: "You can use this account again at".</param>
/// <param name="Big">The time itself, "09:00", or that there isn't one yet.</param>
/// <param name="Day">Below it: "tomorrow, Friday".</param>
/// <param name="ToGo">How long until then. Empty when it is days away, or not known.</param>
/// <param name="HasTime"><paramref name="Big"/> is a time.</param>
public sealed record PcCoverWords(string Clock, string Date, string Greeting, string Say, string Big, string Day, string ToGo, bool HasTime, bool Night)
{
    // The words are English, so the names of days and months are too.
    private static readonly CultureInfo English = CultureInfo.InvariantCulture;

    /// <summary>In one line: "09:00 tomorrow, Friday". Empty when it isn't known.</summary>
    public string OpensAt => HasTime ? $"{Big} {Day}" : "";

    /// <param name="now">In the time zone to show.</param>
    /// <param name="byParent">A parent locked the account.</param>
    /// <param name="name">Who is signed in, or null to greet nobody by name.</param>
    public static PcCoverWords For(DateTimeOffset now, DateTimeOffset? opensAt, string? name, bool byParent = false)
    {
        var opens = opensAt?.ToOffset(now.Offset);
        // At or after 6 in the evening with nothing more today, or before 5 in the morning.
        var bed = now.Hour < 5 || now.Hour >= 18 && opens?.Date != now.Date;
        var greeting = bed ? "Good night" : now.Hour < 12 ? "Good morning" : now.Hour < 18 ? "Good afternoon" : "Good evening";
        var (say, big, day) = (opens, byParent) switch
        {
            ({ } at, _) => (byParent ? "A parent has locked this account until" : "You can use this account again at", at.ToString("HH:mm", English), OnDay(at, now)),
            (null, true) => ("A parent has locked this account", "No end time yet", "Ask them when it opens again"),
            _ => ("You can't use this account right now", "No time set yet", "Ask a parent when it opens again"),
        };
        return new PcCoverWords(
            now.ToString("HH:mm", English), now.ToString("dddd d MMMM", English),
            string.IsNullOrWhiteSpace(name) ? greeting : $"{greeting}, {name.Trim()}",
            say, big, day, opens is { } to ? Wait(now, to) : "", opens is not null, Night: now.Hour is < 5 or >= 18);
    }

    private static string OnDay(DateTimeOffset at, DateTimeOffset now) => (at.Date - now.Date).Days switch
    {
        <= 0 => "today",
        1 => at.ToString("'tomorrow,' dddd", English),
        < 7 => at.ToString("'on' dddd", English),
        _ => at.ToString("'on' dddd d MMMM", English),
    };

    /// <summary>Counted from the minute the clock shows, so the two agree.</summary>
    private static string Wait(DateTimeOffset now, DateTimeOffset at)
    {
        var minutes = (int)(at - now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMinute))).TotalMinutes;
        if (minutes < 1) return "Less than a minute to go";
        if (minutes >= 24 * 60) return "";
        var parts = new List<string>();
        if (minutes >= 60) parts.Add(minutes < 120 ? "1 hour" : $"{minutes / 60} hours");
        if (minutes % 60 is > 0 and var rest) parts.Add(rest == 1 ? "1 minute" : $"{rest} minutes");
        return string.Join(" ", parts) + " to go";
    }
}
