namespace FocusGuard.Core;

public enum TrayAction { None, Restart, CloseBrowsers }

/// <summary>
/// The tray app is what closes web pages when their time ends, so it has to keep answering while a browser is open.
/// Decides, for one signed-in session, when to restart it and when to close the browsers instead.
/// </summary>
public sealed class TrayWatch
{
    /// <summary>How long it may be silent. It reports every few seconds, so this allows for a busy PC.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);
    /// <summary>A longer gap between checks means the PC was asleep or FocusGuard itself was held up: start again.</summary>
    private static readonly TimeSpan Gap = TimeSpan.FromSeconds(8);

    private DateTimeOffset _checkedAt = DateTimeOffset.MinValue;
    private DateTimeOffset _waitingSince;
    private bool _restarted;
    private readonly Queue<DateTimeOffset> _missing = new();

    /// <summary>The tray wasn't running and has just been started. It can crash once, but not keep doing so.</summary>
    public void WasMissing(DateTimeOffset now)
    {
        _missing.Enqueue(now);
    }

    private const int MissingLimit = 3;
    private static readonly TimeSpan MissingWithin = TimeSpan.FromMinutes(5);

    /// <param name="needed">Website rules are on and a browser is running in this session.</param>
    /// <param name="heardAt">When the tray in this session last reported, if ever.</param>
    public TrayAction Check(bool needed, DateTimeOffset? heardAt, DateTimeOffset now)
    {
        var gap = now - _checkedAt;
        _checkedAt = now;
        if (!needed || gap > Gap || gap < TimeSpan.Zero)
        {
            _waitingSince = now;
            if (!needed) _restarted = false;
            return TrayAction.None;
        }
        while (_missing.Count > 0 && now - _missing.Peek() > MissingWithin) _missing.Dequeue();
        if (_missing.Count >= MissingLimit)
        {
            _missing.Clear();
            return TrayAction.CloseBrowsers;
        }
        if (heardAt is { } heard && heard > _waitingSince && heard <= now)
        {
            _waitingSince = heard;
            _restarted = false;
        }
        // Starting it again can be slow just after signing in, so that gets longer.
        if (now - _waitingSince < (_restarted ? Patience * 2 : Patience)) return TrayAction.None;
        _waitingSince = now;
        if (_restarted) return TrayAction.CloseBrowsers;
        _restarted = true;
        return TrayAction.Restart;
    }
}
