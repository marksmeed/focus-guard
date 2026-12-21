using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class PinResetTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 21, 18, 0, 0, TimeSpan.Zero);

    [Fact]
    public void RightCodeWorksOnce()
    {
        var r = new PinReset();
        var code = r.Issue(T0, out _)!;
        Assert.Matches("^[0-9]{6}$", code);
        Assert.Null(r.Verify(code, T0.AddMinutes(1)));
        Assert.NotNull(r.Verify(code, T0.AddMinutes(1)));
    }

    [Fact]
    public void ExpiresAfterFifteenMinutes()
    {
        var r = new PinReset();
        var code = r.Issue(T0, out _)!;
        Assert.NotNull(r.Verify(code, T0.AddMinutes(16)));
    }

    [Fact]
    public void FiveWrongTriesCancelTheCode()
    {
        var r = new PinReset();
        var code = r.Issue(T0, out _)!;
        var wrong = code == "000000" ? "111111" : "000000";
        for (var i = 0; i < PinReset.MaxTries; i++) Assert.NotNull(r.Verify(wrong, T0));
        Assert.NotNull(r.Verify(code, T0));
    }

    [Fact]
    public void OneCodeEveryTwoMinutes()
    {
        var r = new PinReset();
        Assert.NotNull(r.Issue(T0, out _));
        Assert.Null(r.Issue(T0.AddSeconds(30), out var wait));
        Assert.True(wait > TimeSpan.Zero);
        Assert.NotNull(r.Issue(T0.AddMinutes(3), out _));
    }
}
