using System.Globalization;

namespace FocusGuard.Core;

/// <summary>A warning for one phone that hasn't been sent yet.</summary>
/// <param name="Phone">The phone's id.</param>
/// <param name="Again">Whether it is sent even if the phone was told the same a while ago (<see cref="PhoneLink.SameNewsGap"/>).</param>
/// <param name="Kind">What sort of warning it is, or null.</param>
/// <param name="Item">The app it is about, so that several that couldn't be closed can share one alert.</param>
public sealed record WaitingNews(string Phone, string Title, string Body, DateTimeOffset At, bool Again, string? Item, string? Kind = null)
{
    /// <summary>Its place on the phone. A later warning of the same kind replaces it there, but others don't.</summary>
    public string Tag => TagFor(Kind ?? $"{Title}|{Body}");

    public static string TagFor(string kind) => $"news-{PhoneSnapshots.AppId(kind)}";
}

/// <summary>Words for warnings that reach a phone late, because the PC couldn't send them when they happened.</summary>
public static class LateNews
{
    /// <summary>Sent later than this, a warning says when it was.</summary>
    public static readonly TimeSpan Late = TimeSpan.FromMinutes(10);

    public static string Dated(string body, DateTimeOffset at, DateTimeOffset now) => now - at > Late ? $"{When(at, now)}: {body}" : body;

    /// <summary>"16:02" today, otherwise "Mon 16:02". They wait a week at most.</summary>
    public static string When(DateTimeOffset at, DateTimeOffset now)
    {
        var local = at.ToOffset(now.Offset);
        return local.ToString(local.Date == now.Date ? "HH:mm" : "ddd HH:mm", CultureInfo.InvariantCulture);
    }

    public static (string Title, string Body) Several(IReadOnlyList<WaitingNews> news, string pcName, DateTimeOffset now) =>
        ($"{news.Count} earlier warnings from {pcName}",
            $"They couldn’t be sent when they happened, from {When(news.Min(n => n.At), now)} to {When(news.Max(n => n.At), now)}. Open Activity to read them.");
}

/// <summary>
/// A time when the relay couldn't be reached. Kept over restarts, so that a parent hears about it once it is over.
/// </summary>
/// <param name="LastTry">When it was last tried.</param>
/// <param name="Online">How much of that time Windows said that the PC was online.</param>
public sealed record CutOff(DateTimeOffset Since, DateTimeOffset LastTry, bool WasOnline, TimeSpan Online)
{
    public static readonly TimeSpan SaveEvery = TimeSpan.FromMinutes(5);
    /// <summary>Shorter than this can be a slow start or a website being updated.</summary>
    private static readonly TimeSpan TellAfter = TimeSpan.FromMinutes(15);
    /// <summary>The longest wait between two tries. A longer gap means that the PC was asleep or off, which doesn't count.</summary>
    private static readonly TimeSpan LongestGap = TimeSpan.FromMinutes(4);

    public bool WorthTelling => Online >= TellAfter;

    public static CutOff Failed(CutOff? before, DateTimeOffset now, bool online)
    {
        if (before is null) return new CutOff(now, now, online, TimeSpan.Zero);
        var gap = now - before.LastTry;
        var counts = online && before.WasOnline && gap > TimeSpan.Zero && gap <= LongestGap;
        return before with { LastTry = now, WasOnline = online, Online = before.Online + (counts ? gap : TimeSpan.Zero) };
    }
}
