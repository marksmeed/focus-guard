namespace FocusGuard.Core;

/// <summary>What the About page says after a parent asked FocusGuard to look for newer lists.</summary>
public static class ListCheck
{
    /// <param name="before">The lists in use when the check started.</param>
    /// <param name="after">The lists in use now.</param>
    /// <param name="missed">The names of the lists that couldn't be looked at.</param>
    public static string Result(IReadOnlyList<ListInUse> before, IReadOnlyList<ListInUse> after, IReadOnlyCollection<string> missed)
    {
        if (after.Count > 0 && after.All(l => missed.Contains(l.Name))) return "Couldn't check just now. Is this PC online?";
        var newer = after.Where(l => before.FirstOrDefault(b => b.Name == l.Name) is { } old && l.Version > old.Version).Select(l => l.Name).ToList();
        var failed = missed.Count > 0 ? $"Couldn't check: {string.Join(", ", missed)}." : null;
        var found = newer.Count > 0 ? $"Updated just now: {string.Join(", ", newer)}." : failed is null ? "All lists are up to date." : "The other lists are up to date.";
        return failed is null ? found : newer.Count > 0 ? $"{found} {failed}" : $"{failed} {found}";
    }
}
