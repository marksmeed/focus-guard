namespace FocusGuard.Core.Tests;

public class SiteVisitTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 22, 16, 0, 0, TimeSpan.Zero);
    private readonly string _folder = Directory.CreateTempSubdirectory().FullName;
    private string File => Path.Combine(_folder, "visits.jsonl");

    public void Dispose() => Directory.Delete(_folder, true);

    private static void Look(SiteVisitLog log, string site, double fromSeconds, double toSeconds)
    {
        for (var s = fromSeconds; s <= toSeconds; s += 2) log.Note(new[] { (site, site, (string?)null) }, Start.AddSeconds(s));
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
    public void A_search_is_a_row_of_its_own_however_short()
    {
        var log = new SiteVisitLog(File, Start);
        log.Note(new[] { ("google.com", "Google", (string?)null), ("google.com", "Google", "volcano facts") }, Start);
        log.Note(new[] { ("google.com", "Google", (string?)"volcano facts") }, Start.AddSeconds(60)); // Back to the results.
        log.Flush();
        var search = Assert.Single(new SiteVisitLog(File, Start.AddHours(1)).Recent(Start, 10));
        Assert.Equal(("google.com", "volcano facts"), (search.Site, search.Search));
    }

    [Fact]
    public void Many_searches_do_not_push_the_visits_off_the_list()
    {
        var log = new SiteVisitLog(File, Start);
        Look(log, "bbc.co.uk", 0, 90);
        var searches = Enumerable.Range(0, 5000).Select(i => ("google.com", "Google", (string?)$"words {i}")).ToList();
        log.Note(searches, Start.AddSeconds(100));
        log.Flush();
        foreach (var kept in new[] { log, new SiteVisitLog(File, Start.AddHours(1)) })
        {
            Assert.Contains(kept.Recent(Start, 2000), v => v.Site == "bbc.co.uk");
            Assert.InRange(kept.Recent(Start, 100_000).Count, 1000, 2001);
        }
    }

    [Fact]
    public void Deleting_says_when_the_file_could_not_be_changed()
    {
        var log = new SiteVisitLog(File, Start);
        Look(log, "bbc.co.uk", 0, 90);
        Directory.CreateDirectory(File + ".tmp"); // In the way of the new file.
        Assert.False(log.Delete(onlySearches: false));
        Directory.Delete(File + ".tmp");
        Assert.True(log.Delete(onlySearches: false));
        Assert.Equal("", System.IO.File.ReadAllText(File));
    }

    [Fact]
    public void The_list_can_be_deleted_and_old_visits_go_without_new_ones()
    {
        var log = new SiteVisitLog(File, Start);
        Look(log, "bbc.co.uk", 0, 90);
        log.Note(new[] { ("google.com", "Google", (string?)"volcano facts") }, Start.AddSeconds(92));
        log.Delete(onlySearches: true);
        Assert.Equal("bbc.co.uk", Assert.Single(log.Recent(Start, 10)).Site);
        Assert.DoesNotContain("volcano", System.IO.File.ReadAllText(File));
        log.Flush();
        log.DropOld(Start.AddDays(31));
        Assert.Equal("", System.IO.File.ReadAllText(File));

        Look(log, "bbc.co.uk", 100, 190);
        log.Delete(onlySearches: false);
        Assert.Empty(log.Recent(Start, 10));
        Assert.Equal("", System.IO.File.ReadAllText(File));
    }

    [Theory]
    [InlineData("https://www.google.com/search?q=volcano+facts&sca_esv=abc&ved=secret", "volcano facts")]
    [InlineData("google.co.uk/search?hl=en&q=caf%C3%A9%20%22near%20me%22#top", "café \"near me\"")]
    [InlineData("https://www.google.com/search?q=volcano facts", "volcano facts")]
    [InlineData("https://www.bing.com/images/search?q=cats", "cats")]
    [InlineData("https://www.youtube.com/results?search_query=minecraft+houses", "minecraft houses")]
    [InlineData("https://www.youtube.com/watch?v=1&q=private", null)]
    [InlineData("https://accounts.google.com/search?q=private", null)]
    [InlineData("https://www.google.com/maps?q=1+Home+Street", null)]
    [InlineData("https://google.evil.test/search?q=x", null)]
    [InlineData("https://www.nhs.uk/search?q=private", null)]
    [InlineData("https://www.google.com/search?q=", null)]
    [InlineData("https://www.google.com/search", null)]
    [InlineData("volcano facts", null)]
    [InlineData(null, null)]
    [InlineData("google.com/search?q=what+is+https://example.com", "what is https://example.com")]
    [InlineData("view-source:https://www.google.com/search?q=volcano", "volcano")]
    public void Only_the_words_searched_for_are_taken_and_only_from_known_search_sites(string? address, string? words) =>
        Assert.Equal(words, SearchWords.FromAddress(address)?.Words);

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
        for (var s = 0; s <= 20; s += 2) log.Note(new[] { ("a.test", "A", (string?)null), ("b.test", "B", null), ("a.test", "A", null) }, Start.AddSeconds(s));
        Look(log, "a.test", -600, -590);
        Assert.Equal(new[] { 20, 20, 10 }, log.Recent(Start.AddDays(-1), 10).Select(v => v.Seconds));
    }
}
