namespace FocusGuard.Core;

/// <summary>
/// Counts how long FocusGuard has been unable to close each blocked program, and decides when to note it and when
/// to tell the parent. Windows refuses a close for a moment while a program is shutting down, so a few refused tries
/// in a row are normal; many in a row mean something is stopping FocusGuard, most often the antivirus set to protect
/// the app. Tracked by process id; the name is only for how often the parent is told.
/// </summary>
public sealed class CloseRefusals
{
    /// <summary>What to do about a refused close this time.</summary>
    /// <param name="Note">Put it in Activity.</param>
    /// <param name="Alert">Tell the parent's phone.</param>
    /// <param name="Lock">The program is stuck: lock the screen so it can't be used (the caller only acts if the screen isn't already locked).</param>
    public readonly record struct Refusal(bool Note, bool Alert, bool Lock);

    private readonly int _noteAfter, _alertAfter, _lockAfter;
    private readonly TimeSpan _repeat;
    private readonly Dictionary<int, int> _tries = new();
    private readonly Dictionary<string, DateTimeOffset> _noted = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _alerted = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="noteAfter">Refused tries in a row before it goes in Activity (once a program is really stuck, not just closing).</param>
    /// <param name="alertAfter">Refused tries in a row before the parent's phone is told. Higher, because that is the louder channel.</param>
    /// <param name="lockAfter">Refused tries in a row before the screen is locked. From here on every refused try asks for the lock; the caller skips it when the screen is already locked.</param>
    /// <param name="repeat">The same program is noted, and the parent told, at most once in this long.</param>
    public CloseRefusals(int noteAfter = 5, int alertAfter = 15, int lockAfter = 20, TimeSpan? repeat = null)
    {
        _noteAfter = noteAfter;
        _alertAfter = alertAfter;
        _lockAfter = lockAfter;
        _repeat = repeat ?? TimeSpan.FromHours(1);
    }

    /// <summary>One refused attempt to close a running program. Says what to do about it this time.</summary>
    public Refusal Refused(int processId, string name, DateTimeOffset now)
    {
        if (_tries.Count > 1000) _tries.Clear();
        var tries = _tries[processId] = _tries.GetValueOrDefault(processId) + 1;
        return new Refusal(tries >= _noteAfter && Due(_noted, name, now), tries >= _alertAfter && Due(_alerted, name, now), tries >= _lockAfter);
    }

    private bool Due(Dictionary<string, DateTimeOffset> told, string name, DateTimeOffset now)
    {
        if (told.TryGetValue(name, out var last) && now >= last && now - last < _repeat) return false;
        told[name] = now;
        return true;
    }

    /// <summary>The close worked (or the program is gone), so the count starts afresh.</summary>
    public void Closed(int processId) => _tries.Remove(processId);

    /// <summary>Forgets programs that are no longer running, so a reused process id doesn't carry an old count.</summary>
    public void KeepOnly(IReadOnlyCollection<int> running)
    {
        foreach (var id in _tries.Keys.Where(id => !running.Contains(id)).ToList()) _tries.Remove(id);
    }
}
