namespace FocusGuard.Core;

/// <summary>
/// Forgot PIN without a phone, on a PC that has had one connected. An emailed code isn't enough there, because a child may be
/// able to read the parent's email: a parent also allows the new PIN on the phone (<see cref="PinApproval"/>). One who can't
/// use the phone, or an authenticator app if one is set up, starts this wait instead, and a day later a code is enough by itself. Parents are told in the meantime and can cancel it.
/// </summary>
/// <param name="ReadyAt">When a code is enough by itself.</param>
/// <param name="Told">How many times the phones have been reminded.</param>
public sealed record WaitingPinReset(DateTimeOffset ReadyAt, int Told = 0)
{
    public static readonly TimeSpan Wait = TimeSpan.FromHours(24);
    /// <summary>After this long without being used, the wait has to start again.</summary>
    public static readonly TimeSpan OpenFor = TimeSpan.FromHours(48);

    public DateTimeOffset Until => ReadyAt + OpenFor;

    /// <summary>Whether a code needs a second step on this PC.</summary>
    public static bool Needed(LimiterConfig config) => config.HadPhone || config.AuthenticatorSecret is not null;

    /// <summary>The one that is running or over now, or null.</summary>
    public static WaitingPinReset? Current(LimiterConfig config, DateTimeOffset now) => config.PinReset is { } r && now <= r.Until ? r : null;

    /// <summary>Starts the wait. Pressing again doesn't start it again, so a child can't put it off.</summary>
    public static LimiterConfig Start(LimiterConfig config, DateTimeOffset now) =>
        Current(config, now) is null ? config with { PinReset = new WaitingPinReset(now + Wait) } : config;

    public bool IsOver(DateTimeOffset now) => now >= ReadyAt;

    /// <summary>How many reminders should have gone out by now: one halfway, and one when the wait is over.</summary>
    public int Due(DateTimeOffset now) => IsOver(now) ? 2 : now >= ReadyAt - Wait / 2 ? 1 : 0;
}
