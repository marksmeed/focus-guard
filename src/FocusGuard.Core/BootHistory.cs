using System.Text.Json;

namespace FocusGuard.Core;

/// <summary>
/// The Windows starts FocusGuard saw, kept so that the next start can tell the parent about any start FocusGuard
/// didn't see (its services were removed or turned off, say) and about a Safe Mode start whose alert may not have
/// reached the phones, because Safe Mode usually has no internet.
/// </summary>
public sealed record BootHistory(List<BootHistory.Boot> Boots)
{
    /// <summary>The record number of the newest Windows start event seen (0 until the first check).</summary>
    public long LastStartRecord { get; set; }

    /// <summary>Set when this start couldn't be found in the log, so the next check reports nothing rather than guess.</summary>
    public bool SkipNextReport { get; set; }

    /// <summary>The newest "log cleared" event seen (record number and time), so each clear is reported once.</summary>
    public string? LastClear { get; set; }

    /// <summary>A Windows start event: its record number in the System log, whether it was a full start, and when.</summary>
    public sealed record StartEvent(long Record, bool FullStart, DateTimeOffset At);

    public sealed record Boot(DateTimeOffset At, bool SafeMode, bool Told);

    /// <summary>Starts this close together are the same start: the time is worked out from the uptime, and is rough.</summary>
    public static readonly TimeSpan SameBoot = TimeSpan.FromMinutes(3);
    private const int Keep = 60;

    public static BootHistory Load(string path)
    {
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<BootHistory>(File.ReadAllText(path)) is { Boots: not null } history)
                return history;
        }
        catch (Exception) { }
        return new BootHistory(new List<Boot>());
    }

    public void Save(string path)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>
    /// Notes this start, and returns the Safe Mode starts to tell about now: one not yet told about is told about at
    /// the next normal start, as well as at the time (Safe Mode usually has no internet).
    /// </summary>
    public IReadOnlyList<DateTimeOffset> NoteStart(DateTimeOffset thisBoot, bool safeMode)
    {
        if (!Boots.Any(b => Near(b.At, thisBoot)))
            Boots.Add(new Boot(thisBoot, safeMode, Told: false));
        var tell = new List<DateTimeOffset>();
        if (!safeMode)
            for (var i = 0; i < Boots.Count; i++)
            {
                var boot = Boots[i];
                if (!boot.SafeMode || boot.Told || Near(boot.At, thisBoot)) continue;
                tell.Add(boot.At);
                Boots[i] = boot with { Told = true };
            }
        Boots.Sort((a, b) => a.At.CompareTo(b.At));
        if (Boots.Count > Keep) Boots.RemoveRange(0, Boots.Count - Keep);
        return tell;
    }

    /// <summary>
    /// Finds full Windows starts FocusGuard missed: those logged after the newest seen last time, leaving out the
    /// newest full start, which is the one Windows is running in now. Goes by the log's record numbers, not clock
    /// times, so a clock that was wrong at start-up can't make a start look missed. The first check reports nothing,
    /// so installing FocusGuard isn't reported, and neither does a check after one that couldn't find its own start.
    /// </summary>
    public IReadOnlyList<DateTimeOffset> NoteStarts(IReadOnlyCollection<StartEvent> starts)
    {
        var missed = new List<DateTimeOffset>();
        if (starts.Count == 0) return missed;
        var newest = starts.Max(e => e.Record);
        var current = starts.Where(e => e.FullStart).Select(e => e.Record).DefaultIfEmpty(0).Max();
        // Record numbers start again when the log is cleared: start again from here.
        if (LastStartRecord > 0 && newest >= LastStartRecord && !SkipNextReport)
            missed = starts
                .Where(e => e.Record > LastStartRecord && e.FullStart && e.Record != current)
                .OrderBy(e => e.Record)
                .Select(e => e.At)
                .ToList();
        LastStartRecord = newest;
        SkipNextReport = false;
        return missed;
    }

    /// <summary>Notes the newest "log cleared" event; true when it is a new one (never on the first check).</summary>
    public bool NoteClear(string? newestClear)
    {
        if (newestClear is null) return false;
        var first = LastClear is null && LastStartRecord == 0;
        var isNew = newestClear != LastClear;
        LastClear = newestClear;
        return isNew && !first;
    }


    private static bool Near(DateTimeOffset a, DateTimeOffset b) => (a - b).Duration() <= SameBoot;
}
