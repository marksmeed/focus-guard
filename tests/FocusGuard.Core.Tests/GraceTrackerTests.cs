using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class GraceTrackerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 21, 18, 0, 0, TimeSpan.Zero);

    [Fact]
    public void FirstBlockGetsThirtySecondsThenCloses()
    {
        var g = new GraceTracker();
        Assert.Equal(T0.AddSeconds(30), g.Check("mc", T0, null));
        g.EndScan(T0);
        Assert.Equal(T0.AddSeconds(30), g.Check("mc", T0.AddSeconds(10), null));
        g.EndScan(T0.AddSeconds(10));
        Assert.Null(g.Check("mc", T0.AddSeconds(31), null));
    }

    [Fact]
    public void EndNowClosesStraightAwayAndCountsAsUsed()
    {
        var g = new GraceTracker();
        g.Check("mc", T0, null);
        g.EndScan(T0);
        g.EndNow("mc", T0.AddSeconds(3));
        Assert.Null(g.Check("mc", T0.AddSeconds(3), null));
        Assert.Null(g.Check("mc", T0.AddMinutes(5), null));
    }

    [Fact]
    public void AskingDuringGraceExtendsOnceAndIsCapped()
    {
        var g = new GraceTracker();
        g.Check("mc", T0, null);
        g.EndScan(T0);
        var extended = g.Check("mc", T0.AddSeconds(5), T0.AddSeconds(4));
        Assert.Equal(T0.AddSeconds(30) + TimeSpan.FromMinutes(2), extended);
        g.EndScan(T0.AddSeconds(5));
        // Asking again doesn't extend further.
        Assert.Equal(extended, g.Check("mc", T0.AddSeconds(60), T0.AddSeconds(59)));
        g.EndScan(T0.AddSeconds(60));
        Assert.Null(g.Check("mc", T0.AddMinutes(3), T0.AddSeconds(59)));
    }

    [Fact]
    public void AskingDuringTheWarningCountsOnceTheTimeIsUp()
    {
        var g = new GraceTracker();
        var closes = T0.AddSeconds(30) + GraceTracker.RequestExtension;
        Assert.Equal(closes, g.Check("mc", T0, T0.AddMinutes(-6), TimeSpan.FromMinutes(10)));
        g.EndScan(T0);
        // Asking again doesn't extend further.
        Assert.Equal(closes, g.Check("mc", T0.AddSeconds(20), T0.AddSeconds(19), TimeSpan.FromMinutes(10)));
    }

    [Fact]
    public void AskingBeforeOpeningSomethingThatIsNotAllowedGivesNoExtraTime()
    {
        var g = new GraceTracker();
        Assert.Equal(T0.AddSeconds(30), g.Check("mc", T0, T0.AddMinutes(-6)));
        Assert.Equal(T0.AddSeconds(30), new GraceTracker().Check("mc", T0, T0.AddMinutes(-11), TimeSpan.FromMinutes(10)));
    }

    [Fact]
    public void OldRequestDoesNotExtend()
    {
        var g = new GraceTracker();
        g.Check("mc", T0, null);
        Assert.Equal(T0.AddSeconds(30), g.Check("mc", T0.AddSeconds(1), T0.AddHours(-1)));
    }

    [Fact]
    public void ReopeningWithinCooldownClosesStraightAway()
    {
        var g = new GraceTracker();
        g.Check("mc", T0, null);
        g.EndScan(T0);
        g.EndScan(T0.AddSeconds(5)); // the child closed it during the countdown
        Assert.Null(g.Check("mc", T0.AddMinutes(2), null));
        g.EndScan(T0.AddMinutes(2));
        Assert.Equal(T0.AddMinutes(11).AddSeconds(30), g.Check("mc", T0.AddMinutes(11), null));
    }

    [Fact]
    public void AppsAreTrackedSeparately()
    {
        var g = new GraceTracker();
        g.Check("mc", T0, null);
        Assert.Equal(T0.AddSeconds(30), g.Check("roblox", T0, null));
    }
}

public class ParentEmailTests
{
    [Theory]
    [InlineData("mark@example.com", true)]
    [InlineData("a.b@sub.example.co.uk", true)]
    [InlineData("mark@example", false)]
    [InlineData("@example.com", false)]
    [InlineData("mark @example.com", false)]
    [InlineData("mark@@example.com", false)]
    public void ChecksFormat(string email, bool ok) => Assert.Equal(ok, ParentEmail.LooksValid(email));

    [Fact]
    public void MasksTheName() => Assert.Equal("m*****@example.com", ParentEmail.Mask("markus@example.com"));
}
