using System.Globalization;

namespace FocusGuard.Core;

/// <summary>What the screen shown outside the account hours says, and whether it shows the night sky.</summary>
/// <param name="Greeting">"Good morning, Sam".</param>
/// <param name="Opens">"You can use your account from".</param>
/// <param name="OpensAt">Follows <paramref name="Opens"/> and stands out: "09:00 tomorrow". Empty when it isn't known.</param>
/// <param name="Note">How long until then, or a good night. Can be empty.</param>
public sealed record PcCoverWords(string Clock, string Date, string Greeting, string Opens, string OpensAt, string Note, bool Night)
{
    // The words are English, so the names of days and months are too.
    private static readonly CultureInfo English = CultureInfo.InvariantCulture;

    /// <param name="now">In the time zone to show.</param>
    /// <param name="byParent">A parent locked the account.</param>
    /// <param name="name">Who is signed in, or null to greet nobody by name.</param>
    public static PcCoverWords For(DateTimeOffset now, DateTimeOffset? opensAt, string? name, bool byParent = false)
    {
        var opens = opensAt?.ToOffset(now.Offset);
        // At or after 6 in the evening with nothing more today, or before 5 in the morning.
        var bed = now.Hour < 5 || now.Hour >= 18 && opens?.Date != now.Date;
        var greeting = bed ? "Good night" : now.Hour < 12 ? "Good morning" : now.Hour < 18 ? "Good afternoon" : "Good evening";
        return new PcCoverWords(
            now.ToString("HH:mm", English), now.ToString("dddd d MMMM", English),
            string.IsNullOrWhiteSpace(name) ? greeting : $"{greeting}, {name.Trim()}",
            byParent ? "A parent has locked your account" : opens is null ? "You can't use your account right now" : "You can use your account from",
            opens is { } at ? When(at, now) : "",
            byParent ? "Talk to them about when you can use it again" : bed ? "Sleep well" : opens is { } to && to.Date == now.Date ? ToGo(now, to) : "",
            Night: now.Hour is < 5 or >= 18);
    }

    private static string When(DateTimeOffset at, DateTimeOffset now) => at.ToString("HH:mm", English) + ((at.Date - now.Date).Days switch
    {
        <= 0 => "",
        1 => " tomorrow",
        < 7 => at.ToString(" 'on' dddd", English),
        _ => at.ToString(" 'on' dddd d MMMM", English),
    });

    /// <summary>Counted from the minute the clock shows, so the two agree.</summary>
    private static string ToGo(DateTimeOffset now, DateTimeOffset at)
    {
        var minutes = (int)(at - now.AddSeconds(-now.Second)).TotalMinutes;
        if (minutes < 1) return "Less than a minute to go";
        var parts = new List<string>();
        if (minutes >= 60) parts.Add(minutes < 120 ? "1 hour" : $"{minutes / 60} hours");
        if (minutes % 60 is > 0 and var rest) parts.Add(rest == 1 ? "1 minute" : $"{rest} minutes");
        return string.Join(" ", parts) + " to go";
    }
}
