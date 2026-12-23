namespace FocusGuard.Core;

/// <summary>
/// Many programs start by themselves in the first minutes after signing in. The ones the rules don't allow are closed
/// without a countdown or a pop-up each, and the child gets one short message about all of them instead. An app the child
/// opens is still explained the usual way. Everything closed is in Activity either way.
/// </summary>
public sealed class QuietStart
{
    /// <summary>How long after signing in programs may still be starting by themselves.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    /// <summary>What starts this soon after signing in counts as starting by itself, however it was opened.</summary>
    public static readonly TimeSpan Settling = TimeSpan.FromSeconds(90);

    private readonly HashSet<int> _wasOpen = new();
    private readonly HashSet<string> _closed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Notes a program that is open and allowed. If that ends, the child is using it, so it gets the usual warning.</summary>
    public void NoteOpen(int processId) => _wasOpen.Add(processId);

    /// <summary>True when a program that isn't allowed should be closed quietly.</summary>
    /// <param name="listed">The parent has a rule for it, so the child probably knows it by name.</param>
    /// <param name="signedInAt">When the person signed in. Null when Windows didn't say: then nothing is quiet.</param>
    /// <param name="startedAt">When the program started.</param>
    /// <param name="openedByPerson">True when it was opened from the desktop, the Start menu or the taskbar.</param>
    public bool Applies(int processId, string path, bool listed, DateTime? signedInAt, DateTime? startedAt, DateTime now, Func<bool> openedByPerson)
    {
        if (signedInAt is not { } signedIn || startedAt is not { } started || started < signedIn || _wasOpen.Contains(processId)) return false;
        // A helper that starts itself again each time it is closed stays quiet until the next time someone signs in.
        var key = $"{signedIn.Ticks}|{path}";
        var startingUp = now >= signedIn && now - signedIn <= Window;
        if (!startingUp && !_closed.Contains(key)) return false;
        if (started - signedIn > Settling && (listed || openedByPerson())) return false;
        if (_closed.Count > 1000) _closed.Clear();
        _closed.Add(key);
        return true;
    }

    /// <summary>Forgets programs that have closed.</summary>
    public void KeepOnly(IReadOnlySet<int> running) => _wasOpen.IntersectWith(running);

    /// <summary>The one message, e.g. "FocusGuard closed 6 programs that started by themselves…".</summary>
    public static string Message(int programs) =>
        $"FocusGuard closed {(programs == 1 ? "a program" : $"{programs} programs")} that started with the PC. You don't need to do anything.";
}

/// <summary>Decides when the tray shows that one message: once things have settled, and once each time someone signs in.</summary>
public sealed class QuietMessage
{
    /// <summary>Nothing more has been closed for this long.</summary>
    public static readonly TimeSpan Settled = TimeSpan.FromSeconds(20);
    /// <summary>But don't wait longer than this after the first.</summary>
    public static readonly TimeSpan AtMost = TimeSpan.FromMinutes(2);

    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _first, _last;
    private bool _told;

    /// <summary>Takes in what has just been closed quietly. Returns the message when it is time to show it.</summary>
    public string? Next(IEnumerable<BlockEvent> closed, DateTimeOffset now)
    {
        if (_told) return null;
        foreach (var e in closed)
        {
            if (_names.Count == 0) _first = now;
            if (_names.Add(e.ItemName)) _last = now;
        }
        if (_names.Count == 0 || (now - _last < Settled && now - _first < AtMost)) return null;
        _told = true;
        return QuietStart.Message(_names.Count);
    }
}
