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
    private static long _lastTick;
    private static DateTimeOffset _lastWall;
    private static readonly TimeSpan JumpLimit = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan ServerLimit = TimeSpan.FromMinutes(5);

    /// <summary>Called with the size of a clock change (positive: moved forward).</summary>
    public static event Action<TimeSpan>? Jumped;

    /// <summary>Called when the correction changes, with the new value, so it can be saved.</summary>
    public static event Action<TimeSpan>? CorrectionChanged;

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
                    var expected = _lastWall + TimeSpan.FromMilliseconds(tick - _lastTick);
                    var difference = wall - expected;
                    if (difference.Duration() > JumpLimit)
                    {
                        _correction -= difference;
                        jump = difference;
                    }
                }
                _lastTick = tick;
                _lastWall = wall;
                result = (wall + _correction).ToLocalTime();
            }
            if (jump is { } j)
            {
                Jumped?.Invoke(j);
                CorrectionChanged?.Invoke(Correction);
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
            if ((serverUtc - wall).Duration() < TimeSpan.FromMinutes(2))
            {
                if (_correction != TimeSpan.Zero) changed = _correction = TimeSpan.Zero;
            }
            else if ((serverUtc - (wall + _correction)).Duration() > ServerLimit)
            {
                changed = _correction = serverUtc - wall;
            }
        }
        if (changed is { } c) CorrectionChanged?.Invoke(c);
    }
}
