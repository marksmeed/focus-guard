namespace FocusGuard.Core.Tests;

public class ProgramRecordTests
{
    private static readonly TimeSpan Now = TimeSpan.FromHours(7);
    private static readonly (string, string?)[] Core = { ("FocusGuard.Core.dll", "AA") };

    [Fact]
    public void ABuildIsNamedByMoreThanItsVersion()
    {
        var core = ProgramRecord.BuildOf(typeof(ProgramRecord).Assembly);
        Assert.Equal(core, ProgramRecord.BuildOf(typeof(ProgramRecord).Assembly));
        Assert.NotEqual(core, ProgramRecord.BuildOf(typeof(ProgramRecordTests).Assembly));
        Assert.Contains(typeof(ProgramRecord).Module.ModuleVersionId.ToString("N"), core);
    }

    [Fact]
    public void FilesThatStayWrongAreReportedOnceADay()
    {
        var reported = new ProgramRecord.Reported();
        Assert.True(reported.IsNews(Core, false, Now));
        for (var minute = 1; minute < 24 * 60; minute += 61) Assert.False(reported.IsNews(Core, false, Now + TimeSpan.FromMinutes(minute)));
        Assert.True(reported.IsNews(Core, false, Now + TimeSpan.FromDays(1)));
        Assert.False(reported.IsNews(Core, false, Now + TimeSpan.FromMinutes(24 * 60 + 1)));
    }

    [Fact]
    public void AnythingNewIsReportedWithinHalfAnHour()
    {
        var reported = new ProgramRecord.Reported();
        (string, string?)[] again = { ("FocusGuard.Core.dll", "BB") }, more = { ("FocusGuard.Core.dll", "BB"), ("FocusGuard.Tray.dll", null) };
        Assert.True(reported.IsNews(Core, false, Now));
        Assert.False(reported.IsNews(again, false, Now + TimeSpan.FromMinutes(5)));
        Assert.True(reported.IsNews(again, false, Now + TimeSpan.FromMinutes(30))); // held back, not lost
        Assert.False(reported.IsNews(again, false, Now + TimeSpan.FromMinutes(90)));
        Assert.True(reported.IsNews(more, false, Now + TimeSpan.FromMinutes(91)));
    }

    [Fact]
    public void TheSameChangeAfterItWasPutRightIsNews()
    {
        var reported = new ProgramRecord.Reported();
        Assert.True(reported.IsNews(Core, true, Now));
        Assert.False(reported.IsNews(Core, true, Now + TimeSpan.FromMinutes(1)));
        Assert.True(reported.IsNews(Core, false, Now + TimeSpan.FromHours(1)));
        Assert.False(reported.IsNews(Core, false, Now + TimeSpan.FromHours(2)));
        reported.Clear();
        Assert.True(reported.IsNews(Core, false, Now + TimeSpan.FromHours(3)));
    }

    [Fact]
    public void ATimerThatStartsAgainHoldsNothingBack()
    {
        var reported = new ProgramRecord.Reported();
        Assert.True(reported.IsNews(Core, false, TimeSpan.Zero)); // the first is always told
        Assert.True(reported.IsNews(Core, false, Now + TimeSpan.FromDays(1)));
        Assert.True(reported.IsNews(Core, false, Now));
        Assert.False(reported.IsNews(Core, false, Now + TimeSpan.FromMinutes(1)));
    }
}
