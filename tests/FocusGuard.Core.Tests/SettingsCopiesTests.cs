using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class SettingsCopiesTests
{
    private static LimiterConfig Settings(string pin) => new() { ParentPin = new PinHash("salt", pin, 1) };
    private static readonly LimiterConfig Real = Settings("real"), MadeUp = Settings("made up"), Older = Settings("older");

    private static string? Pin(SettingsCopies.Choice choice) => choice.Config?.ParentPin?.Hash;

    [Fact]
    public void The_file_is_used_when_a_copy_agrees()
    {
        foreach (var (first, spare) in new[] { (Real, Real), (Real, null), (null, Real), (MadeUp, Real), (Real, Older) })
            Assert.Equal(new SettingsCopies.Choice(Real), SettingsCopies.Choose(Real, first, spare));
    }

    [Fact]
    public void The_spare_comes_before_the_first_copy()
    {
        Assert.Equal(("real", true), (Pin(SettingsCopies.Choose(null, MadeUp, Real)), SettingsCopies.Choose(null, MadeUp, Real).FileMissing));
        Assert.Equal(("real", true), (Pin(SettingsCopies.Choose(Older, MadeUp, Real)), SettingsCopies.Choose(Older, MadeUp, Real).FileChanged));
    }

    [Fact]
    public void One_copy_is_enough()
    {
        Assert.Equal("real", Pin(SettingsCopies.Choose(null, Real, null)));
        Assert.Equal("real", Pin(SettingsCopies.Choose(MadeUp, Real, null)));
        Assert.Equal("real", Pin(SettingsCopies.Choose(new LimiterConfig(), null, Real)));
    }

    [Fact]
    public void Without_copies_the_file_is_used_as_it_is()
    {
        Assert.Equal(new SettingsCopies.Choice(Real), SettingsCopies.Choose(Real, null, null));
        Assert.Null(SettingsCopies.Choose(null, null, null).Config);
        Assert.Null(SettingsCopies.Choose(null, new LimiterConfig(), null).Config);
    }
}
