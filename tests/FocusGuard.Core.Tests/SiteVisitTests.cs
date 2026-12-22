namespace FocusGuard.Core.Tests;

public class SiteVisitTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 22, 16, 0, 0, TimeSpan.Zero);
    private readonly string _folder = Directory.CreateTempSubdirectory().FullName;
    private string File => Path.Combine(_folder, "visits.jsonl");

    public void Dispose() => Directory.Delete(_folder, true);

    private static void Look(SiteVisitLog log, string site, double fromSeconds, double toSeconds)
    {
        for (var s = fromSeconds; s <= toSeconds; s += 2) log.Note(new[] { (site, site) }, Start.AddSeconds(s));
    }

    [Fact]
    public void A_visit_has_its_start_and_how_long_it_was_showing()
    {
        var log = new SiteVisitLog(File, Start);
        Look(log, "bbc.co.uk", 0, 120);
        Look(log, "example.com", 122, 123); // Only passed through.
        Look(log, "bbc.co.uk", 200, 260); // Back soon, so the same visit, without the time away.
        var visit = Assert.Single(log.Recent(Start.AddDays(-1), 10));
        Assert.Equal((Start, "bbc.co.uk", 180), (visit.At, visit.Site, visit.Seconds));
        Assert.Equal("About 3 minutes", visit.HowLong());
        Look(log, "bbc.co.uk", 900, 930);
        Assert.Equal(2, log.Recent(Start.AddDays(-1), 10).Count);
        Assert.Equal("Less than a minute", log.Recent(Start, 1)[0].HowLong());
    }

    [Fact]
    public void Visits_are_still_there_after_a_restart_even_without_a_proper_stop()
    {
        var log = new SiteVisitLog(File, Start);
        Look(log, "bbc.co.uk", 0, 150);
        Assert.Equal(120, Assert.Single(new SiteVisitLog(File, Start.AddMinutes(5)).Recent(Start, 10)).Seconds);
        log = new SiteVisitLog(File, Start.AddMinutes(5));
        Look(log, "example.com", 600, 630);
        log.Flush();
        Assert.Equal(new[] { "example.com", "bbc.co.uk" }, new SiteVisitLog(File, Start.AddHours(1)).Recent(Start, 10).Select(v => v.Site));
    }

    [Fact]
    public void Visits_are_dropped_after_30_days()
    {
        var log = new SiteVisitLog(File, Start);
        Look(log, "bbc.co.uk", 0, 30);
        log.Flush();
        Assert.Empty(new SiteVisitLog(File, Start.AddDays(31)).Recent(Start, 10));
        Assert.DoesNotContain("bbc", System.IO.File.ReadAllText(File));
    }

    [Fact]
    public void Several_windows_and_a_clock_put_back_are_fine()
    {
        var log = new SiteVisitLog(File, Start);
        for (var s = 0; s <= 20; s += 2) log.Note(new[] { ("a.test", "A"), ("b.test", "B"), ("a.test", "A") }, Start.AddSeconds(s));
        Look(log, "a.test", -600, -590);
        Assert.Equal(new[] { 20, 20, 10 }, log.Recent(Start.AddDays(-1), 10).Select(v => v.Seconds));
    }
}
