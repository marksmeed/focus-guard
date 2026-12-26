using System.Text.Json;

namespace FocusGuard.Core;

/// <summary>Someone signed in to Windows.</summary>
/// <param name="Session">The number of their Windows session.</param>
/// <param name="Since">When they signed in, by Windows' clock. Unlocking the screen or waking the PC doesn't change it.</param>
public sealed record SignedInPerson(int Session, string Name, DateTimeOffset Since);

/// <summary>Who was signed in at the last look, kept in a file so that a restart doesn't look like everyone signing in again.</summary>
public sealed record SignInNotes(DateTimeOffset LookedAt, List<SignedInPerson> People)
{
    public static SignInNotes? Load(string path)
    {
        try { return File.Exists(path) && JsonSerializer.Deserialize<SignInNotes>(File.ReadAllText(path)) is { People: not null } notes ? notes : null; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    public void Save(string path)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this));
        File.Move(temp, path, overwrite: true);
    }
}

/// <summary>Compares who is signed in from one look to the next, for the Activity page.</summary>
public sealed class SignInTracker
{
    /// <summary>With longer than this between two looks, someone may have left well after they were last seen.</summary>
    public static readonly TimeSpan LongGap = TimeSpan.FromSeconds(90);
    public const string AboutThen = "At about this time. The PC was turned off, or FocusGuard wasn't running";

    /// <summary>
    /// After a restart Windows can sign the last person in by itself and lock the screen, a moment later. So signing in is
    /// only noted after this long, with its own time, and says so when the screen was locked by then.
    /// </summary>
    public static readonly TimeSpan LockWait = TimeSpan.FromSeconds(10);
    /// <summary>Someone who signed in longer ago than this when first seen may have locked the screen themselves.</summary>
    private static readonly TimeSpan SeenLate = TimeSpan.FromMinutes(2);
    public const string ByWindows = "The screen was locked, so Windows may have done this by itself after a restart";

    /// <summary>Signed in, but not noted yet: when, when that was found, and whether the screen was locked since.</summary>
    private readonly Dictionary<(int Session, DateTimeOffset Since), (DateTimeOffset At, DateTimeOffset Found, bool Late, bool Locked)> _new = new();
    /// <summary>Those signed in, and when each was last seen.</summary>
    private readonly Dictionary<(int Session, DateTimeOffset Since), (string Name, DateTimeOffset Seen, bool Missed)> _here = new();
    private DateTimeOffset? _lookedAt;
    private bool _first = true;

    /// <param name="notes">What was kept from before a restart. Null the first time FocusGuard runs: whoever is here then isn't news.</param>
    public SignInTracker(SignInNotes? notes)
    {
        if (notes is null) return;
        _lookedAt = notes.LookedAt;
        foreach (var p in notes.People) _here[(p.Session, p.Since)] = (p.Name, notes.LookedAt, false);
    }

    /// <summary>What to keep for after a restart. Without anyone not noted yet, so they are found again then.</summary>
    public SignInNotes Notes => new(_lookedAt ?? DateTimeOffset.MinValue, _here.Where(p => !_new.ContainsKey(p.Key)).Select(p => new SignedInPerson(p.Key.Session, p.Value.Name, p.Key.Since)).ToList());

    /// <summary>Takes in who is signed in now, and returns what to add to Activity, oldest first.</summary>
    /// <param name="now">The real time.</param>
    /// <param name="windowsNow">The time on Windows' clock, which <see cref="SignedInPerson.Since"/> goes by.</param>
    /// <param name="locked">The sessions with a locked screen, while the PC hasn't been on for long. Null when it has.</param>
    public List<ActivityEntry> Look(IReadOnlyCollection<SignedInPerson> people, DateTimeOffset now, DateTimeOffset windowsNow, IReadOnlySet<int>? locked = null)
    {
        var news = new List<ActivityEntry>();
        var present = people.Select(p => (p.Session, p.Since)).ToHashSet();
        foreach (var (key, was) in _here.ToList())
        {
            if (present.Contains(key)) continue;
            // Gone twice in a row, in case Windows just didn't answer once.
            if (!was.Missed) { _here[key] = was with { Missed = true }; continue; }
            _here.Remove(key);
            Note(key, was.Name);
            var gap = _lookedAt is { } last && last - was.Seen > LongGap;
            // Just after they were last seen, so it never has the same time as signing in and the list keeps the two in order.
            var at = was.Seen.AddMilliseconds(1);
            news.Add(new ActivityEntry(at < now ? at : now, ActivityType.SignedOut, was.Name, gap ? AboutThen : null));
        }
        foreach (var p in people)
        {
            var key = (p.Session, p.Since);
            if (!_here.ContainsKey(key) && _lookedAt is { } last)
            {
                // Someone found at a restart signed in while nothing was looking, so Windows' time for it is the best there is.
                var at = _first ? now - (windowsNow - p.Since) : now;
                if (at < last) at = last;
                _new[key] = (at < now ? at : now, now, windowsNow - p.Since > SeenLate, false);
            }
            _here[key] = (p.Name, now, false);
            if (!_new.TryGetValue(key, out var found)) continue;
            if (!found.Late && locked?.Contains(p.Session) == true) _new[key] = found with { Locked = true };
            if (now - found.Found >= LockWait) Note(key, p.Name);
        }
        _lookedAt = now;
        _first = false;
        return news.OrderBy(e => e.At).ToList();

        void Note((int, DateTimeOffset) key, string name)
        {
            if (_new.Remove(key, out var found)) news.Add(new ActivityEntry(found.At, ActivityType.SignedIn, name, found.Locked ? ByWindows : null));
        }
    }
}
