namespace FocusGuard.Core;

/// <summary>One school day on the lock screen, with every child's lessons beside each other.</summary>
/// <param name="Title">"Tomorrow, Friday".</param>
public sealed record LockScreenDay(DateOnly Date, string Title, List<LockScreenChild> Children);

/// <param name="Name">Empty when there is only one child, who may not have a name.</param>
/// <param name="Text">Instead of lessons, when there are none that day.</param>
public sealed record LockScreenChild(string Name, string? Text, List<LessonLine> Lessons);

/// <summary>
/// The lessons on the screen outside the account hours. Nobody has said which child is signing in there, so it shows all of
/// them, and only the days on which at least one has lessons.
/// </summary>
/// <param name="Start">The day to show first: the first one with a lesson that isn't over.</param>
/// <param name="From">"From GO 4 Schools".</param>
public sealed record LockScreenLessons(List<LockScreenDay> Days, int Start, string From)
{
    /// <summary>Null when no lessons are known.</summary>
    public static LockScreenLessons? For(HomeworkCard? card)
    {
        if (card is null) return null;
        // In the order the parent gave them. Someone without lessons on any day isn't there.
        var order = card.Children.Select(c => c.Id).ToList();
        var children = card.Lessons.Where(l => l.Days.Any(d => d.Lessons.Count > 0)).GroupBy(l => l.Child).OrderBy(g => order.IndexOf(g.Key)).ToList();
        if (children.Count == 0) return null;
        string Name(string id) => card.Children.FirstOrDefault(c => c.Id == id)?.Name ?? "";
        LockScreenChild Child(IGrouping<string, LessonsCard> child, DateOnly date)
        {
            var days = child.SelectMany(l => l.Days).Where(d => d.Date == date).ToList();
            var lessons = days.SelectMany(d => d.Lessons).OrderBy(l => l.At, StringComparer.Ordinal).ToList();
            return new(Name(child.Key), lessons.Count > 0 ? null : days.FirstOrDefault()?.Text ?? "Not here yet.", lessons);
        }
        var days = children.SelectMany(g => g).SelectMany(l => l.Days).Where(d => d.Date is not null && d.Lessons.Count > 0)
            .GroupBy(d => d.Date!.Value).OrderBy(g => g.Key)
            .Select(g => new LockScreenDay(g.Key, g.First().Title, children.Select(c => Child(c, g.Key)).ToList())).ToList();
        if (days.Count == 0) return null;
        var start = days.FindIndex(d => d.Children.Any(c => c.Lessons.Any(l => !l.Over)));
        return new(days, start < 0 ? days.Count - 1 : start, string.Join(", ", children.SelectMany(g => g).Select(l => l.From).Distinct()));
    }
}
