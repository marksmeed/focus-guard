namespace FocusGuard.Core;

/// <summary>
/// Remembers, per person, when the stuck-app warning last ended, so a quick reopen of a stuck app skips straight past the
/// one-minute warning instead of giving it again (each fresh start otherwise gets the short tries plus the minute's notice).
/// A reprieve does not count as the app going away, so when the reprieve ends the warning still comes.
/// </summary>
public sealed class StuckWarnings
{
    /// <summary>A reopen within this long of the last warning ending skips the next warning.</summary>
    public static readonly TimeSpan Again = TimeSpan.FromMinutes(30);

    private sealed class Person
    {
        public bool Stuck;
        public bool Warned;
        public long EndedAt = long.MinValue;
    }

    private readonly Dictionary<string, Person> _people = new();

    private Person Of(string who) => _people.TryGetValue(who, out var p) ? p : _people[who] = new Person();

    /// <summary>
    /// A fresh stick: the app wasn't stuck last look and is now. Reads the stored state; does not change it (Note does).
    /// </summary>
    public bool JustStuck(string who, bool stuck) => stuck && !Of(who).Stuck;

    /// <summary>
    /// Before the lock check: whether to skip the one-minute warning now. True only at a fresh stick (the app wasn't stuck
    /// last look) that follows a warning within the last <see cref="Again"/>. Reads the stored state; does not change it.
    /// </summary>
    public bool SkipWarning(string who, bool stuck, long now)
    {
        var p = Of(who);
        var fresh = stuck && !p.Stuck;
        return fresh && p.EndedAt != long.MinValue && now - p.EndedAt < (long)Again.TotalMilliseconds;
    }

    /// <summary>After the lock check: record whether a stuck warning or cover is showing, and when an episode ends.</summary>
    public void Note(string who, bool stuck, bool warningShown, long now)
    {
        var p = Of(who);
        if (warningShown) p.Warned = true;
        if (!stuck && p.Stuck)
        {
            if (p.Warned) p.EndedAt = now; // The app went away after we'd warned: start the 30-minute clock.
            p.Warned = false;
        }
        p.Stuck = stuck;
    }

    /// <summary>Drops people no longer signed in, so a returning account starts fresh.</summary>
    public void Forget(IReadOnlyCollection<string> people)
    {
        foreach (var gone in _people.Keys.Where(k => !people.Contains(k)).ToList()) _people.Remove(gone);
    }
}
