namespace FocusGuard.Core;

/// <summary>
/// When the PC itself can be used by the accounts FocusGuard limits. Outside these times their session is locked, not
/// signed out, so nothing they had open is lost.
/// </summary>
public sealed record PcHours
{
    /// <summary>The id used to ask for, or allow, more time on the PC, in place of an app's rule id.</summary>
    public const string RuleId = "*pc*";
    public const string Name = "Account hours";
    /// <summary>What a child asks for and a parent allows: "Time on the account is allowed for 30 minutes".</summary>
    public const string MoreTime = "Time on the account";

    /// <summary>Off until a parent has set the times.</summary>
    public bool On { get; init; }

    public List<ScheduleWindow> Schedule { get; init; } = new();

    /// <summary>What the parent sees before choosing their own: every day, 9 in the morning to 9 at night, off.</summary>
    public static PcHours Starter => new() { Schedule = new() { new() { Days = Enum.GetValues<DayOfWeek>().ToList(), Start = new(9, 0), End = new(21, 0) } } };

    /// <summary>The line under the page's title, with the names of the accounts it is about, e.g. "When Sam's account can be used. Yours isn't affected."</summary>
    /// <param name="limited">Accounts on this PC that FocusGuard limits.</param>
    /// <param name="others">Whether the PC has accounts it doesn't limit.</param>
    public static string About(IReadOnlyList<string> limited, bool others)
    {
        var whose = limited.Count switch
        {
            0 => "your child's account",
            1 => $"{limited[0]}'s account",
            2 => $"{limited[0]}'s and {limited[1]}'s accounts",
            _ => "your children's accounts",
        };
        return $"When {whose} can be used.{(others ? " Yours isn't affected." : "")}";
    }

    /// <summary>Puts new hours in the settings. Hours with no time at all can't be turned on: the PC would never open.</summary>
    public static LimiterConfig Save(LimiterConfig config, PcHours hours)
    {
        if (hours.On && hours.Schedule.All(w => w.Days.Count == 0))
            throw new ArgumentException("Paint at least one time when the account can be used.");
        return config with { PcHours = hours };
    }
}

/// <summary>A lock put on by a parent, until a parent takes it off or the time they chose.</summary>
/// <param name="By">The phone it came from. Null at the PC.</param>
/// <param name="Until">When it ends by itself. Null while no parent has chosen that.</param>
public sealed record ParentLock(DateTimeOffset At, string? By = null, DateTimeOffset? Until = null)
{
    /// <summary>The longest a parent can choose. "Tomorrow at 09:00" has to fit in it.</summary>
    public const int MaxMinutes = 2 * 24 * 60;

    public bool Holds(DateTimeOffset at) => !(Until <= at);

    /// <summary>The same lock with an end that many minutes from now, on the whole minute, or with none for 0.</summary>
    public ParentLock EndingIn(int minutes, DateTimeOffset now)
    {
        if (minutes is < 0 or > MaxMinutes) throw new ArgumentException("Choose an end time within two days.");
        if (minutes == 0) return this with { Until = null };
        var end = now.AddMinutes(minutes);
        end = end.AddTicks(-(end.Ticks % TimeSpan.TicksPerMinute));
        return this with { Until = end > now ? end : now.AddMinutes(1) };
    }
}

/// <summary>Why a session is being covered or locked, which changes what the cover and the alerts say.</summary>
public enum PcLockReason
{
    /// <summary>Outside the account's hours.</summary>
    Hours,
    /// <summary>A parent locked the account by hand.</summary>
    Parent,
    /// <summary>A blocked app kept refusing to close (something else is stopping FocusGuard), so the screen is covered instead.</summary>
    Stuck,
}

/// <summary>What the person at the PC should be told about its hours right now. Only for an account that is limited.</summary>
/// <param name="SecondsLeft">Until the PC locks. Not a time, because the person can change Windows' clock.</param>
/// <param name="SignedInOutside">They signed in outside the hours, so the screen is covered until it locks.</param>
/// <param name="OpensAt">When the PC can next be used.</param>
/// <param name="ByParent">A parent locked the account, so it isn't about the hours.</param>
/// <param name="PinOff">The parent PIN isn't taken here (<see cref="LimiterConfig.PinOffSince"/>).</param>
/// <param name="Reason">Why the screen is covered. <see cref="PcLockReason.Stuck"/> uses different words and buttons.</param>
/// <param name="StuckApp">The blocked app that couldn't be closed, named on the cover. Only with <see cref="PcLockReason.Stuck"/>.</param>
/// <param name="StuckRuleId">That app's rule id (or unlisted id), so "Ask a parent" frees the app, not the account's hours.</param>
public sealed record PcTimeLeft(
    int SecondsLeft, bool SignedInOutside, DateTimeOffset? OpensAt, bool ByParent = false, bool PinOff = false,
    PcLockReason Reason = PcLockReason.Hours, string? StuckApp = null, string? StuckRuleId = null)
{
    /// <summary>The full-screen cover is up (not the small "locks soon" warning): outside the hours, or a parent lock.</summary>
    public bool Covered => SignedInOutside;
}

/// <summary>
/// A blocked app the tray in that session should ask to close the normal way (close its window), which lets it close even
/// while something else is stopping FocusGuard from closing it. Matched by id AND start time so a reused id can't close the wrong program.
/// </summary>
/// <param name="Attempt">Rises each time the service wants the tray to ask again (once when it first sticks, once when the warning starts), so the tray asks at most that many times and no "save your work?" prompt is re-shown endlessly.</param>
public sealed record CloseNormally(int Pid, long StartTicks, string Name, int Attempt);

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

/// <param name="Left">How long until it locks.</param>
/// <param name="Changed">True the first time this step is given.</param>
/// <param name="TooMany">They have signed in outside the hours so often that the screen locks at once most of the time.</param>
public sealed record PcLockState(PcLockStep Step, TimeSpan? Left = null, bool Changed = false, bool TooMany = false);

/// <summary>
/// How often each session had to be locked in the last minute. A lock that works is needed once. A session that Windows
/// won't disconnect, or that is back a moment later without anyone signing in, needs one again and again.
/// </summary>
public sealed class LockTries
{
    private const long Period = 60_000;
    private readonly Dictionary<int, List<long>> _at = new();

    /// <summary>Notes one more lock and gives the number in the last minute.</summary>
    public int Add(int session, long now)
    {
        if (!_at.TryGetValue(session, out var times)) _at[session] = times = new();
        times.Add(now);
        times.RemoveAll(t => now - t >= Period);
        return times.Count;
    }

    /// <summary>Sessions locked at least this often in the last minute.</summary>
    public HashSet<int> AtLeast(int count, long now) => _at.Where(p => p.Value.Count(t => now - t < Period) >= count).Select(p => p.Key).ToHashSet();

    public void Forget(int session) => _at.Remove(session);
    public void Clear() => _at.Clear();
}

/// <summary>How the hours came into force, which decides whether whoever is using the PC gets a minute's notice.</summary>
public enum PcHoursStart
{
    /// <summary>They were already in force.</summary>
    Running,
    /// <summary>A parent has just turned them on, or a pause that began while FocusGuard was running has ended: give notice.</summary>
    TurnedOn,
    /// <summary>FocusGuard has only just started, perhaps after an update: no notice, or a restart would be a way to get time.</summary>
    Started,
}

/// <summary>Tells a real change to the hours from FocusGuard starting again, also when an update keeps it paused at first.</summary>
public sealed class PcHoursWatch
{
    private bool _known;
    private bool _inForce;

    /// <summary>What this look finds. Nothing is remembered until <see cref="InForce"/>, so a look that fails counts for nothing.</summary>
    public PcHoursStart Start => _inForce ? PcHoursStart.Running : _known ? PcHoursStart.TurnedOn : PcHoursStart.Started;

    /// <summary>The hours were applied.</summary>
    public void InForce() => _known = _inForce = true;

    /// <summary>The hours don't apply. True the first time.</summary>
    /// <param name="paused">Only because FocusGuard is paused, for an update say.</param>
    public bool NotInForce(bool paused)
    {
        var first = _inForce;
        _inForce = false;
        if (!paused) _known = true;
        return first;
    }
}

/// <summary>
/// Works out, once a second for each account, whether to warn, cover the screen or lock. Signing straight back in only
/// gives a covered screen for a minute, a few times, so that a parent can type the PIN. After that there is still a short
/// one every few minutes, or a parent whose own account is limited would have nowhere to type it.
/// Times are readings of a timer (Environment.TickCount64), so changing the PC's clock, or FocusGuard putting it right,
/// makes nothing longer.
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
    public static readonly TimeSpan ShortCoverTime = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan ShortCoverEvery = TimeSpan.FromMinutes(5);
    /// <summary>All the other times someone signs in too often: enough to read when the account can be used again.</summary>
    public static readonly TimeSpan GlanceTime = TimeSpan.FromSeconds(10);
    /// <summary>How soon the cover must be up for a glance.</summary>
    public static readonly TimeSpan GlanceDueIn = TimeSpan.FromSeconds(5);
    /// <summary>How long the tray may be quiet in a glance. It speaks every 3 seconds.</summary>
    public static readonly TimeSpan GlanceQuiet = TimeSpan.FromSeconds(4);
    /// <summary>With this many glances in <see cref="GlancePeriod"/>, the screen locks at once instead.</summary>
    public const int MaxGlances = 5;
    public static readonly TimeSpan GlancePeriod = TimeSpan.FromMinutes(5);
    /// <summary>How soon the tray must have said that the cover is on the screen.</summary>
    public static readonly TimeSpan CoverDueIn = TimeSpan.FromSeconds(20);
    /// <summary>How long the tray may then be quiet.</summary>
    public static readonly TimeSpan CoverQuiet = TimeSpan.FromSeconds(12);

    private sealed class Person
    {
        public PcLockStep Step;
        public bool WasAllowed;
        public long? WarnedSince;
        public long StepSince;
        public long LockAt;
        public bool TooMany;
        /// <summary>This cover is only a glance.</summary>
        public bool Glance;
        /// <summary>The last cover was never on the screen, so there is no glance until one has been.</summary>
        public bool Unseen;
        public List<long> Covers = new();
        public List<long> Glances = new();
    }

    private readonly Dictionary<string, Person> _people = new();

    private Person Of(string person) => _people.TryGetValue(person, out var p) ? p : _people[person] = new Person();

    private static long Ms(TimeSpan t) => (long)t.TotalMilliseconds;

    /// <param name="person">The account, by SID, so that signing out and in again doesn't start afresh.</param>
    /// <param name="inUse">The account's session is on the screen and not locked.</param>
    /// <param name="endsIn">How soon the hours end, if that is within <see cref="WarnTime"/>.</param>
    /// <param name="coverSeen">When the tray last said that the cover is on this person's screen.</param>
    /// <param name="atOnce">A parent locked it, so whoever is using the PC gets no notice. Signing in again is as usual.</param>
    public PcLockState Check(string person, bool inUse, bool allowed, TimeSpan? endsIn, long now, long? coverSeen = null, bool atOnce = false)
    {
        var p = Of(person);
        var before = p.Step;
        PcLockState Now(PcLockStep step, TimeSpan? left = null)
        {
            p.Step = step;
            if (step != before) p.StepSince = now;
            return new PcLockState(step, left, step != before, p.TooMany);
        }
        PcLockState Until(PcLockStep step, TimeSpan time)
        {
            p.LockAt = now + Ms(time);
            return Now(step, time);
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
            p.TooMany = false;
            if (endsIn is null)
            {
                p.WarnedSince = null;
                return Now(PcLockStep.None);
            }
            p.WarnedSince ??= now;
            return Now(PcLockStep.Warn, endsIn);
        }

        if (atOnce && (p.WasAllowed || p.Step is PcLockStep.Warn))
        {
            p.WasAllowed = false;
            return Now(PcLockStep.Lock);
        }
        if (p.WasAllowed)
        {
            // The time ran out while they were using the PC.
            p.WasAllowed = false;
            if (p.WarnedSince is { } since && now - since >= Ms(ShortNotice) - 5000) return Now(PcLockStep.Lock);
            return Until(PcLockStep.Warn, ShortNotice);
        }
        if (p.Step is PcLockStep.None)
        {
            // They have just signed in or unlocked the screen.
            p.Covers.RemoveAll(c => now - c >= Ms(CoverPeriod));
            p.TooMany = p.Covers.Count >= MaxCovers;
            p.Glance = p.TooMany && now - p.Covers[^1] < Ms(ShortCoverEvery);
            // Not when the cover didn't come up last time: those seconds would be theirs to use, again and again.
            if (p.Glance)
            {
                p.Glances.RemoveAll(g => now - g >= Ms(GlancePeriod));
                if (p.Unseen || p.Glances.Count >= MaxGlances) return Now(PcLockStep.Lock);
                p.Glances.Add(now);
                return Until(PcLockStep.Cover, GlanceTime);
            }
            p.Covers.Add(now);
            return Until(PcLockStep.Cover, p.TooMany ? ShortCoverTime : CoverTime);
        }
        // Without the cover (its program was ended, say), the time would be theirs to use.
        var up = coverSeen is { } seen && seen >= p.StepSince && now - seen < Ms(p.Glance ? GlanceQuiet : CoverQuiet);
        var uncovered = p.Step is PcLockStep.Cover && now - p.StepSince >= Ms(p.Glance ? GlanceDueIn : CoverDueIn) && !up;
        if (up) p.Unseen = false;
        else if (uncovered) p.Unseen = true;
        return p.Step is PcLockStep.Lock || now >= p.LockAt || uncovered ? Now(PcLockStep.Lock) : Now(p.Step, TimeSpan.FromMilliseconds(p.LockAt - now));
    }

    /// <summary>
    /// FocusGuard has only just started and this person is already using the PC. Outside the hours, that locks at once:
    /// ending FocusGuard must not be a way to get a fresh minute.
    /// </summary>
    public void AlreadyHere(string person, long now)
    {
        var p = Of(person);
        p.Step = PcLockStep.Warn;
        p.LockAt = now;
    }

    /// <summary>
    /// Forgets that this person was already on notice, so the next lock gives a fresh short warning. Used when a new reason
    /// (a stuck app) takes over while the hours were already counting down, so that warning still names what to do.
    /// </summary>
    public void FreshNotice(string person)
    {
        if (_people.TryGetValue(person, out var p)) p.WarnedSince = null;
    }

    /// <summary>How long ago each person's covers were, to save.</summary>
    public Dictionary<string, List<TimeSpan>> CoverAges(long now) => _people.Where(p => p.Value.Covers.Count > 0)
        .ToDictionary(p => p.Key, p => p.Value.Covers.Select(c => TimeSpan.FromMilliseconds(now - c)).ToList());

    /// <summary>Puts back covers saved by an earlier run. One that seems to be in the future counts as just now.</summary>
    public void RestoreCovers(string person, IEnumerable<TimeSpan> ages, long now)
    {
        var p = Of(person);
        p.Covers = ages.Select(a => now - Math.Max(0, Ms(a))).Order().ToList();
        p.Unseen = true; // Nothing is known about those, and ending FocusGuard must not be a way to get glances back.
    }

    /// <summary>Everyone signed in at the moment. Anyone else has signed out, so what they do next starts with signing in.</summary>
    public void SignedIn(IReadOnlyCollection<string> people)
    {
        foreach (var gone in _people.Keys.Except(people).ToList()) Check(gone, false, false, null, 0);
    }

    /// <summary>Forgets everyone, when the hours are turned off or FocusGuard is paused.</summary>
    public void Clear() => _people.Clear();
}
