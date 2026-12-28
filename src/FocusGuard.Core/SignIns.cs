using System.Text.Json;

namespace FocusGuard.Core;

/// <summary>Someone signed in to Windows.</summary>
/// <param name="Session">The number of their Windows session.</param>
/// <param name="Since">When they signed in, by Windows' clock. Unlocking the screen or waking the PC doesn't change it.</param>
/// <param name="Locked">Their screen isn't in use: it is locked, or someone else is using the PC.</param>
public sealed record SignedInPerson(int Session, string Name, DateTimeOffset Since, bool Locked = false);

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

/// <summary>Compares who is signed in, and whose screen is locked, from one look to the next, for the Activity page.</summary>
public sealed class SignInTracker
{
    /// <summary>With longer than this between two looks, someone may have left well after they were last seen.</summary>
    public static readonly TimeSpan LongGap = TimeSpan.FromSeconds(90);
    public const string AboutThen = "At about this time. The PC was turned off, or FocusCollie wasn't running";

    /// <summary>
    /// After a restart Windows can sign the last person in by itself and lock the screen, a moment later. So signing in is
    /// only noted after this long, with its own time, and says so when the screen was locked by then.
    /// </summary>
    public static readonly TimeSpan LockWait = TimeSpan.FromSeconds(10);
    /// <summary>Someone who signed in longer ago than this when first seen may have locked the screen themselves.</summary>
    private static readonly TimeSpan SeenLate = TimeSpan.FromMinutes(2);
    /// <summary>For this long after the PC started, a locked screen may be Windows signing someone in by itself. Installing an update can take a while.</summary>
    public static readonly TimeSpan JustStarted = TimeSpan.FromMinutes(30);
    public const string ByWindows = "The screen was locked, so Windows may have done this by itself after a restart";

    public const string BeforeSleep = "At about this time. The PC went to sleep, or FocusCollie wasn't running";
    public const string UnlockedBefore = "At this time or before. The PC was asleep, or FocusCollie wasn't running";

    /// <summary>Whose screen was locked at the last look, and since when it looks different from that.</summary>
    private readonly Dictionary<(int Session, DateTimeOffset Since), (bool Locked, (DateTimeOffset At, bool Gap)? Change)> _screens = new();
    /// <summary>Signed in, but not noted yet: when, when that was found, and whether the screen was locked since.</summary>
    private readonly Dictionary<(int Session, DateTimeOffset Since), (DateTimeOffset At, DateTimeOffset Found, bool Late, bool Locked)> _new = new();
    /// <summary>Those signed in, and when each was last seen.</summary>
    private readonly Dictionary<(int Session, DateTimeOffset Since), (string Name, DateTimeOffset Seen, bool Missed)> _here = new();
    private DateTimeOffset? _lookedAt;
    private bool _first = true;
    /// <summary>When looking began again after a long gap. Turning the PC on with Windows' Fast Startup looks like that, not like a start.</summary>
    private DateTimeOffset? _backAt;

    /// <summary>What the Sign-ins filter shows.</summary>
    public static bool IsOne(ActivityType kind) => kind is ActivityType.SignedIn or ActivityType.SignedOut || IsScreen(kind);
    /// <summary>Locking and unlocking, which can happen many times a day.</summary>
    public static bool IsScreen(ActivityType kind) => kind is ActivityType.ScreenLocked or ActivityType.ScreenUnlocked;

    /// <summary>The newest entries for a list, with no more than <paramref name="screens"/> about locking, so those don't push out the rest.</summary>
    public static List<ActivityEntry> Newest(IEnumerable<ActivityEntry> newestFirst, int max, int screens) =>
        newestFirst.Where(e => !IsScreen(e.Kind) || screens-- > 0).Take(max).ToList();

    /// <param name="notes">What was kept from before a restart. Null the first time FocusGuard runs: whoever is here then isn't news.</param>
    public SignInTracker(SignInNotes? notes)
    {
        if (notes is null) return;
        _lookedAt = notes.LookedAt;
        foreach (var p in notes.People)
        {
            _here[(p.Session, p.Since)] = (p.Name, notes.LookedAt, false);
            _screens[(p.Session, p.Since)] = (p.Locked, null);
        }
    }

    /// <summary>What to keep for after a restart. Without anyone not noted yet, so they are found again then.</summary>
    public SignInNotes Notes => new(_lookedAt ?? DateTimeOffset.MinValue, _here.Where(p => !_new.ContainsKey(p.Key)).Select(p => new SignedInPerson(p.Key.Session, p.Value.Name, p.Key.Since, _screens.TryGetValue(p.Key, out var s) && s.Locked)).ToList());

    /// <summary>Takes in who is signed in now, and returns what to add to Activity, oldest first.</summary>
    /// <param name="now">The real time.</param>
    /// <param name="windowsNow">The time on Windows' clock, which <see cref="SignedInPerson.Since"/> goes by.</param>
    /// <param name="justStarted">The PC hasn't been on for long, so Windows may have signed someone in by itself.</param>
    public List<ActivityEntry> Look(IReadOnlyCollection<SignedInPerson> people, DateTimeOffset now, DateTimeOffset windowsNow, bool justStarted = false)
    {
        if (_lookedAt is { } previous && now - previous > LongGap) _backAt = now;
        justStarted |= now - _backAt < JustStarted;
        var news = new List<ActivityEntry>();
        var present = people.Select(p => (p.Session, p.Since)).ToHashSet();
        foreach (var (key, was) in _here.ToList())
        {
            if (present.Contains(key)) continue;
            // Gone twice in a row, in case Windows just didn't answer once.
            if (!was.Missed) { _here[key] = was with { Missed = true }; continue; }
            _here.Remove(key);
            _screens.Remove(key);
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
            if (!_new.TryGetValue(key, out var found))
            {
                Screen(key, p);
                continue;
            }
            if (!found.Late && justStarted && p.Locked) _new[key] = found = found with { Locked = true };
            if (now - found.Found < LockWait) continue;
            Note(key, p.Name);
            // What the entry says about the lock isn't said again. Any other lock is noted from the next look on.
            _screens[key] = (found.Locked, null);
        }
        _lookedAt = now;
        _first = false;
        return news.OrderBy(e => e.At).ToList();

        void Screen((int, DateTimeOffset) key, SignedInPerson p)
        {
            if (!_screens.TryGetValue(key, out var was)) was = (p.Locked, null); // The first time FocusGuard runs.
            if (was.Locked == p.Locked) { _screens[key] = (p.Locked, null); return; }
            // The same twice in a row, in case Windows just didn't answer once.
            if (was.Change is not { } change)
            {
                var gap = _lookedAt is { } before && now - before > LongGap;
                // A PC that locks as it goes to sleep is only seen to be locked once it wakes.
                _screens[key] = (was.Locked, (gap && p.Locked ? _lookedAt!.Value.AddMilliseconds(1) : now, gap));
                return;
            }
            _screens[key] = (p.Locked, null);
            news.Add(p.Locked ? new ActivityEntry(change.At, ActivityType.ScreenLocked, p.Name, change.Gap ? BeforeSleep : null)
                : new ActivityEntry(change.At, ActivityType.ScreenUnlocked, p.Name, change.Gap ? UnlockedBefore : null));
        }

        void Note((int, DateTimeOffset) key, string name)
        {
            if (_new.Remove(key, out var found)) news.Add(new ActivityEntry(found.At, ActivityType.SignedIn, name, found.Locked ? ByWindows : null));
        }
    }
}
