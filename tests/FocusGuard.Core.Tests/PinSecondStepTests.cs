using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class PinSecondStepTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
    private static readonly PinHash Pin = new("salt", "hash", 1);

    [Fact]
    public void A_new_PIN_is_given_out_once_and_only_for_the_right_id()
    {
        var a = new PinApproval();
        var old = a.Ask(new PinHash("old", "old", 1), T0);
        var id = a.Ask(Pin, T0);
        Assert.Null(a.Allow(old, T0));
        Assert.Equal(PinAnswer.Gone, a.Look(old, T0));
        Assert.Equal(id, a.Current(T0)!.Id);
        Assert.Same(Pin, a.Allow(id, T0));
        Assert.Null(a.Allow(id, T0));
        Assert.Null(a.Current(T0));
        Assert.Equal(PinAnswer.Allowed, a.Look(id, T0));
    }

    [Fact]
    public void A_refused_or_late_one_cannot_be_allowed()
    {
        var a = new PinApproval();
        var id = a.Ask(Pin, T0);
        Assert.True(a.Refuse(T0));
        Assert.False(a.Refuse(T0));
        Assert.Equal(PinAnswer.Refused, a.Look(id, T0));
        Assert.Null(a.Allow(id, T0));
        id = a.Ask(Pin, T0);
        Assert.Null(a.Allow(id, T0.AddMinutes(16)));
        Assert.Equal(PinAnswer.Gone, a.Look(id, T0.AddMinutes(16)));
        Assert.Null(new PinApproval().Allow(null, T0));
    }

    [Theory] // From RFC 6238, cut to 6 digits.
    [InlineData(59, "287082")]
    [InlineData(1111111109, "081804")]
    [InlineData(1111111111, "050471")]
    [InlineData(1234567890, "005924")]
    [InlineData(2000000000, "279037")]
    [InlineData(20000000000, "353130")]
    public void Authenticator_codes_match_the_standard(long at, string code) =>
        Assert.Equal(code, Authenticator.Code("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", DateTimeOffset.FromUnixTimeSeconds(at)));

    [Fact]
    public void An_authenticator_code_works_for_about_a_minute()
    {
        var secret = Authenticator.NewSecret();
        Assert.Matches("^[A-Z2-7]{32}$", secret);
        var code = Authenticator.Code(secret, T0);
        Assert.True(Authenticator.IsRight(secret, $" {code[..3]} {code[3..]}", T0.AddSeconds(30)));
        Assert.False(Authenticator.IsRight(secret, code, T0.AddSeconds(90)));
        Assert.False(Authenticator.IsRight(secret, "", T0));
        Assert.False(Authenticator.IsRight(null, code, T0));
    }

    [Fact]
    public void A_wrong_second_code_counts_as_a_try_and_keeps_the_emailed_one()
    {
        var r = new PinReset();
        var code = r.Issue(T0, out _)!;
        Assert.NotNull(r.Verify(code, T0, () => false));
        Assert.Null(r.Verify(code, T0, () => true));
        code = r.Issue(T0.AddMinutes(3), out _)!;
        for (var i = 0; i < PinReset.MaxTries; i++) Assert.NotNull(r.Verify(code, T0.AddMinutes(3), () => false));
        Assert.NotNull(r.Verify(code, T0.AddMinutes(3), () => true));
    }

    [Fact]
    public void A_PC_with_an_authenticator_app_needs_a_second_step() =>
        Assert.True(WaitingPinReset.Needed(new LimiterConfig { AuthenticatorSecret = "A" }));

    [Theory]
    [InlineData("rhubarb", false)]
    [InlineData("12/03/2014", false)]
    [InlineData("aaaaaaaaab", false)]
    [InlineData("Samuel123", false)]
    [InlineData("purple kettle Samuel", true)]
    [InlineData("purple kettle", true)]
    public void Easy_words_are_not_taken(string word, bool good) =>
        Assert.Equal(good, MemorableWord.Problem(word, new[] { "Samuel", "SAM-PC", null }) is null);

    [Fact]
    public void Capitals_and_spaces_in_the_word_do_not_matter()
    {
        var stored = MemorableWord.Create("Purple  Kettle");
        Assert.True(MemorableWord.IsRight(" purple kettle ", stored));
        Assert.False(MemorableWord.IsRight("purple kettl", stored));
        Assert.False(MemorableWord.IsRight("", stored));
        Assert.False(MemorableWord.IsRight("purple kettle", null));
    }

    [Fact]
    public void Three_wrong_words_mean_an_hour_and_then_longer_up_to_a_day()
    {
        var limiter = MemorableWord.Limiter(null);
        var now = T0;
        foreach (var hours in new[] { 1, 2, 4, 8, 16, 24, 24 })
        {
            DateTimeOffset? until = null;
            for (var i = 0; i < 3; i++) (_, until) = limiter.Check(() => false, now);
            Assert.Equal(now.AddHours(hours), until);
            Assert.False(limiter.Check(() => true, now.AddMinutes(30)).Ok);
            now = now.AddHours(hours);
        }
    }
}
