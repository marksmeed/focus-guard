namespace FocusGuard.Core;

/// <summary>Notices a part of FocusGuard that keeps being started and never stays running, so that a parent can be told.</summary>
public sealed class StartTrouble
{
    /// <summary>Long enough for a slow PC, and for Windows starting a stopped service again by itself.</summary>
    public static readonly TimeSpan After = TimeSpan.FromMinutes(2);
    /// <summary>A longer gap between looks means the PC was asleep, or FocusGuard was paused: start again.</summary>
    private static readonly TimeSpan Gap = TimeSpan.FromSeconds(45);

    private TimeSpan? _since;
    private TimeSpan _looked;

    /// <param name="running">Whether it is running at this look.</param>
    /// <param name="now">From a steady timer, such as the time since Windows started.</param>
    /// <returns>True while it has been missing at every look for <see cref="After"/>.</returns>
    public bool Look(bool running, TimeSpan now)
    {
        var gap = now - _looked;
        _looked = now;
        if (running) { _since = null; return false; }
        if (_since is null || gap > Gap || gap < TimeSpan.Zero) _since = now;
        return now - _since >= After;
    }
}
