namespace FocusGuard.Core.Tests;

public class BootHistoryTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 22, 8, 0, 0, TimeSpan.Zero);
    private static BootHistory.StartEvent E(long id, int hours, bool full = true) => new(id, full, T.AddHours(hours));

    [Fact]
    public void FirstCheckReportsNothing()
    {
        var h = new BootHistory(new());
        Assert.Empty(h.NoteStarts(new[] { E(1, -30), E(2, 0) }));
        Assert.Equal(2, h.LastStartRecord);
    }

    [Fact]
    public void StartWithoutFocusGuardIsFoundOnce()
    {
        var h = new BootHistory(new());
        h.NoteStarts(new[] { E(5, 0) });
        Assert.Equal(new[] { T.AddHours(2) }, h.NoteStarts(new[] { E(5, 0), E(9, 2), E(12, 5) }));
        Assert.Empty(h.NoteStarts(new[] { E(5, 0), E(9, 2), E(12, 5) }));
    }

    [Fact]
    public void TheCurrentStartIsNeverMissedEvenLongAfter()
    {
        var h = new BootHistory(new());
        h.NoteStarts(new[] { E(5, 0) });
        // FocusGuard started before this start's event was written, or restarted hours later: still not missed.
        Assert.Empty(h.NoteStarts(new[] { E(5, 0), E(9, 3) }));
    }

    [Fact]
    public void ClockTimesDontMatterAndFastStartupDoesntCount()
    {
        var h = new BootHistory(new());
        h.NoteStarts(new[] { E(5, 0) });
        Assert.Empty(h.NoteStarts(new[] { E(5, 0), E(7, 3, full: false), E(9, -400) }));
    }

    [Fact]
    public void SkipNextReportAfterAStartThatWasntFound()
    {
        var h = new BootHistory(new());
        h.NoteStarts(new[] { E(5, 0) });
        h.SkipNextReport = true;
        Assert.Empty(h.NoteStarts(new[] { E(5, 0), E(9, 2), E(12, 5) }));
        Assert.False(h.SkipNextReport);
    }

    [Fact]
    public void ClearedLogStartsAgain()
    {
        var h = new BootHistory(new());
        h.NoteStarts(new[] { E(500, 0) });
        Assert.Empty(h.NoteStarts(new[] { E(3, 1) }));
        Assert.Equal(3, h.LastStartRecord);
    }

    [Fact]
    public void EachClearIsReportedOnce()
    {
        var h = new BootHistory(new());
        Assert.False(h.NoteClear("40|2026-12-01"));
        h.NoteStarts(new[] { E(5, 0) });
        Assert.False(h.NoteClear("40|2026-12-01"));
        Assert.True(h.NoteClear("2|2026-12-22"));
        Assert.False(h.NoteClear("2|2026-12-22"));
    }

    [Fact]
    public void SafeModeIsToldAgainAtTheNextNormalStart()
    {
        var h = new BootHistory(new());
        h.NoteStart(T, false);
        Assert.Empty(h.NoteStart(T.AddHours(1), true));
        Assert.Equal(new[] { T.AddHours(1) }, h.NoteStart(T.AddHours(2), false));
        Assert.Empty(h.NoteStart(T.AddHours(3), false));
    }

    [Fact]
    public void SavesAndLoads()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var h = new BootHistory(new());
        h.NoteStart(T, true);
        h.NoteStarts(new[] { E(7, 0) });
        h.Save(path);
        var back = BootHistory.Load(path);
        Assert.Single(back.Boots);
        Assert.True(back.Boots[0].SafeMode);
        Assert.Equal(7, back.LastStartRecord);
        File.Delete(path);
        Assert.Empty(BootHistory.Load(path).Boots);
    }
}
