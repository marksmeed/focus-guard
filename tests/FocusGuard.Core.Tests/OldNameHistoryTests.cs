using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

/// <summary>History written before the change of name still reads the same after the update.</summary>
public class OldNameHistoryTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void AnOldProtectedEntryStillCountsAsStayedOpen()
    {
        const string old = "FocusGuard tried to close it, but it is protected, so it stayed open";
        Assert.True(AppReport.IsCouldNotClose(old));
        Assert.True(AppReport.IsCouldNotClose(AppReport.CouldNotClose));
        Assert.False(AppReport.IsCouldNotClose("Closed"));
        Assert.False(AppReport.IsCouldNotClose(null));
        var app = new SeenApp { ExeName = "eguiProxy.exe", DisplayName = "ESET Proxy GUI", Path = @"C:\Program Files\ESET\ESET Security\eguiProxy.exe", Starts = 1 };
        var closed = AppReport.Closed(new[] { app }, new[] { new ActivityEntry(At, ActivityType.Blocked, "eguiProxy", old) });
        Assert.True(Assert.Single(closed).Refused);
    }

    [Fact]
    public void AnOldStuckAlertIsStillOneThatCanBeAllowed()
    {
        const string old = "FocusGuard tried to close it but was stopped, so it stayed open. Another program stopped it. (Windows error 5)";
        Assert.True(AppReport.IsCannotClose(old));
        Assert.True(AppReport.IsCannotClose(AppReport.CannotCloseAlert("Another program stopped it.", 5)));
        var several = AppReport.CannotCloseSeveral(new[] { "One", "Two" }, "PC", old);
        Assert.Equal("FocusCollie was stopped from closing One and Two. Another program stopped it.", several.Body);
    }
}
