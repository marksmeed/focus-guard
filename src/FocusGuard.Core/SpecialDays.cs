namespace FocusGuard.Core;

/// <summary>A school holiday or a one-off day such as a birthday. Weekend times and limits apply, and homework mode doesn't start by itself.</summary>
public sealed record SpecialDay
{
    public string Id { get; init; } = "";
    /// <summary>What the parent called it, e.g. "Christmas holidays". The child sees it.</summary>
    public string Name { get; init; } = "";
    public DateOnly From { get; init; }
    /// <summary>The last day, included. The same as <see cref="From"/> for one day.</summary>
    public DateOnly To { get; init; }
}

/// <summary>Adding and taking out holidays, and which days they cover.</summary>
public static class SpecialDays
{
    public const int MaxNameLength = 40;
    /// <summary>Longer than any school holiday, so a mistyped year can't switch the school-day rules off for good.</summary>
    public const int MaxLength = 70;
    public const int Most = 50;

    public static bool Includes(LimiterConfig config, DateTime date) => On(config, DateOnly.FromDateTime(date)) is not null;

    /// <summary>The holiday that covers a day, or null.</summary>
    public static SpecialDay? On(LimiterConfig config, DateOnly date) => config.SpecialDays.FirstOrDefault(d => d.From <= date && date <= d.To);

    /// <summary>Those that aren't over yet, soonest first.</summary>
    public static List<SpecialDay> Current(LimiterConfig config, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        var today = Today(now, zone);
        return config.SpecialDays.Where(d => d.To >= today).OrderBy(d => d.From).ThenBy(d => d.To).ToList();
    }

    /// <summary>Adds one, and forgets those that ended more than a week ago.</summary>
    public static LimiterConfig Add(LimiterConfig config, SpecialDay day, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        var today = Today(now, zone);
        var name = string.Join(' ', (day.Name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (name.Length == 0) name = day.From == day.To ? "Day off" : "Holiday";
        if (name.Length > MaxNameLength) throw new ArgumentException($"Use a name of up to {MaxNameLength} letters.");
        if (day.To < day.From) throw new ArgumentException("The last day is before the first day.");
        if (day.To < today) throw new ArgumentException("Those days are already over.");
        if (day.From > today.AddYears(2)) throw new ArgumentException("Choose a day in the next two years.");
        if (day.To.DayNumber - day.From.DayNumber >= MaxLength) throw new ArgumentException($"Choose up to {MaxLength} days at a time.");
        var kept = config.SpecialDays.Where(d => d.To >= today.AddDays(-7)).ToList();
        if (kept.FirstOrDefault(d => d.From <= day.To && day.From <= d.To) is { } other) throw new ArgumentException($"Some of those days are already in “{other.Name}”. Remove that one first.");
        if (kept.Count >= Most) throw new ArgumentException("That is as many as FocusCollie can keep. Remove one first.");
        return config with { SpecialDays = kept.Append(day with { Id = Guid.NewGuid().ToString("N")[..8], Name = name }).OrderBy(d => d.From).ToList() };
    }

    public static LimiterConfig Remove(LimiterConfig config, string? id)
    {
        if (config.SpecialDays.All(d => d.Id != id)) throw new ArgumentException("That is no longer on the list.");
        return config with { SpecialDays = config.SpecialDays.Where(d => d.Id != id).ToList() };
    }

    /// <summary>"Thursday 24 December" or "19 December to 3 January".</summary>
    public static string Dates(SpecialDay day)
    {
        var culture = System.Globalization.CultureInfo.GetCultureInfo("en-GB");
        string Short(DateOnly d) => d.ToString(day.From.Year == day.To.Year ? "d MMMM" : "d MMMM yyyy", culture);
        return day.From == day.To ? day.From.ToString("dddd d MMMM", culture) : $"{Short(day.From)} to {Short(day.To)}";
    }

    private static DateOnly Today(DateTimeOffset now, TimeZoneInfo? zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone ?? TimeZoneInfo.Local).DateTime);
}
