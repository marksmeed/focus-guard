namespace FocusGuard.Core.Tests;

public class BootHistoryTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 22, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void FirstStartReportsNothing()
    {
        var h = new BootHistory(new());
        var f = h.Note(T, false, new[] { T.AddDays(-3), T });
        Assert.Empty(f.Missed);
        Assert.Empty(f.SafeModeToTell);
    }

    [Fact]
    public void StartWithoutFocusGuardIsFoundOnce()
    {
        var h = new BootHistory(new());
        h.Note(T, false, new[] { T });
        var f = h.Note(T.AddHours(5), false, new[] { T.AddSeconds(40), T.AddHours(2), T.AddHours(5).AddSeconds(30) });
        Assert.Equal(new[] { T.AddHours(2) }, f.Missed);
        var again = h.Note(T.AddHours(5), false, new[] { T, T.AddHours(2), T.AddHours(5) });
        Assert.Empty(again.Missed);
    }

    [Fact]
    public void SafeModeIsToldAgainAtTheNextNormalStart()
    {
        var h = new BootHistory(new());
        h.Note(T, false, new[] { T });
        var inSafe = h.Note(T.AddHours(1), true, new[] { T, T.AddHours(1) });
        Assert.Empty(inSafe.SafeModeToTell);
        var normal = h.Note(T.AddHours(2), false, new[] { T, T.AddHours(1), T.AddHours(2) });
        Assert.Equal(new[] { T.AddHours(1) }, normal.SafeModeToTell);
        Assert.Empty(normal.Missed);
        Assert.Empty(h.Note(T.AddHours(3), false, new[] { T.AddHours(3) }).SafeModeToTell);
    }

    [Fact]
    public void SavesAndLoads()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var h = new BootHistory(new());
        h.Note(T, true, Array.Empty<DateTimeOffset>());
        h.Save(path);
        var back = BootHistory.Load(path);
        Assert.Single(back.Boots);
        Assert.True(back.Boots[0].SafeMode);
        File.Delete(path);
        Assert.Empty(BootHistory.Load(path).Boots);
    }
}
