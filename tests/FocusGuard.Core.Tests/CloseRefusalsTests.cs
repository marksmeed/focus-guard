using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class CloseRefusalsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 18, 0, 0, TimeSpan.Zero);

    [Fact]
    public void SaysNothingWhileTriesAreFewEnoughToBeAClosingApp()
    {
        var r = new CloseRefusals(noteAfter: 5, alertAfter: 15);
        for (var i = 1; i < 5; i++)
            Assert.Equal((false, false), r.Refused(100, "Minecraft", Now));
    }

    [Fact]
    public void NotesAfterTheNoteThresholdButDoesNotAlertYet()
    {
        var r = new CloseRefusals(noteAfter: 5, alertAfter: 15);
        for (var i = 1; i < 5; i++) r.Refused(100, "Minecraft", Now);
        Assert.Equal((true, false), r.Refused(100, "Minecraft", Now));
    }

    [Fact]
    public void AlertsOnceTheTriesKeepComing()
    {
        var r = new CloseRefusals(noteAfter: 5, alertAfter: 15);
        (bool Note, bool Alert) last = (false, false);
        for (var i = 1; i <= 15; i++) last = r.Refused(100, "Minecraft", Now);
        Assert.True(last.Alert);
    }

    [Fact]
    public void NotesAndAlertsAtMostOncePerRepeatWindowForTheSameName()
    {
        var r = new CloseRefusals(noteAfter: 2, alertAfter: 3, repeat: TimeSpan.FromHours(1));
        Assert.Equal((false, false), r.Refused(100, "Roblox", Now));
        Assert.Equal((true, false), r.Refused(100, "Roblox", Now));
        Assert.Equal((false, true), r.Refused(100, "Roblox", Now));
        // Still stuck a few minutes later: nothing more is said.
        Assert.Equal((false, false), r.Refused(100, "Roblox", Now.AddMinutes(5)));
        // After the window both are due again, together on the next refused tick.
        var later = Now.AddHours(1).AddMinutes(1);
        Assert.Equal((true, true), r.Refused(100, "Roblox", later));
        Assert.Equal((false, false), r.Refused(100, "Roblox", later));
    }

    [Fact]
    public void CountsEachProgramOnItsOwn()
    {
        var r = new CloseRefusals(noteAfter: 2, alertAfter: 99);
        Assert.Equal((false, false), r.Refused(100, "Roblox", Now));
        Assert.Equal((false, false), r.Refused(200, "Steam", Now));
        Assert.Equal((true, false), r.Refused(100, "Roblox", Now));
        Assert.Equal((true, false), r.Refused(200, "Steam", Now));
    }

    [Fact]
    public void AClosedOrGoneProgramStartsAfresh()
    {
        var r = new CloseRefusals(noteAfter: 3, alertAfter: 99);
        r.Refused(100, "Roblox", Now);
        r.Refused(100, "Roblox", Now);
        r.Closed(100);
        Assert.Equal((false, false), r.Refused(100, "Roblox", Now));

        r.Refused(200, "Steam", Now);
        r.Refused(200, "Steam", Now);
        r.KeepOnly(new[] { 999 }); // 200 no longer running, so its count is forgotten.
        Assert.Equal((false, false), r.Refused(200, "Steam", Now));
    }
}
