using FocusGuard.Core;
using Xunit;
using R = FocusGuard.Core.CloseRefusals.Refusal;

namespace FocusGuard.Core.Tests;

public class CloseRefusalsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 18, 0, 0, TimeSpan.Zero);

    [Fact]
    public void SaysNothingWhileTriesAreFewEnoughToBeAClosingApp()
    {
        var r = new CloseRefusals(after: 5, coverAfter: 20);
        for (var i = 1; i < 5; i++)
            Assert.Equal(new R(false, false, false), r.Refused(100, "Minecraft", Now));
    }

    [Fact]
    public void NotesAndAlertsTogetherTheFirstTimeItIsStuck_ButDoesNotCoverYet()
    {
        var r = new CloseRefusals(after: 5, coverAfter: 20);
        for (var i = 1; i < 5; i++) r.Refused(100, "Minecraft", Now);
        Assert.Equal(new R(true, true, false), r.Refused(100, "Minecraft", Now));
    }

    [Fact]
    public void AsksToCoverOnlyAfterLongerThanTheAlert_ThenEveryTry()
    {
        var r = new CloseRefusals(after: 5, coverAfter: 20);
        R last = default;
        for (var i = 1; i < 20; i++) last = r.Refused(100, "Minecraft", Now);
        Assert.False(last.Cover);
        Assert.True(r.Refused(100, "Minecraft", Now).Cover);
        Assert.True(r.Refused(100, "Minecraft", Now).Cover);
    }

    [Fact]
    public void NotesHourlyButTellsThePhoneOnlyOncePerDay()
    {
        var r = new CloseRefusals(after: 1, coverAfter: 99, noteRepeat: TimeSpan.FromHours(1), alertRepeat: TimeSpan.FromDays(1));
        Assert.Equal(new R(true, true, false), r.Refused(100, "Roblox", Now));
        // A few minutes later, still stuck: nothing more.
        Assert.Equal(new R(false, false, false), r.Refused(100, "Roblox", Now.AddMinutes(5)));
        // After an hour: noted again, but the phone isn't told again.
        Assert.Equal(new R(true, false, false), r.Refused(100, "Roblox", Now.AddHours(1).AddMinutes(1)));
        // After a day: the phone is told again too.
        Assert.Equal(new R(true, true, false), r.Refused(100, "Roblox", Now.AddDays(1).AddMinutes(2)));
    }

    [Fact]
    public void DoesNotUseUpTheDailyAlertWhileItCannotAlert()
    {
        var r = new CloseRefusals(after: 5);
        // Slow to end earlier in the day: noted, but no alert is owed for those.
        for (var i = 1; i <= 5; i++) r.Refused(100, "Steam", Now, canAlert: false);
        // Now it's genuinely kept open: the parent must still be told.
        Assert.True(r.Refused(100, "Steam", Now, canAlert: true).Alert);
    }

    [Fact]
    public void CountsEachProgramOnItsOwn()
    {
        var r = new CloseRefusals(after: 2, coverAfter: 99);
        Assert.Equal(new R(false, false, false), r.Refused(100, "Roblox", Now));
        Assert.Equal(new R(false, false, false), r.Refused(200, "Steam", Now));
        Assert.Equal(new R(true, true, false), r.Refused(100, "Roblox", Now));
        Assert.Equal(new R(true, true, false), r.Refused(200, "Steam", Now));
    }

    [Fact]
    public void AProgramAllowedClosedOrGoneStartsAfresh()
    {
        var r = new CloseRefusals(after: 3, coverAfter: 99);
        r.Refused(100, "Roblox", Now);
        r.Refused(100, "Roblox", Now);
        r.Closed(100); // Closed, or allowed again: the run of refusals is broken.
        Assert.Equal(new R(false, false, false), r.Refused(100, "Roblox", Now));

        r.Refused(200, "Steam", Now);
        r.Refused(200, "Steam", Now);
        r.KeepOnly(new[] { 999 }); // 200 no longer refused this scan, so its count is forgotten.
        Assert.Equal(new R(false, false, false), r.Refused(200, "Steam", Now));
    }
}
