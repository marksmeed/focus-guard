using System.Globalization;

namespace FocusGuard.Core;

/// <summary>How long an app group was open in a week.</summary>
public sealed record WeekGroup(string Name, int Minutes);

/// <summary>An app that was closed, and how often.</summary>
public sealed record WeekApp(string Name, int Times);

/// <summary>
/// One week, Monday to Sunday, for a parent's phone: time in each app group, what was closed, and what was asked for.
/// Websites are only counted, never named.
/// </summary>
public sealed record WeekSummary
{
    private const int MaxApps = 5;

    /// <summary>The Monday it starts on.</summary>
    public DateOnly From { get; init; }
    public DateOnly To => From.AddDays(6);

    /// <summary>The first day whose time was counted, when that is after <see cref="From"/>.</summary>
    public DateOnly? TimeFrom { get; init; }

    /// <summary>The most used first. Groups that weren't open are left out.</summary>
    public List<WeekGroup> Groups { get; init; } = new();

    public int AppsClosed { get; init; }
    public int SitesClosed { get; init; }
    /// <summary>The apps closed most often.</summary>
    public List<WeekApp> Apps { get; init; } = new();

    /// <summary>Requests, each counted once however many apps it was for, or however often it was repeated before an answer.</summary>
    public int Asked { get; init; }
    public int Allowed { get; init; }
    public int Declined { get; init; }

    public bool IsEmpty => Groups.Count == 0 && AppsClosed == 0 && SitesClosed == 0 && Asked == 0;

    /// <param name="entries">Activity from the start of the week until now, in any order.</param>
    /// <param name="zone">The time zone the rules use, which decides where a day ends.</param>
    public static WeekSummary Of(DateOnly monday, LimiterState state, LimiterConfig config, IEnumerable<ActivityEntry> entries, TimeZoneInfo zone)
    {
        bool InWeek(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).Date) is var day && day >= monday && day <= monday.AddDays(6);
        var since = OpenTime.Day(state.OpenTimeSince);
        var names = config.Groups.ToDictionary(g => g.Id, g => g.Name);
        var all = entries.OrderBy(e => e.At).ToList();
        var closed = all.Where(e => e.Kind == ActivityType.Blocked && !AppReport.IsCouldNotClose(e.Detail) && InWeek(e.At)).ToList();
        var apps = closed.Where(e => !e.IsClosedSite).ToList();
        var asks = Requests(all).Where(r => InWeek(r.At)).ToList();
        return new()
        {
            From = monday,
            TimeFrom = since > monday ? since : null,
            Groups = state.OpenTime.Where(d => OpenTime.Day(d.Day) is { } day && day >= monday && day <= monday.AddDays(6))
                .SelectMany(d => d.Seconds).GroupBy(s => names.GetValueOrDefault(s.Key, "Groups you’ve removed"))
                .Select(g => new WeekGroup(g.Key, g.Sum(s => s.Value) / 60)).Where(g => g.Minutes > 0)
                .OrderByDescending(g => g.Minutes).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
            AppsClosed = apps.Count,
            SitesClosed = closed.Count - apps.Count,
            Apps = apps.GroupBy(e => e.ItemName, StringComparer.CurrentCultureIgnoreCase).Select(g => new WeekApp(Asks.Short(g.First().ItemName), g.Count()))
                .OrderByDescending(a => a.Times).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).Take(MaxApps).ToList(),
            Asked = asks.Count,
            Allowed = asks.Count(r => r.Allowed),
            Declined = asks.Count(r => r is { Allowed: false, Declined: true }),
        };
    }

    private sealed class Request
    {
        public DateTimeOffset At;
        public bool Allowed, Declined;
    }

    /// <summary>What Activity calls a parent allowing everything, which answers whatever is waiting.</summary>
    private const string Everything = "Everything";

    /// <summary>Puts each answer with what was asked. Activity keeps them as lines of their own.</summary>
    private static List<Request> Requests(List<ActivityEntry> oldestFirst)
    {
        var requests = new List<Request>();
        var waiting = new Dictionary<string, Request>(StringComparer.Ordinal);
        foreach (var moment in oldestFirst.Where(e => e.Kind is ActivityType.Asked or ActivityType.Allowed or ActivityType.Declined).GroupBy(e => (e.At, Asked: e.Kind == ActivityType.Asked)))
        {
            // FocusGuard forgets a request after 12 hours, so what a parent allows later isn't an answer to it.
            foreach (var old in waiting.Where(w => moment.Key.At - w.Value.At > TimeSpan.FromHours(12)).Select(w => w.Key).ToList()) waiting.Remove(old);
            if (moment.Key.Asked)
            {
                var names = moment.Select(e => e.ItemName).Distinct().ToList();
                // Asked again before there was an answer: still the same request.
                var request = names.All(waiting.ContainsKey) ? waiting[names[0]] : null;
                if (request is null) requests.Add(request = new Request());
                if (request.At == default) request.At = moment.Key.At;
                foreach (var name in names) waiting[name] = request;
                continue;
            }
            foreach (var answer in moment)
            {
                if (waiting.Remove(answer.ItemName, out var request))
                {
                    if (answer.Kind == ActivityType.Allowed) request.Allowed = true; else request.Declined = true;
                }
                else if (answer is { Kind: ActivityType.Allowed, ItemName: Everything })
                {
                    foreach (var one in waiting.Values) one.Allowed = true;
                    waiting.Clear();
                }
            }
        }
        return requests;
    }
}

/// <summary>This week so far and the one before, with the time it is where the rules are.</summary>
public sealed record Weeks(DateTimeOffset Now, WeekSummary This, WeekSummary Last)
{
    /// <summary>The summary goes out on Sunday from this hour, and never later in the day than <see cref="LastHour"/>.</summary>
    internal const int SundayHour = 18, FirstHour = 9, LastHour = 21;

    public static Weeks Of(LimiterState state, LimiterConfig config, IEnumerable<ActivityEntry> entries, TimeZoneInfo zone, DateTimeOffset now)
    {
        var list = entries.ToList();
        var monday = Monday(now, zone);
        return new(TimeZoneInfo.ConvertTime(now, zone), WeekSummary.Of(monday, state, config, list, zone), WeekSummary.Of(monday.AddDays(-7), state, config, list, zone));
    }

    /// <summary>The Monday of the week it is now.</summary>
    public static DateOnly Monday(DateTimeOffset now, TimeZoneInfo zone)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).Date);
        return today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
    }

    /// <summary>
    /// The week to tell a phone about now, or null. That is this week on Sunday evening. If the PC was off then, it is last
    /// week, until Wednesday.
    /// </summary>
    /// <param name="told">The Monday of the week the phone was last told about.</param>
    /// <param name="connected">When the phone was connected: it isn't told about a week that was over by then.</param>
    public WeekSummary? ToTell(DateOnly? told, DateTimeOffset connected)
    {
        if (Now.Hour < FirstHour || Now.Hour >= LastHour) return null;
        var week = Now.DayOfWeek switch
        {
            DayOfWeek.Sunday when Now.Hour >= SundayHour => This,
            DayOfWeek.Monday or DayOfWeek.Tuesday or DayOfWeek.Wednesday => Last,
            _ => null,
        };
        if (week is null || told >= week.From || week.IsEmpty || week.TimeFrom > week.To) return null;
        return DateOnly.FromDateTime(connected.ToOffset(Now.Offset).Date) <= week.To ? week : null;
    }

    /// <param name="child">Null when the PC doesn't know whose it is.</param>
    public static (string Title, string Body) Notification(WeekSummary week, string? child, string pcName)
    {
        var parts = new List<string>();
        if (week.Groups.Count > 0)
            parts.Add(string.Join(", ", week.Groups.Take(3).Select(g => $"{g.Name} {Short(g.Minutes)}")) + (week.Groups.Count > 3 ? $" and {week.Groups.Count - 3} more" : ""));
        var closed = new[] { Count(week.AppsClosed, "app"), Count(week.SitesClosed, "website") }.OfType<string>().ToList();
        if (closed.Count > 0) parts.Add($"{string.Join(" and ", closed)} closed");
        if (week.Asked > 0) parts.Add($"{Count(week.Asked, "request")} for more time, {(week.Allowed == 0 ? "none" : week.Allowed.ToString(CultureInfo.InvariantCulture))} allowed");
        return (child is null ? $"The week on {pcName}" : $"{FirstLook.Whose(child)} week on the PC", string.Join(". ", parts) + ".");
    }

    private static string? Count(int n, string what) => n == 0 ? null : $"{n} {what}{(n == 1 ? "" : "s")}";

    /// <summary>"45 min", "2h" or "6h 20m", the same as in the phone app.</summary>
    private static string Short(int minutes) => minutes < 60 ? $"{minutes} min" : minutes % 60 == 0 ? $"{minutes / 60}h" : $"{minutes / 60}h {minutes % 60}m";
}

/// <summary>Keeps how long each app group was open on each day, however it was allowed. Daily limits go by <see cref="GroupUsage"/> instead.</summary>
public static class OpenTime
{
    /// <summary>Enough for this week and the last one.</summary>
    public const int KeepDays = 14;

    public static DateOnly? Day(string? key) =>
        DateOnly.TryParseExact(key, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    /// <param name="today">The local day, as yyyy-MM-dd.</param>
    public static LimiterState Add(LimiterState state, string today, IReadOnlyCollection<string> groupIds, int seconds)
    {
        if (groupIds.Count == 0 || seconds <= 0) return state.OpenTimeSince is null ? state with { OpenTimeSince = today } : state;
        var map = new Dictionary<string, int>(state.OpenTime.FirstOrDefault(d => d.Day == today)?.Seconds ?? new());
        foreach (var id in groupIds.Distinct()) map[id] = map.GetValueOrDefault(id) + seconds;
        var oldest = Day(today)?.AddDays(1 - KeepDays);
        return state with
        {
            OpenTimeSince = state.OpenTimeSince ?? today,
            OpenTime = state.OpenTime.Where(d => d.Day != today && Day(d.Day) >= oldest).Append(new GroupUsage { Day = today, Seconds = map }).ToList(),
        };
    }
}
