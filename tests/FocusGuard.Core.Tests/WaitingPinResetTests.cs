using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class WaitingPinResetTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Only_a_PC_that_has_had_a_phone_waits()
    {
        Assert.False(WaitingPinReset.Needed(new LimiterConfig()));
        Assert.True(WaitingPinReset.Needed(new LimiterConfig { HadPhone = true }));
    }

    [Fact]
    public void Pressing_again_keeps_the_time()
    {
        var first = WaitingPinReset.Start(new LimiterConfig(), T0);
        Assert.Equal(T0.AddHours(24), first.PinReset!.ReadyAt);
        Assert.False(first.PinReset.IsOver(T0.AddHours(23.9)));
        Assert.True(first.PinReset.IsOver(T0.AddHours(24)));
        Assert.Same(first, WaitingPinReset.Start(first, T0.AddHours(20)));
    }

    [Fact]
    public void It_ends_after_two_days_and_then_the_wait_starts_again()
    {
        var config = WaitingPinReset.Start(new LimiterConfig(), T0);
        Assert.NotNull(WaitingPinReset.Current(config, T0.AddHours(72)));
        Assert.Null(WaitingPinReset.Current(config, T0.AddHours(73)));
        Assert.Equal(T0.AddHours(97), WaitingPinReset.Start(config, T0.AddHours(73)).PinReset!.ReadyAt);
    }

    [Fact]
    public void Phones_are_reminded_halfway_and_when_it_is_over()
    {
        var waiting = WaitingPinReset.Start(new LimiterConfig(), T0).PinReset!;
        Assert.Equal(new[] { 0, 0, 1, 1, 2 }, new[] { 0, 11, 12, 23, 24 }.Select(h => waiting.Due(T0.AddHours(h))));
    }

    [Fact]
    public void It_is_saved_with_the_settings()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var store = new Store(folder.FullName);
            var config = WaitingPinReset.Start(new LimiterConfig { HadPhone = true }, T0);
            store.SaveConfig(config);
            var back = store.LoadConfig();
            Assert.Equal((true, config.PinReset), (back.HadPhone, back.PinReset));
        }
        finally { folder.Delete(true); }
    }
}
