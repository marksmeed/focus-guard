namespace FocusGuard.Core;

/// <summary>
/// Decides how long a blocked app may stay open before it is closed, so the child sees a countdown and can ask for
/// more time first. Each app gets one short grace period, plus one capped extension if the child asks a parent during it.
/// Closing and reopening the app doesn't start a fresh grace period until the cooldown has passed.
/// </summary>
public sealed class GraceTracker
{
    public static readonly TimeSpan GraceTime = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan RequestExtension = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(10);

    private sealed class Grace
    {
        public DateTimeOffset Start;
        /// <summary>Asking since then gives the extension.</summary>
        public DateTimeOffset AskedFrom;
        public DateTimeOffset Deadline;
        public bool Extended;
        public bool SeenThisScan;
    }

    private readonly Dictionary<string, Grace> _active = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _used = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Until then, no new countdowns are given (e.g. after FocusGuard was stopped without closing properly).</summary>
    public DateTimeOffset NoGraceUntil { get; set; } = DateTimeOffset.MinValue;

    /// <summary>
    /// Called for each running app the rules don't allow. Returns the time it will be closed, or null to close it now.
    /// <paramref name="latestRequestAt"/> is when the child last asked for more time for this app, if ever.
    /// </summary>
    /// <param name="warnedFor">How long the child had been warned that its time was ending, for an app that was allowed until
    /// now. Asking then counts as well: a parent may still be about to answer. Null for an app opened when it wasn't allowed.</param>
    public DateTimeOffset? Check(string key, DateTimeOffset now, DateTimeOffset? latestRequestAt, TimeSpan? warnedFor = null)
    {
        if (_active.TryGetValue(key, out var grace))
        {
            grace.SeenThisScan = true;
            if (!grace.Extended && latestRequestAt is { } asked && asked >= grace.AskedFrom && asked <= grace.Deadline)
            {
                grace.Extended = true;
                grace.Deadline = grace.Start + GraceTime + RequestExtension;
            }
            if (now < grace.Deadline) return grace.Deadline;
            _active.Remove(key);
            _used[key] = now;
            return null;
        }
        if (_used.TryGetValue(key, out var used) && now - used < Cooldown) return null;
        if (now < NoGraceUntil) return null;
        var from = now - (warnedFor ?? TimeSpan.Zero);
        var already = latestRequestAt >= from && latestRequestAt <= now;
        var deadline = now + GraceTime + (already ? RequestExtension : TimeSpan.Zero);
        _active[key] = new Grace { Start = now, AskedFrom = from, Deadline = deadline, Extended = already, SeenThisScan = true };
        return deadline;
    }

    /// <summary>
    /// Called after each scan. A grace period whose app is no longer running counts as used, so reopening the app
    /// within the cooldown closes it straight away.
    /// </summary>
    public void EndScan(DateTimeOffset now)
    {
        foreach (var (key, grace) in _active.ToList())
        {
            if (grace.SeenThisScan) { grace.SeenThisScan = false; continue; }
            _active.Remove(key);
            _used[key] = now;
        }
        foreach (var key in _used.Where(u => now - u.Value >= Cooldown).Select(u => u.Key).ToList()) _used.Remove(key);
    }

    /// <summary>
    /// Ends an app's grace period now, e.g. when the child presses OK on the countdown. It counts as used, so the
    /// next <see cref="Check"/> closes the app.
    /// </summary>
    public void EndNow(string key, DateTimeOffset now)
    {
        _active.Remove(key);
        _used[key] = now;
    }

    /// <summary>True while the app's grace period is running.</summary>
    public bool IsActive(string key) => _active.ContainsKey(key);

    /// <summary>Forgets an app's grace period, e.g. once a parent has allowed it.</summary>
    public void Clear(string key)
    {
        _active.Remove(key);
        _used.Remove(key);
    }
}
