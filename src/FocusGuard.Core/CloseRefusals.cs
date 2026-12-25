namespace FocusGuard.Core;

/// <summary>
/// Counts how long FocusGuard has been unable to close each blocked program, and decides when to note it and when
/// to tell the parent. Windows refuses a close for a moment while a program is shutting down, so a few refused tries
/// in a row are normal; many in a row mean another program is stopping the close. Tracked by process id; the name is
/// only for how often the parent is told.
/// </summary>
public sealed class CloseRefusals
{
    /// <param name="Note">Put it in Activity.</param>
    /// <param name="Alert">Tell the parent's phone.</param>
    /// <param name="Cover">It's stuck enough to start covering/locking the screen (the caller gates this on the app being one that could be closed).</param>
    public readonly record struct Refusal(bool Note, bool Alert, bool Cover);

    private readonly int _after, _coverAfter;
    private readonly TimeSpan _noteRepeat, _alertRepeat;
    private readonly Dictionary<int, int> _tries = new();
    private readonly Dictionary<string, DateTimeOffset> _noted = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _alerted = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="after">Refused tries in a row before anything is said, so a program that is just closing isn't counted.</param>
    /// <param name="coverAfter">Refused tries in a row before the screen starts covering/locking, leaving time for the normal close to work first.</param>
    /// <param name="noteRepeat">The same program is noted in Activity at most once in this long.</param>
    /// <param name="alertRepeat">The parent's phone is told at most once in this long: at once the first time, then not again for a day.</param>
    public CloseRefusals(int after = 5, int coverAfter = 20, TimeSpan? noteRepeat = null, TimeSpan? alertRepeat = null)
    {
        _after = after;
        _coverAfter = coverAfter;
        _noteRepeat = noteRepeat ?? TimeSpan.FromHours(1);
        _alertRepeat = alertRepeat ?? TimeSpan.FromDays(1);
    }

    /// <summary>
    /// One refused attempt to close a running program. Says what to do about it this time. With <paramref name="canAlert"/>
    /// false (a program nobody could close), it never marks the day's alert as sent, so a real block later that day still tells the parent.
    /// </summary>
    public Refusal Refused(int processId, string name, DateTimeOffset now, bool canAlert = true)
    {
        if (_tries.Count > 1000) _tries.Clear();
        var tries = _tries[processId] = _tries.GetValueOrDefault(processId) + 1;
        if (tries < _after) return default;
        // && short-circuits, so the alert time is left untouched when we can't alert.
        return new Refusal(Due(_noted, name, now, _noteRepeat), canAlert && Due(_alerted, name, now, _alertRepeat), tries >= _coverAfter);
    }

    private static bool Due(Dictionary<string, DateTimeOffset> told, string name, DateTimeOffset now, TimeSpan repeat)
    {
        if (told.TryGetValue(name, out var last) && now >= last && now - last < repeat) return false;
        told[name] = now;
        return true;
    }

    /// <summary>
    /// How hard to ask the tray to close this program the normal way: 0 not yet, 1 once it is refusing, 2 once it is stuck
    /// enough to cover the screen. The tray asks once at each level, so no "save your work?" prompt is re-shown endlessly.
    /// </summary>
    public int ClosePhase(int processId)
    {
        var tries = _tries.GetValueOrDefault(processId);
        return tries >= _coverAfter ? 2 : tries >= 1 ? 1 : 0;
    }

    /// <summary>The close worked, the program is allowed again, or it is gone, so the count starts afresh. Tries only count when they come in a row.</summary>
    public void Closed(int processId) => _tries.Remove(processId);

    /// <summary>Forgets programs that are no longer running, so a reused process id doesn't carry an old count.</summary>
    public void KeepOnly(IReadOnlyCollection<int> running)
    {
        foreach (var id in _tries.Keys.Where(id => !running.Contains(id)).ToList()) _tries.Remove(id);
    }
}
