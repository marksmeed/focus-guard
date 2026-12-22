using System.Text.Json;

namespace FocusGuard.Core;

/// <summary>A website that was on the screen, for the parent's list. Only the site's name, never the page or a search.</summary>
/// <param name="At">When it was opened.</param>
/// <param name="Seconds">How long it was showing, adding up the looks.</param>
public sealed record SiteVisit(DateTimeOffset At, string Site, string Name, int Seconds)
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
    private const int MaxVisits = 10_000, ShortestSeconds = 3;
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
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly object _gate = new();
    private readonly string _path;
    private readonly List<SiteVisit> _done;
    private readonly Dictionary<string, Open> _open = new(StringComparer.Ordinal);

    public SiteVisitLog(string path, DateTimeOffset now)
    {
        _path = path;
        var (visits, lines) = Load(path);
        _done = visits.Where(v => now - v.At <= KeepFor).OrderBy(v => v.At).TakeLast(MaxVisits).ToList();
        if (lines > _done.Count) Rewrite(); // Too old, or saved more than once.
    }

    /// <summary>One look: the sites showing right now, each with the name to show.</summary>
    public void Note(IEnumerable<(string Site, string Name)> showing, DateTimeOffset now)
    {
        lock (_gate)
        {
            foreach (var (site, name) in showing.DistinctBy(s => s.Site))
            {
                if (_open.TryGetValue(site, out var visit) && now >= visit.SeenAt && now - visit.SeenAt <= SameVisit)
                {
                    if (now - visit.SeenAt <= LongestLook) visit.Seconds += (now - visit.SeenAt).TotalSeconds;
                    visit.SeenAt = now;
                }
                else
                {
                    if (visit is not null) Finish(site, visit);
                    _open[site] = visit = new Open { Visit = new SiteVisit(now, site, name, 0), SeenAt = now, SavedAt = now };
                }
                if (now - visit.SavedAt < SaveEvery) continue;
                visit.SavedAt = now;
                Append(visit.Now);
            }
            foreach (var (site, visit) in _open.Where(o => now - o.Value.SeenAt > SameVisit || now < o.Value.SeenAt).ToList()) Finish(site, visit);
        }
    }

    /// <summary>Saves the visits still going on, e.g. when the PC is switched off.</summary>
    public void Flush()
    {
        lock (_gate)
            foreach (var (site, visit) in _open.ToList()) Finish(site, visit);
    }

    /// <summary>The newest visits first.</summary>
    public List<SiteVisit> Recent(DateTimeOffset since, int max)
    {
        lock (_gate)
            return _done.Concat(_open.Values.Select(o => o.Now).Where(v => v.Seconds >= ShortestSeconds))
                .Where(v => v.At >= since).OrderByDescending(v => v.At).Take(max).ToList();
    }

    /// <summary>A page that was only passed through isn't worth a row.</summary>
    private void Finish(string site, Open visit)
    {
        _open.Remove(site);
        if (visit.Now is not { Seconds: >= ShortestSeconds } done) return;
        _done.Add(done);
        if (_done.Count <= MaxVisits && done.At - _done[0].At <= KeepFor)
        {
            Append(done);
            return;
        }
        _done.RemoveAll(v => done.At - v.At > KeepFor);
        if (_done.Count > MaxVisits) _done.RemoveRange(0, _done.Count - MaxVisits);
        Rewrite();
    }

    private static (List<SiteVisit> Visits, int Lines) Load(string path)
    {
        var visits = new Dictionary<(DateTimeOffset, string), SiteVisit>();
        var lines = 0;
        try
        {
            foreach (var line in File.Exists(path) ? File.ReadLines(path) : Array.Empty<string>())
            {
                lines++;
                try
                {
                    if (JsonSerializer.Deserialize<SiteVisit>(line, Json) is { Site: not null, Name: not null } v) visits[(v.At, v.Site)] = v;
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

    private void Rewrite() => Write(() =>
    {
        // Visits still going on have lines of their own, which this would drop.
        var temp = _path + ".tmp";
        File.WriteAllLines(temp, _done.Concat(_open.Values.Select(o => o.Now)).Select(v => JsonSerializer.Serialize(v, Json)));
        File.Move(temp, _path, overwrite: true);
    });

    private void Write(Action write)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            write();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
