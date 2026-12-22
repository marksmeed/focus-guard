namespace FocusGuard.Core;

/// <summary>
/// When the PC itself can be used by the accounts FocusGuard limits. Outside these times their session is locked, not
/// signed out, so nothing they had open is lost.
/// </summary>
public sealed record PcHours
{
    /// <summary>The id used to ask for, or allow, more time on the PC, in place of an app's rule id.</summary>
    public const string RuleId = "*pc*";
    public const string Name = "PC time";

    /// <summary>Off until a parent has set the times.</summary>
    public bool On { get; init; }

    public List<ScheduleWindow> Schedule { get; init; } = new();

    /// <summary>What the parent sees before choosing their own: every day, 9 in the morning to 9 at night, off.</summary>
    public static PcHours Starter => new() { Schedule = new() { new() { Days = Enum.GetValues<DayOfWeek>().ToList(), Start = new(9, 0), End = new(21, 0) } } };

    /// <summary>Puts new hours in the settings. Hours with no time at all can't be turned on: the PC would never open.</summary>
    public static LimiterConfig Save(LimiterConfig config, PcHours hours)
    {
        if (hours.On && hours.Schedule.All(w => w.Days.Count == 0))
            throw new ArgumentException("Paint at least one time when the PC can be used.");
        return config with { PcHours = hours };
    }
}

/// <summary>What the person at the PC should be told about its hours right now. Only for an account that is limited.</summary>
/// <param name="SecondsLeft">Until the PC locks. Not a time, because the person can change Windows' clock.</param>
/// <param name="SignedInOutside">They signed in outside the hours, so the screen is covered until it locks.</param>
/// <param name="OpensAt">When the PC can next be used.</param>
public sealed record PcTimeLeft(int SecondsLeft, bool SignedInOutside, DateTimeOffset? OpensAt);

public enum PcLockStep
{
    None,
    /// <summary>The hours end soon, or ended without notice: warn, and lock when the time is up.</summary>
    Warn,
    /// <summary>Someone signed in outside the hours: cover the screen, leaving room for the parent PIN, then lock.</summary>
    Cover,
    /// <summary>Lock now.</summary>
    Lock,
}

/// <param name="Changed">True the first time this step is given.</param>
/// <param name="TooMany">They have signed in outside the hours so often that the screen locks at once.</param>
public sealed record PcLockState(PcLockStep Step, DateTimeOffset? At = null, bool Changed = false, bool TooMany = false);

/// <summary>
/// Works out, once a second for each account, whether to warn, cover the screen or lock. Signing straight back in only
/// gives a covered screen for a minute, a few times, so that a parent can type the PIN.
/// </summary>
public sealed class PcLockTracker
{
    /// <summary>How long before the hours end the first warning comes.</summary>
    public static readonly TimeSpan WarnTime = TimeSpan.FromMinutes(10);
    /// <summary>The least warning anyone using the PC gets, for example when a parent ends free time early.</summary>
    public static readonly TimeSpan ShortNotice = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan CoverTime = TimeSpan.FromMinutes(1);
    public const int MaxCovers = 3;
    public static readonly TimeSpan CoverPeriod = TimeSpan.FromMinutes(30);

    private sealed class Person
    {
        public PcLockStep Step;
        public bool WasAllowed;
        public DateTimeOffset? WarnedSince;
        public DateTimeOffset LockAt;
        public readonly List<DateTimeOffset> Covers = new();
    }

    private readonly Dictionary<string, Person> _people = new();

    /// <param name="person">The account, by SID, so that signing out and in again doesn't start afresh.</param>
    /// <param name="inUse">The account's session is on the screen and not locked.</param>
    /// <param name="endsAt">When the hours end, if that is within <see cref="WarnTime"/>.</param>
    public PcLockState Check(string person, bool inUse, bool allowed, DateTimeOffset? endsAt, DateTimeOffset now)
    {
        if (!_people.TryGetValue(person, out var p)) _people[person] = p = new Person();
        var before = p.Step;
        PcLockState Now(PcLockStep step, DateTimeOffset? at = null, bool tooMany = false)
        {
            p.Step = step;
            return new PcLockState(step, at, step != before, tooMany);
        }

        if (!inUse)
        {
            p.WasAllowed = false;
            p.WarnedSince = null;
            return Now(PcLockStep.None);
        }
        if (allowed)
        {
            p.WasAllowed = true;
            if (endsAt is null)
            {
                p.WarnedSince = null;
                return Now(PcLockStep.None);
            }
            p.WarnedSince ??= now;
            return Now(PcLockStep.Warn, endsAt);
        }

        if (p.WasAllowed)
        {
            // The time ran out while they were using the PC.
            p.WasAllowed = false;
            if (p.WarnedSince is { } since && now - since >= ShortNotice - TimeSpan.FromSeconds(5)) return Now(PcLockStep.Lock);
            p.LockAt = now + ShortNotice;
            return Now(PcLockStep.Warn, p.LockAt);
        }
        if (p.Step is PcLockStep.None)
        {
            // They have just signed in or unlocked the screen.
            p.Covers.RemoveAll(c => now - c >= CoverPeriod || c > now);
            if (p.Covers.Count >= MaxCovers) return Now(PcLockStep.Lock, tooMany: true);
            p.Covers.Add(now);
            p.LockAt = now + CoverTime;
            return Now(PcLockStep.Cover, p.LockAt);
        }
        return p.Step is PcLockStep.Lock || now >= p.LockAt ? Now(PcLockStep.Lock) : Now(p.Step, p.LockAt);
    }

    /// <summary>Everyone signed in at the moment. Anyone else has signed out, so what they do next starts with signing in.</summary>
    public void SignedIn(IReadOnlyCollection<string> people)
    {
        foreach (var gone in _people.Keys.Except(people).ToList()) Check(gone, false, false, null, default);
    }

    /// <summary>Forgets everyone, when the hours are turned off or FocusGuard is paused.</summary>
    public void Clear() => _people.Clear();
}
