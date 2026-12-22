namespace FocusGuard.Core.Tests;

public class RecoveryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 16, 0, 0, TimeSpan.Zero);
    private static readonly Recovery.Found Gone = new(Running: false, Starting: false, AnyService: false, Broken: true, Paused: false, Recovery.Settings.Kept);
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(30);

    [Fact]
    public void RemovedWithoutThePinIsPutBackAfterAMoment()
    {
        Assert.Equal(Recovery.Step.Wait, Recovery.Decide(Gone, TimeSpan.Zero));
        Assert.Equal(Recovery.Step.PutBack, Recovery.Decide(Gone, Recovery.BrokenWait));
    }

    [Fact]
    public void ASlowStartIsGivenTime()
    {
        var stopped = Gone with { AnyService = true, Broken = false };
        Assert.Equal(Recovery.Step.Wait, Recovery.Decide(stopped, Recovery.BrokenWait));
        Assert.Equal(Recovery.Step.PutBack, Recovery.Decide(stopped, Recovery.StoppedWait));
        Assert.Equal(Recovery.Step.Wait, Recovery.Decide(stopped with { Starting = true }, Long));
    }

    [Fact]
    public void NothingIsTouchedWhileItRunsOrIsPaused()
    {
        Assert.Equal(Recovery.Step.Nothing, Recovery.Decide(Gone with { Running = true, AnyService = true }, Long));
        Assert.Equal(Recovery.Step.Nothing, Recovery.Decide(Gone with { Paused = true }, Long));
        Assert.Equal(Recovery.Step.Nothing, Recovery.Decide(Gone with { Settings = Recovery.Settings.Unreadable }, Long));
    }

    [Theory]
    [InlineData(Recovery.Settings.RemovalAllowed)]
    [InlineData(Recovery.Settings.None)]
    public void AfterARemovalWithThePinItRemovesItself(Recovery.Settings settings)
    {
        Assert.Equal(Recovery.Step.RemoveItself, Recovery.Decide(Gone with { Settings = settings }, Long));
        // The pause the PIN started may not have run out yet.
        Assert.Equal(Recovery.Step.RemoveItself, Recovery.Decide(Gone with { Settings = settings, Paused = true }, Long));
        // The uninstaller is still busy, or a parent is installing it again.
        Assert.Equal(Recovery.Step.Nothing, Recovery.Decide(Gone with { Settings = settings, AnyService = true, Paused = true }, Long));
    }

    [Fact]
    public void AServiceStillThereAfterThePauseWasNotRemoved()
    {
        var left = Gone with { Settings = Recovery.Settings.RemovalAllowed, AnyService = true };
        Assert.Equal(Recovery.Step.PutBack, Recovery.Decide(left, Long));
        Assert.Equal(Recovery.Step.Nothing, Recovery.Decide(left with { Settings = Recovery.Settings.None }, Long));
    }

    [Fact]
    public void APauseGoesByFocusGuardsOwnTime()
    {
        // The PC's clock is a day ahead, and FocusGuard knows.
        var state = new LimiterState { MaintenanceUntil = Now.AddMinutes(10), ClockCorrectionSeconds = -86400 };
        Assert.True(Recovery.IsPaused(state, Now.AddDays(1)));
        Assert.False(Recovery.IsPaused(state, Now));
    }

    [Fact]
    public void OnlyAPauseThatFocusGuardCouldHaveSetCounts()
    {
        LimiterState Until(TimeSpan t) => new() { MaintenanceUntil = Now + t };
        Assert.True(Recovery.IsPaused(Until(TimeSpan.FromMinutes(120)), Now));
        Assert.False(Recovery.IsPaused(Until(TimeSpan.FromMinutes(-1)), Now));
        Assert.False(Recovery.IsPaused(Until(TimeSpan.FromDays(300)), Now));
        Assert.False(Recovery.IsPaused(new LimiterState(), Now));
        Assert.False(Recovery.IsPaused(null, Now));
    }

    [Fact]
    public void TheNoteKeepsWhatAnEarlierTryPutBack()
    {
        var path = Path.GetTempFileName();
        try
        {
            new Recovery.Note(Now, Files: true, Services: false).Save(path);
            var note = new Recovery.Note(Now.AddMinutes(5), Files: false, Services: true).With(Recovery.Note.Load(path));
            Assert.Equal(new Recovery.Note(Now, true, true), note);
            Assert.Contains("without the parent PIN", note.Text());
            File.WriteAllText(path, "not json");
            Assert.Null(Recovery.Note.Load(path));
        }
        finally { File.Delete(path); }
    }
}
