using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class PinAndStoreTests
{
    [Fact]
    public void PinVerifiesOnlyWithTheRightDigits()
    {
        var hash = PinHasher.Create("4821");
        Assert.True(PinHasher.Verify("4821", hash));
        Assert.False(PinHasher.Verify("4822", hash));
        Assert.False(PinHasher.Verify("", hash));
        Assert.False(PinHasher.Verify("4821", null));
    }

    [Theory]
    [InlineData("123")]
    [InlineData("12a4")]
    [InlineData("1234567890123")]
    public void InvalidPinsAreRejected(string pin)
    {
        Assert.Throws<ArgumentException>(() => PinHasher.Create(pin));
    }

    [Fact]
    public void FiveWrongPinsLockEntryForFiveMinutes()
    {
        var limiter = new PinAttemptLimiter();
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < 4; i++) limiter.RecordResult(false, now);
        Assert.False(limiter.IsLockedOut(now, out _));
        limiter.RecordResult(false, now);
        Assert.True(limiter.IsLockedOut(now.AddMinutes(4), out _));
        Assert.False(limiter.IsLockedOut(now.AddMinutes(5), out _));
    }

    [Fact]
    public void LockoutsGetLongerAndSurviveARestart()
    {
        PinAttempts? saved = null;
        var limiter = new PinAttemptLimiter { Changed = a => saved = a };
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < 5; i++) limiter.RecordResult(false, now);
        now = now.AddMinutes(5);
        for (var i = 0; i < 5; i++) limiter.RecordResult(false, now);
        Assert.True(limiter.IsLockedOut(now.AddMinutes(9), out _)); // second lockout: 10 minutes
        var restarted = new PinAttemptLimiter(saved: saved);
        Assert.True(restarted.IsLockedOut(now.AddMinutes(9), out _));
        Assert.False(restarted.IsLockedOut(now.AddMinutes(10), out _));
    }

    [Fact]
    public void GuessesAtTheSameTimeCantPassTheLimit()
    {
        var limiter = new PinAttemptLimiter();
        var now = DateTimeOffset.UtcNow;
        var checkedCount = 0;
        Parallel.For(0, 64, _ => limiter.Check(() => { Interlocked.Increment(ref checkedCount); Thread.Sleep(1); return false; }, now));
        Assert.Equal(5, checkedCount);
    }

    [Fact]
    public void ConfigAndStateRoundTripThroughJson()
    {
        var dir = Path.Combine(Path.GetTempPath(), "fg-test-" + Guid.NewGuid());
        try
        {
            var store = new Store(dir);
            var config = DefaultConfig.Create() with { ParentPin = PinHasher.Create("1234") };
            store.SaveConfig(config);
            var until = DateTimeOffset.UtcNow.AddMinutes(30);
            store.SaveState(new LimiterState { Overrides = new() { new() { Kind = OverrideKind.FreeTime, Until = until } } });

            var loaded = store.LoadConfig();
            Assert.Equal(config.Rules.Count, loaded.Rules.Count);
            Assert.Equal(Group.Blocked, loaded.DefaultGroup);
            Assert.Equal(new TimeOnly(18, 0), loaded.Rules.Single(r => r.Id == "minecraft").Schedule[0].Start);
            Assert.True(PinHasher.Verify("1234", loaded.ParentPin));
            Assert.Equal(until, store.LoadState().Overrides.Single().Until);
            Assert.Contains("\"blocked\"", File.ReadAllText(store.ConfigPath), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void MissingFilesFallBackToDefaults()
    {
        var store = new Store(Path.Combine(Path.GetTempPath(), "fg-missing-" + Guid.NewGuid()));
        Assert.Equal(Group.Blocked, store.LoadConfig().DefaultGroup);
        Assert.Empty(store.LoadState().Overrides);
    }

    [Theory]
    [InlineData(@"C:\Windows\explorer.exe", true)]
    [InlineData(@"C:\Windows\System32\svchost.exe", true)]
    [InlineData(@"C:\Program Files\FocusGuard\FocusGuard.Tray.exe", true)]
    [InlineData(@"C:\WindowsGames\game.exe", false)]
    [InlineData(@"C:\Users\kid\Downloads\game.exe", false)]
    [InlineData(@"", true)]
    public void EssentialProcessesAreNeverClosed(string path, bool essential)
    {
        Assert.Equal(essential, Essentials.IsEssential(path, @"C:\Windows", @"C:\Program Files\FocusGuard"));
    }
}

public class StoreSafetyTests
{
    private static Store NewStore() => new(Path.Combine(Path.GetTempPath(), "fg-safe-" + Guid.NewGuid()));

    [Fact]
    public void ADamagedFileFallsBackToTheBackup()
    {
        var store = NewStore();
        store.SaveConfig(new LimiterConfig { Enabled = true });
        store.SaveConfig(new LimiterConfig { Enabled = true, DefaultGroup = Group.Always });
        File.WriteAllText(store.ConfigPath, "");
        var (config, source) = store.TryLoad<LimiterConfig>(store.ConfigPath);
        Assert.Equal(Store.LoadSource.Backup, source);
        Assert.True(config!.Enabled);
        Assert.True(store.LoadConfig().Enabled); // LoadConfig uses the backup too instead of throwing.
    }

    [Fact]
    public void BothCopiesDamagedIsReportedNotTreatedAsNew()
    {
        var store = NewStore();
        store.SaveState(new LimiterState());
        File.WriteAllText(store.StatePath, "{broken");
        File.WriteAllText(store.StatePath + ".bak", "");
        Assert.Equal(Store.LoadSource.Missing, store.TryLoad<LimiterState>(store.StatePath).Source);
        Assert.Throws<InvalidDataException>(() => store.LoadState());
        Assert.True(store.LooksUsed());
    }

    [Fact]
    public void AFreshFolderLooksNew()
    {
        var store = NewStore();
        Assert.False(store.LooksUsed());
        Assert.False(store.LoadConfig().Enabled); // A real first install still starts in setup mode.
    }
}

public class EssentialsTests
{
    private static readonly SystemFolders Folders = new(@"C:\Windows", @"C:\Program Files\FocusGuard", @"C:\Program Files", @"C:\ProgramData");

    [Theory]
    [InlineData(@"C:\Windows\Temp\game.exe")]
    [InlineData(@"C:\Windows\System32\Tasks\game.exe")]
    [InlineData(@"C:\Windows\System32\spool\drivers\color\game.exe")]
    [InlineData(@"C:\Users\kid\Downloads\MsMpEng.exe")]
    [InlineData(@"C:\Users\kid\Downloads\FocusGuard.Tray.exe")]
    [InlineData(@"C:\Games\Microsoft\Windows Defender\game.exe")]
    public void CopiedOrRenamedProgramsAreNotExempt(string path) =>
        Assert.False(Essentials.IsEssential(path, Folders, _ => true));

    [Theory]
    [InlineData(@"C:\Windows\System32\svchost.exe")]
    [InlineData(@"C:\ProgramData\Microsoft\Windows Defender\Platform\4.18\MsMpEng.exe")]
    [InlineData(@"C:\Program Files\FocusGuard\FocusGuard.Tray.exe")]
    public void RealSystemProgramsAreExempt(string path) =>
        Assert.True(Essentials.IsEssential(path, Folders));

    [Theory]
    [InlineData("OneDrive.exe")]
    [InlineData(@"26.228.1122.0003\FileCoAuth.exe")]
    [InlineData(@"26.228.1122.0003\OneDrive.Sync.Service.exe")]
    [InlineData(@"26.228.1122.0003\OneDriveLauncher.exe")]
    [InlineData("OneDriveStandaloneUpdater.exe")]
    public void OneDriveMustReallyBeOneDrive(string file)
    {
        var path = @"C:\Users\kid\AppData\Local\Microsoft\OneDrive\" + file;
        Assert.False(Essentials.IsEssential(@"C:\Users\kid\Downloads\" + file, Folders, _ => true));
        Assert.True(Essentials.IsEssential(path, Folders, _ => true));
        Assert.False(Essentials.IsEssential(path, Folders, _ => false));
        Assert.False(Essentials.IsEssential(path, Folders));
    }
}
