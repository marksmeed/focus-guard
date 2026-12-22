namespace FocusGuard.Core.Tests;

public class BootHistoryTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 22, 8, 0, 0, TimeSpan.Zero);
    private static BootHistory.StartEvent E(long id, int hours, bool full = true) => new(id, full, T.AddHours(hours));

    [Fact]
    public void FirstStartReportsNothing()
    {
        var h = new BootHistory(new());
        var f = h.Note(T, false, new[] { E(1, -30), E(2, 0) }, justStarted: true);
        Assert.Empty(f.Missed);
        Assert.Empty(f.SafeModeToTell);
        Assert.Equal(2, h.LastStartRecord);
    }

    [Fact]
    public void StartWithoutFocusGuardIsFoundOnce()
    {
        var h = new BootHistory(new());
        h.Note(T, false, new[] { E(5, 0) }, true);
        var f = h.Note(T.AddHours(5), false, new[] { E(5, 0), E(9, 2), E(12, 5) }, true);
        Assert.Equal(new[] { T.AddHours(2) }, f.Missed);
        Assert.Empty(h.Note(T.AddHours(5), false, new[] { E(5, 0), E(9, 2), E(12, 5) }, false).Missed);
    }

    [Fact]
    public void ClockTimesDontMatterAndFastStartupDoesntCount()
    {
        var h = new BootHistory(new());
        h.Note(T, false, new[] { E(5, 0) }, true);
        // This start's event has a wrong time; a fast startup came in between.
        var f = h.Note(T.AddHours(5), false, new[] { E(5, 0), E(7, 3, full: false), E(9, -400) }, true);
        Assert.Empty(f.Missed);
    }

    [Fact]
    public void ServiceRestartWithoutWindowsStartingReportsNothing()
    {
        var h = new BootHistory(new());
        h.Note(T, false, new[] { E(5, 0) }, true);
        Assert.Empty(h.Note(T, false, new[] { E(5, 0) }, false).Missed);
    }

    [Fact]
    public void ClearedLogStartsAgain()
    {
        var h = new BootHistory(new());
        h.Note(T, false, new[] { E(500, 0) }, true);
        Assert.Empty(h.Note(T.AddHours(1), false, new[] { E(3, 1) }, true).Missed);
        Assert.Equal(3, h.LastStartRecord);
    }

    [Fact]
    public void SafeModeIsToldAgainAtTheNextNormalStart()
    {
        var h = new BootHistory(new());
        h.Note(T, false, new[] { E(1, 0) }, true);
        var inSafe = h.Note(T.AddHours(1), true, new[] { E(1, 0), E(2, 1) }, true);
        Assert.Empty(inSafe.SafeModeToTell);
        Assert.Empty(inSafe.Missed);
        var normal = h.Note(T.AddHours(2), false, new[] { E(1, 0), E(2, 1), E(3, 2) }, true);
        Assert.Equal(new[] { T.AddHours(1) }, normal.SafeModeToTell);
        Assert.Empty(normal.Missed);
        Assert.Empty(h.Note(T.AddHours(3), false, new[] { E(4, 3) }, true).SafeModeToTell);
    }

    [Fact]
    public void SavesAndLoads()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var h = new BootHistory(new());
        h.Note(T, true, new[] { E(7, 0) }, true);
        h.Save(path);
        var back = BootHistory.Load(path);
        Assert.Single(back.Boots);
        Assert.True(back.Boots[0].SafeMode);
        Assert.Equal(7, back.LastStartRecord);
        File.Delete(path);
        Assert.Empty(BootHistory.Load(path).Boots);
    }
}
