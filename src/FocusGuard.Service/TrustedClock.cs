namespace FocusGuard.Service;

/// <summary>
/// The time FocusGuard goes by. It follows Windows' clock, but if someone changes that clock, FocusGuard notices
/// (by comparing it with a timer that can't be changed and that keeps counting during sleep) and carries on with
/// the real time. The update server's time puts it right after a restart.
/// </summary>
public static class TrustedClock
{
    private static readonly object Gate = new();
    private static TimeSpan _correction;
    // The starting point that Windows' clock is compared with: the timer and the clock at that moment.
    private static long _lastTick;
    private static DateTimeOffset _lastWall;
    private static readonly TimeSpan JumpLimit = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan ServerLimit = TimeSpan.FromMinutes(5);
    private const double DriftSecondsPerHour = 4;

    /// <summary>Called with the size of a clock change (positive: moved forward).</summary>
    public static event Action<TimeSpan>? Jumped;

    /// <summary>Called when the correction changes, with the new value, so it can be saved.</summary>
    public static event Action<TimeSpan>? CorrectionChanged;

    private static volatile bool _confirmed;

    /// <summary>
    /// A server has given the time since FocusGuard started. Before that it is only Windows' clock, which could have been
    /// changed while the PC was off. Later changes to that clock are noticed, so it stays true.
    /// </summary>
    public static bool Confirmed => _confirmed;

    public static TimeSpan Correction { get { lock (Gate) return _correction; } }

    /// <summary>Starts from a saved correction (from before a restart).</summary>
    public static void Start(TimeSpan saved)
    {
        lock (Gate)
        {
            _correction = saved;
            _lastTick = 0;
        }
    }

    public static DateTimeOffset Now
    {
        get
        {
            TimeSpan? jump = null;
            DateTimeOffset result;
            lock (Gate)
            {
                var wall = DateTimeOffset.UtcNow;
                var tick = Environment.TickCount64;
                if (_lastTick != 0)
                {
                    // Compared with a fixed starting point, so many small changes add up and are noticed too.
                    var elapsed = TimeSpan.FromMilliseconds(tick - _lastTick);
                    var difference = wall - (_lastWall + elapsed);
                    var allowed = JumpLimit + TimeSpan.FromSeconds(elapsed.TotalHours * DriftSecondsPerHour);
                    if (difference.Duration() > allowed)
                    {
                        _correction -= difference;
                        jump = difference;
                        _lastTick = 0;
                    }
                    else if (elapsed > TimeSpan.FromDays(1))
                    {
                        _lastTick = 0; // start again from today, so ordinary drift doesn't build up
                    }
                }
                if (_lastTick == 0)
                {
                    _lastTick = tick;
                    _lastWall = wall;
                }
                result = (wall + _correction).ToLocalTime();
            }
            if (jump is { } j)
            {
                // Raised on another thread: whoever read the time may be holding a lock that the handlers need.
                var correction = Correction;
                Task.Run(() =>
                {
                    Jumped?.Invoke(j);
                    CorrectionChanged?.Invoke(correction);
                });
            }
            return result;
        }
    }

    /// <summary>
    /// The time a trusted server gave (e.g. the update feed's Date header). If FocusGuard's time is more than a few
    /// minutes out, it takes the server's; if Windows' own clock is right again, the correction is dropped.
    /// </summary>
    public static void SetFromServer(DateTimeOffset serverUtc)
    {
        TimeSpan? changed = null;
        lock (Gate)
        {
            var wall = DateTimeOffset.UtcNow;
            _lastTick = 0; // start comparing afresh from the server's answer
            if ((serverUtc - wall).Duration() < TimeSpan.FromMinutes(2))
            {
                if (_correction != TimeSpan.Zero) changed = _correction = TimeSpan.Zero;
            }
            else if ((serverUtc - (wall + _correction)).Duration() > ServerLimit)
            {
                changed = _correction = serverUtc - wall;
            }
        }
        _confirmed = true;
        if (changed is { } c) Task.Run(() => CorrectionChanged?.Invoke(c));
    }
}
