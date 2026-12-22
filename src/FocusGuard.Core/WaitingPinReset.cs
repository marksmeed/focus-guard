namespace FocusGuard.Core;

/// <summary>
/// Forgot PIN on a PC that has had a phone connected: no code can be asked for until a day after the first press, because
/// a child who can open that phone can often read its email too. Parents are told in the meantime and can cancel it, and
/// a parent with a phone has a quicker way: the phone app can change the PC PIN. There is no code during the wait, so
/// nothing about one is kept here.
/// </summary>
/// <param name="ReadyAt">When a code can be asked for.</param>
/// <param name="Told">How many times the phones have been reminded.</param>
public sealed record WaitingPinReset(DateTimeOffset ReadyAt, int Told = 0)
{
    public static readonly TimeSpan Wait = TimeSpan.FromHours(24);
    /// <summary>After this long without being used, the wait has to start again.</summary>
    public static readonly TimeSpan OpenFor = TimeSpan.FromHours(48);

    public DateTimeOffset Until => ReadyAt + OpenFor;

    /// <summary>Whether Forgot PIN has to wait on this PC.</summary>
    public static bool Needed(LimiterConfig config) => config.HadPhone;

    /// <summary>The one that is running or over now, or null.</summary>
    public static WaitingPinReset? Current(LimiterConfig config, DateTimeOffset now) => config.PinReset is { } r && now <= r.Until ? r : null;

    /// <summary>Starts the wait. Pressing again doesn't start it again, so a child can't put it off.</summary>
    public static LimiterConfig Start(LimiterConfig config, DateTimeOffset now) =>
        Current(config, now) is null ? config with { PinReset = new WaitingPinReset(now + Wait) } : config;

    public bool IsOver(DateTimeOffset now) => now >= ReadyAt;

    /// <summary>How many reminders should have gone out by now: one halfway, and one when the wait is over.</summary>
    public int Due(DateTimeOffset now) => IsOver(now) ? 2 : now >= ReadyAt - Wait / 2 ? 1 : 0;
}
