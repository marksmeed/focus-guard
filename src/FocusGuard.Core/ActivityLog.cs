using System.Text.Json;
using System.Text.Json.Serialization;

namespace FocusGuard.Core;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ActivityType
{
    /// <summary>An app was closed because the rules didn't allow it.</summary>
    Blocked,
    /// <summary>The child asked for more time.</summary>
    Asked,
    /// <summary>A parent allowed something (extra time, free time, homework mode).</summary>
    Allowed,
    /// <summary>A parent turned a request down.</summary>
    Declined,
    /// <summary>An app group used up its daily limit.</summary>
    LimitReached,
    /// <summary>FocusGuard put a new app into a group by itself.</summary>
    Sorted,
    /// <summary>A parent's phone was connected or removed.</summary>
    Phone,
    /// <summary>The PIN was changed, or blocking was turned on or off.</summary>
    Setting,
    /// <summary>The settings were changed or removed from outside FocusGuard, and FocusGuard put them back.</summary>
    Protected,
    /// <summary>Something that may be an attempt to get round FocusGuard (clock changed, FocusGuard stopped, Safe Mode...).</summary>
    Alert,
    /// <summary>A website that was visited. Only for showing: these are kept by <see cref="SiteVisitLog"/>.</summary>
    Visited,
    /// <summary>Words that were searched for. Only for showing, the same.</summary>
    Searched,
    /// <summary>An account was locked because it was outside the PC's hours.</summary>
    Locked,
    /// <summary>Something else FocusGuard changed by itself (see <see cref="OwnChanges"/>). The name says what.</summary>
    Changed,
    /// <summary>Someone signed in to Windows. The name is their account's.</summary>
    SignedIn,
    /// <summary>Someone signed out of Windows, or the PC was turned off.</summary>
    SignedOut,
    /// <summary>Someone's screen was locked, by them, by itself or by FocusGuard, or someone else went on using the PC.</summary>
    ScreenLocked,
    /// <summary>They are using the PC again.</summary>
    ScreenUnlocked,
}

/// <summary>One line in the Activity page: what happened, to which app, and when.</summary>
public sealed record ActivityEntry(DateTimeOffset At, ActivityType Kind, string ItemName, string? Detail = null, bool Site = false)
{
    /// <summary>
    /// For <see cref="ActivityType.Sorted"/>: the rule that was made, so it can be undone. For something that was closed, or couldn't
    /// be: what to unlock to allow it, which may have changed since (<see cref="ClosedItems"/>). Entries from before 0.9.9 don't have that.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RuleId { get; init; }

    /// <summary>A parent can undo it. Worked out when the list is shown, not kept.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CanUndo { get; init; }

    /// <summary>For a website FocusGuard put in a group: what a parent says to undo it, e.g. "It isn't a gambling website".</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NotThis { get; init; }

    /// <summary>A website was closed, not an app. Entries from before <see cref="Site"/> was kept are known by their text.</summary>
    [JsonIgnore]
    public bool IsClosedSite => Kind == ActivityType.Blocked && (Site || Detail?.EndsWith("Websites page", StringComparison.Ordinal) == true);
}

/// <summary>
/// The activity history, kept only on this PC (one JSON line per event). Entries older than <see cref="KeepFor"/>
/// are dropped, so the file stays small.
/// </summary>
public sealed class ActivityLog
{
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);
    private const int MaxEntries = 5000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly object _gate = new();
    private readonly string _path;
    private readonly List<ActivityEntry> _entries;

    private readonly bool _tidy;

    /// <param name="tidy">Whether this one takes old entries out of the file. Only one of the two services may: the other doesn't know what was written since it started.</param>
    public ActivityLog(string path, bool tidy = true)
    {
        _tidy = tidy;
        _path = path;
        _entries = Load(path);
    }

    public void Add(ActivityEntry entry)
    {
        lock (_gate)
        {
            _entries.Add(entry);
            var cutoff = entry.At - KeepFor;
            var stale = _tidy && (_entries.Count > MaxEntries || (_entries.Count > 0 && _entries[0].At < cutoff));
            if (stale)
            {
                // The other service adds entries of its own.
                var known = _entries.ToHashSet();
                _entries.AddRange(Load(_path).Where(e => !known.Contains(e)));
                _entries.Sort((a, b) => a.At.CompareTo(b.At));
                _entries.RemoveAll(e => e.At < cutoff);
                if (_entries.Count > MaxEntries) _entries.RemoveRange(0, _entries.Count - MaxEntries);
                Rewrite();
            }
            else
            {
                Append(entry);
            }
        }
    }

    /// <summary>"30 minutes", "1 hour", "1 hour 30 minutes".</summary>
    public static string Duration(int minutes)
    {
        string Part(int n, string unit) => $"{n} {unit}{(n == 1 ? "" : "s")}";
        if (minutes < 60) return Part(minutes, "minute");
        return minutes % 60 == 0 ? Part(minutes / 60, "hour") : $"{Part(minutes / 60, "hour")} {Part(minutes % 60, "minute")}";
    }

    /// <summary>The newest entries first, at most <paramref name="max"/>, since <paramref name="since"/>.</summary>
    public List<ActivityEntry> Recent(DateTimeOffset since, int max)
    {
        lock (_gate)
            return _entries.Where(e => e.At >= since).OrderByDescending(e => e.At).Take(max).ToList();
    }

    private static List<ActivityEntry> Load(string path)
    {
        var list = new List<ActivityEntry>();
        try
        {
            if (!File.Exists(path)) return list;
            foreach (var line in File.ReadLines(path))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    if (JsonSerializer.Deserialize<ActivityEntry>(line, Json) is { } e) list.Add(e);
                }
                catch (JsonException)
                {
                    // A damaged line (e.g. power cut mid-write) is skipped, not fatal.
                }
            }
        }
        catch (IOException)
        {
        }
        list.Sort((a, b) => a.At.CompareTo(b.At));
        return list;
    }

    private void Append(ActivityEntry entry)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.AppendAllText(_path, JsonSerializer.Serialize(entry, Json) + "\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void Rewrite()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllLines(temp, _entries.Select(e => JsonSerializer.Serialize(e, Json)));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
