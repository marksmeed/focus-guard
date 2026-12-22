using System.Text.Json;
using System.Text.Json.Serialization;

namespace FocusGuard.Core;

/// <summary>A website that was on the screen, for the parent's list. Only the site's name, never the page.</summary>
/// <param name="At">When it was opened.</param>
/// <param name="Seconds">How long it was showing, adding up the looks.</param>
/// <param name="Search">The words searched for there, which only a parent can have kept, or null for the visit itself.</param>
public sealed record SiteVisit(DateTimeOffset At, string Site, string Name, int Seconds, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Search = null)
{
    /// <summary>"Less than a minute", "About 12 minutes".</summary>
    public string HowLong() => Seconds < 60 ? "Less than a minute" : $"About {ActivityLog.Duration(Seconds / 60)}";
}

/// <summary>
/// The websites visited in the last 30 days, kept only on this PC. One JSON line for each save of a visit: a visit still
/// going on is saved again every minute, and the last line for it counts, so little is lost if the PC is switched off.
/// </summary>
public sealed class SiteVisitLog
{
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);
    private const int MaxVisits = 10_000, MaxSearches = 2_000, ShortestSeconds = 3;
    /// <summary>Coming back to a site within this long carries on the same visit.</summary>
    private static readonly TimeSpan SameVisit = TimeSpan.FromMinutes(5);
    /// <summary>The tray looks every couple of seconds. After a longer gap (asleep, locked) that time isn't counted.</summary>
    private static readonly TimeSpan LongestLook = TimeSpan.FromSeconds(10), SaveEvery = TimeSpan.FromMinutes(1);

    private sealed class Open
    {
        public required SiteVisit Visit;
        public double Seconds;
        public DateTimeOffset SeenAt, SavedAt;
        public SiteVisit Now => Visit with { Seconds = (int)Seconds };
        /// <summary>A page that was only passed through isn't worth a row, but a search often is only on its way somewhere.</summary>
        public bool Counts => Seconds >= ShortestSeconds || Visit.Search is not null;
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly object _gate = new();
    private readonly string _path;
    private readonly List<SiteVisit> _done;
    private readonly Dictionary<(string Site, string? Search), Open> _open = new();

    public SiteVisitLog(string path, DateTimeOffset now)
    {
        _path = path;
        var (visits, lines) = Load(path);
        _done = visits.Where(v => now - v.At <= KeepFor).OrderBy(v => v.At).ToList();
        Trim();
        if (lines > _done.Count) Rewrite(); // Too old, or saved more than once.
    }

    /// <summary>One look: the sites showing right now, each with the name to show, and any searches as rows of their own.</summary>
    public void Note(IEnumerable<(string Site, string Name, string? Search)> showing, DateTimeOffset now)
    {
        lock (_gate)
        {
            foreach (var (site, name, search) in showing.DistinctBy(s => (s.Site, s.Search)))
            {
                var key = (site, search);
                if (_open.TryGetValue(key, out var visit) && now >= visit.SeenAt && now - visit.SeenAt <= SameVisit)
                {
                    if (now - visit.SeenAt <= LongestLook) visit.Seconds += (now - visit.SeenAt).TotalSeconds;
                    visit.SeenAt = now;
                }
                else
                {
                    if (visit is not null) Finish(key, visit);
                    _open[key] = visit = new Open { Visit = new SiteVisit(now, site, name, 0, search), SeenAt = now, SavedAt = now };
                }
                if (now - visit.SavedAt < SaveEvery) continue;
                visit.SavedAt = now;
                Append(visit.Now);
            }
            foreach (var (key, visit) in _open.Where(o => now - o.Value.SeenAt > SameVisit || now < o.Value.SeenAt).ToList()) Finish(key, visit);
        }
    }

    /// <summary>Saves the visits still going on, e.g. when the PC is switched off.</summary>
    public void Flush()
    {
        lock (_gate)
            foreach (var (key, visit) in _open.ToList()) Finish(key, visit);
    }

    /// <summary>Removes visits past their 30 days, also when nothing new is being added.</summary>
    public void DropOld(DateTimeOffset now)
    {
        lock (_gate)
            if (_done.RemoveAll(v => now - v.At > KeepFor) > 0) Rewrite();
    }

    /// <summary>Deletes the whole list, or only the words searched for.</summary>
    /// <returns>False when the file couldn't be changed, so what was kept is still in it.</returns>
    public bool Delete(bool onlySearches)
    {
        lock (_gate)
        {
            _done.RemoveAll(v => !onlySearches || v.Search is not null);
            foreach (var key in _open.Keys.Where(k => !onlySearches || k.Search is not null).ToList()) _open.Remove(key);
            return Rewrite();
        }
    }

    /// <summary>The newest visits first.</summary>
    public List<SiteVisit> Recent(DateTimeOffset since, int max)
    {
        lock (_gate)
        {
            var all = _done.Concat(_open.Values.Where(o => o.Counts).Select(o => o.Now)).Where(v => v.At >= since).OrderByDescending(v => v.At).ToList();
            // A long run of searches must not push the visits out of sight.
            var searches = all.Where(v => v.Search is not null).Take(max / 4).ToHashSet();
            return all.Where(v => v.Search is null || searches.Contains(v)).Take(max).ToList();
        }
    }

    private void Finish((string, string?) key, Open visit)
    {
        _open.Remove(key);
        if (!visit.Counts) return;
        var done = visit.Now;
        _done.Add(done);
        if (_done.RemoveAll(v => done.At - v.At > KeepFor) > 0 | Trim()) Rewrite();
        else Append(done);
    }

    /// <summary>
    /// Keeps the newest. Searches have a limit of their own, so making many of them can't push the visits off the list.
    /// A few more than needed go each time, so a full list isn't written out again for every new row.
    /// </summary>
    private bool Trim()
    {
        var searches = _done.Count(v => v.Search is not null);
        var visits = _done.Count - searches;
        var dropSearches = searches > MaxSearches ? searches - MaxSearches * 9 / 10 : 0;
        var dropVisits = visits > MaxVisits ? visits - MaxVisits * 9 / 10 : 0;
        if (dropSearches + dropVisits == 0) return false;
        _done.RemoveAll(v => v.Search is not null ? dropSearches-- > 0 : dropVisits-- > 0);
        return true;
    }

    private static (List<SiteVisit> Visits, int Lines) Load(string path)
    {
        var visits = new Dictionary<(DateTimeOffset, string, string?), SiteVisit>();
        var lines = 0;
        try
        {
            foreach (var line in File.Exists(path) ? File.ReadLines(path) : Array.Empty<string>())
            {
                lines++;
                try
                {
                    if (JsonSerializer.Deserialize<SiteVisit>(line, Json) is { Site: not null, Name: not null } v) visits[(v.At, v.Site, v.Search)] = v;
                }
                catch (JsonException)
                {
                    // A damaged line (e.g. power cut mid-write) is skipped, not fatal.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return (visits.Values.ToList(), lines);
    }

    private void Append(SiteVisit visit) => Write(() => File.AppendAllText(_path, JsonSerializer.Serialize(visit, Json) + "\n"));

    private bool Rewrite() => Write(() =>
    {
        // Visits still going on have lines of their own, which this would drop.
        var temp = _path + ".tmp";
        File.WriteAllLines(temp, _done.Concat(_open.Values.Select(o => o.Now)).Select(v => JsonSerializer.Serialize(v, Json)));
        File.Move(temp, _path, overwrite: true);
    });

    private bool Write(Action write)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            write();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
