using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class RunningFilesTests
{
    private const string Path = @"C:\Tools\tool.exe";
    private static readonly DateTime Start = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
    private static RuleEngine Engine(Group group) => new(RuleEditor.SetAppGroup(new LimiterConfig(), Path, group), new LimiterState());

    [Fact]
    public void AProgramSeenBeforeItsFileMovedIsJudgedAsItWas()
    {
        var files = new RunningFiles();
        files.Note(1, new AppInfo(Path, "O=Acme"), false, _ => Start);
        files.Note(2, new AppInfo(Path), true, _ => Start);
        var judged = files.Judge(1, Path, Start);
        Assert.False(judged.Unknown);
        Assert.Equal("O=Acme", judged.App.Publisher);
        Assert.NotNull(RunningFiles.RuleFor(judged, Engine(Group.Always)));
        Assert.True(files.Judge(2, Path, Start).LeftOpen);
    }

    [Fact]
    public void OneNeverSeenGetsNothingFromTheFileAtItsPath()
    {
        var judged = new RunningFiles().Judge(1, Path, Start);
        Assert.True(judged.Unknown);
        Assert.False(judged.LeftOpen);
        Assert.Null(RunningFiles.RuleFor(judged, Engine(Group.Always)));
        Assert.NotNull(RunningFiles.RuleFor(judged, Engine(Group.Blocked)));
    }

    [Fact]
    public void AnotherProgramWithTheSameNumberIsNotTheOneSeen()
    {
        var files = new RunningFiles();
        files.Note(1, new AppInfo(Path), true, _ => Start);
        Assert.True(files.Judge(1, Path, Start.AddSeconds(5)).Unknown);
        Assert.True(files.Judge(1, @"C:\Other\tool.exe", Start).Unknown);
        Assert.True(files.Judge(1, Path, null).Unknown);
        files.KeepOnly(new HashSet<int> { 2 });
        Assert.True(files.Judge(1, Path, Start).Unknown);
    }

    [Fact]
    public void OneThatCantBeConfirmedIsLookedAtAgainBeforeItIsJudged()
    {
        var files = new RunningFiles();
        for (var i = 0; i < RunningFiles.MaxWaits; i++) Assert.True(files.Wait(1));
        Assert.False(files.Wait(1));
        Assert.False(files.Wait(1));
        files.Note(1, new AppInfo(Path), false, _ => Start);
        Assert.True(files.Wait(1));
    }
}
