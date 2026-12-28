using System.Globalization;
using System.Text.Json.Serialization;

namespace FocusGuard.Core;

/// <summary>Where a homework website keeps the child's lessons, a week at a time, as plain CSS selectors. Never code.</summary>
public sealed record LessonsReading
{
    /// <summary>The tab to choose first.</summary>
    [JsonPropertyName("tab")] public string Tab { get; init; } = "";
    /// <summary>Which week is showing. Its text starts with the first day, in <see cref="WeekFormat"/>.</summary>
    [JsonPropertyName("week")] public string Week { get; init; } = "";
    [JsonPropertyName("weekFormat")] public string WeekFormat { get; init; } = "";
    /// <summary>One for each day of the week.</summary>
    [JsonPropertyName("days")] public string Days { get; init; } = "";
    // These are looked for inside each day.
    /// <summary>The start of the day's name in English, such as "Mo".</summary>
    [JsonPropertyName("day")] public string Day { get; init; } = "";
    /// <summary>There when school is closed.</summary>
    [JsonPropertyName("closed")] public string Closed { get; init; } = "";
    [JsonPropertyName("lessons")] public string Lessons { get; init; } = "";
    // And these inside each lesson.
    [JsonPropertyName("from")] public string From { get; init; } = "";
    [JsonPropertyName("to")] public string To { get; init; } = "";
    [JsonPropertyName("subject")] public string Subject { get; init; } = "";
    [JsonPropertyName("room")] public string Room { get; init; } = "";
    /// <summary>The button that shows the week after.</summary>
    [JsonPropertyName("next")] public string Next { get; init; } = "";

    public IEnumerable<string> Parts() => new[] { Tab, Week, WeekFormat, Days, Day, Closed, Lessons, From, To, Subject, Room, Next };
}

public sealed record Lesson(TimeOnly From, TimeOnly To, string Subject, string Room);

/// <summary>A day as the website had it.</summary>
public sealed record SchoolDay
{
    public DateOnly Date { get; init; }
    public bool Closed { get; init; }
    public List<Lesson> Lessons { get; init; } = new();
}

/// <summary>The lessons read from one website, kept with the homework from it.</summary>
public sealed record LessonBook
{
    public DateTimeOffset ReadAt { get; init; }
    public List<SchoolDay> Days { get; init; } = new();
}

/// <summary>One week as the page has it.</summary>
public sealed record LessonsPage
{
    public string? Week { get; init; }
    public List<LessonsPageDay> Days { get; init; } = new();
}

public sealed record LessonsPageDay
{
    public string? Day { get; init; }
    public bool Closed { get; init; }
    public List<LessonsPageLesson> Lessons { get; init; } = new();
}

public sealed record LessonsPageLesson
{
    public string? From { get; init; }
    public string? To { get; init; }
    public string? Subject { get; init; }
    public string? Room { get; init; }
}

/// <summary>One day on the "Lessons" card, in the words the child sees.</summary>
public sealed record LessonsDay
{
    /// <summary>Null when it isn't about one day.</summary>
    public DateOnly? Date { get; init; }
    /// <summary>"Tomorrow, Wednesday".</summary>
    public string Title { get; init; } = "";
    /// <summary>Instead of lessons, when there are none to show.</summary>
    public string? Text { get; init; }
    public List<LessonLine> Lessons { get; init; } = new();
}

/// <param name="Over">It has finished.</param>
public sealed record LessonLine(string At, string Subject, string Room, bool Over);

/// <summary>The "Lessons" card on the child's page, from one website.</summary>
public sealed record LessonsCard
{
    public string Child { get; init; } = "";
    /// <summary>"From GO 4 Schools", and when, if that wasn't today.</summary>
    public string From { get; init; } = "";
    public LessonsDay Today { get; init; } = new();
    /// <summary>Why there is no school today, in a few words. Null when there is, and when that isn't known.</summary>
    public string? NoSchool { get; init; }
    /// <summary>The next day with lessons.</summary>
    public LessonsDay Next { get; init; } = new();
    /// <summary>Every day that is known, from today. Weekends only when there is something on them, or it is one now.</summary>
    public List<LessonsDay> Days { get; init; } = new();

    /// <summary>The days after today that have lessons, to look through one by one.</summary>
    [JsonIgnore] public List<LessonsDay> Later => Days.Where(d => d.Date > Today.Date && d.Lessons.Count > 0).ToList();
}

/// <summary>The child's lessons today and on the next school day.</summary>
public static class SchoolLessons
{
    /// <summary>How many weeks are looked at for the next school day. Enough for Christmas and Easter, but not the summer.</summary>
    public const int MostWeeks = 4;
    private const int MostLessons = 20, MostDays = 7 * (MostWeeks + 1), MaxSubject = 40, MaxRoom = 20;
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-GB");

    /// <summary>Reads a week the tray took from the page. Null when any of it isn't as expected, so a lesson is never left out unnoticed.</summary>
    public static List<SchoolDay>? FromPage(LessonsReading reading, LessonsPage page)
    {
        // "Mon, 4 Jan 2027 - Fri, 8 Jan 2027"
        var text = ChildHomework.Clean(page.Week, 100).Split(" - ")[0];
        if (!DateOnly.TryParseExact(text, reading.WeekFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var first) && !DateOnly.TryParseExact(text, reading.WeekFormat, English, DateTimeStyles.None, out first)) return null;
        var days = new List<SchoolDay>();
        foreach (var day in page.Days)
        {
            var name = ChildHomework.Clean(day.Day, 20);
            if (name.Length < 2) return null;
            var at = Enumerable.Range(0, 7).Select(first.AddDays).Where(d => d.ToString("dddd", English).StartsWith(name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (at.Count != 1 || days.Any(d => d.Date == at[0])) return null;
            var lessons = new List<Lesson>();
            foreach (var lesson in day.Lessons)
            {
                if (Time(lesson.From) is not { } from || Time(lesson.To) is not { } to || to <= from || ChildHomework.Clean(lesson.Subject, MaxSubject) is not { Length: > 0 } subject) return null;
                lessons.Add(new(from, to, subject, ChildHomework.Clean(lesson.Room, MaxRoom)));
            }
            days.Add(new SchoolDay { Date = at[0], Closed = day.Closed, Lessons = lessons });
        }
        return days.Count > 0 ? days : null;
    }

    private static TimeOnly? Time(string? text) => TimeOnly.TryParseExact(ChildHomework.Clean(text, 20), new[] { "HH:mm", "H:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : null;

    /// <summary>
    /// It goes up to the end of next week, so the child can look a few days ahead, and there is a later day with lessons.
    /// The weeks after that don't need to be read.
    /// </summary>
    public static bool HasEnough(IReadOnlyCollection<SchoolDay> days, DateOnly today)
    {
        var nextFriday = today.AddDays(11 - ((int)today.DayOfWeek + 6) % 7);
        return days.Any(d => d.Date > today && d.Lessons.Count > 0) && days.Any(d => d.Date >= nextFriday);
    }

    /// <summary>Takes in what the tray read. Any program the child runs can send this, so it is only ever short text for this card.</summary>
    internal static LessonBook? Take(LessonBook? before, List<SchoolDay> read, DateTimeOffset now, DateOnly today)
    {
        if (read.Count is 0 or > MostDays || read.Any(d => d?.Lessons is null || d.Lessons.Count > MostLessons || d.Lessons.Any(l => l is null))) return before;
        var last = today.AddDays(MostDays);
        var days = read.Where(d => d.Date >= today && d.Date <= last).DistinctBy(d => d.Date)
            .Select(d => d with { Lessons = d.Lessons.Select(l => l with { Subject = ChildHomework.Clean(l.Subject, MaxSubject), Room = ChildHomework.Clean(l.Room, MaxRoom) }).OrderBy(l => l.From).ToList() });
        // When it couldn't get as far as last time, the days after that are still the best there is.
        var end = read.Max(d => d.Date);
        return new LessonBook { ReadAt = now, Days = days.Concat(before?.Days.Where(d => d.Date > end && d.Date <= last) ?? Array.Empty<SchoolDay>()).OrderBy(d => d.Date).ToList() };
    }

    /// <param name="book">Null when they haven't been read yet.</param>
    internal static LessonsCard Card(string child, string website, LessonBook? book, DateTime now, Func<DateTimeOffset, DateTime> local)
    {
        var today = DateOnly.FromDateTime(now);
        LessonsDay Day(DateOnly date, SchoolDay? day, string otherwise) => new()
        {
            Date = date,
            Title = date == today ? $"Today, {date.ToString("dddd", English)}" : date == today.AddDays(1) ? $"Tomorrow, {date.ToString("dddd", English)}" : date.ToString(date < today.AddDays(7) ? "dddd" : "dddd d MMMM", English),
            Text = day is null ? otherwise : day.Lessons.Count > 0 ? null : day.Closed ? "School is closed." : $"No lessons on {website}.",
            Lessons = (day?.Lessons ?? new()).Select(l => new LessonLine(l.From.ToString("HH:mm", English), l.Subject, l.Room, day!.Date == today && l.To <= TimeOnly.FromDateTime(now))).ToList(),
        };
        const string notYet = "Not here yet. FocusCollie tries again by itself.";
        var days = book?.Days ?? new();
        bool Weekend(DateOnly date) => date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
        var todays = days.FirstOrDefault(d => d.Date == today);
        var first = Day(today, todays, book is not null && Weekend(today) ? "It’s the weekend." : notYet);
        var later = days.Where(d => d.Date > today && (d.Lessons.Count > 0 || !Weekend(d.Date))).OrderBy(d => d.Date).Select(d => Day(d.Date, d, notYet)).ToList();
        var known = days.Where(d => d.Date > today).Select(d => (DateOnly?)d.Date).Max();
        return new LessonsCard
        {
            Child = child,
            From = $"From {website}" + (book is not null && DateOnly.FromDateTime(local(book.ReadAt)) is var read && read < today ? $", checked {(read == today.AddDays(-1) ? "yesterday" : read.ToString("d MMMM", English))}" : ""),
            Today = first,
            NoSchool = first.Lessons.Count > 0 || book is null ? null
                : Weekend(today) ? "It’s the weekend"
                : todays is null ? null
                : todays.Closed ? "School is closed today" : $"No lessons today on {website}",
            Next = later.FirstOrDefault(d => d.Lessons.Count > 0) ?? new LessonsDay { Title = "Next school day", Text = known is { } until ? $"No lessons up to {until.ToString("dddd d MMMM", English)}." : notYet },
            Days = later.Prepend(first).ToList(),
        };
    }
}
