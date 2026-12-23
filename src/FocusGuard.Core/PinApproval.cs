namespace FocusGuard.Core;

public enum PinAnswer { Waiting, Allowed, Refused, Gone }

/// <summary>
/// The second step of Forgot PIN: a new PIN typed at the PC with the right emailed code, waiting for a parent to allow it
/// on a connected phone. Kept in memory for 15 minutes, as a hash. Only one can be waiting.
/// </summary>
public sealed class PinApproval
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    private readonly object _gate = new();
    private string? _id;
    private PinHash? _pin;
    private DateTimeOffset _at;
    private PinAnswer _answer = PinAnswer.Gone;

    /// <summary>Starts waiting, in place of any earlier one. Returns its id, so an answer can't be meant for another PIN.</summary>
    public string Ask(PinHash pin, DateTimeOffset now)
    {
        lock (_gate)
        {
            (_id, _pin, _at, _answer) = (PhoneCrypto.RandomId(), pin, now, PinAnswer.Waiting);
            return _id;
        }
    }

    /// <summary>The one waiting now, and when it was asked for.</summary>
    public PinAsk? Current(DateTimeOffset now)
    {
        lock (_gate) return Look(_id, now) == PinAnswer.Waiting ? new PinAsk(_id!, _at) : null;
    }

    /// <summary>What a parent said about it. Gone when it took too long, was replaced or was never asked.</summary>
    public PinAnswer Look(string? id, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (id is null || id != _id) return PinAnswer.Gone;
            return _answer == PinAnswer.Waiting && now - _at > Lifetime ? PinAnswer.Gone : _answer;
        }
    }

    /// <summary>Returns the new PIN once, or null if that one isn't waiting any more.</summary>
    public PinHash? Allow(string? id, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (Look(id, now) != PinAnswer.Waiting) return null;
            var pin = _pin;
            (_pin, _answer) = (null, PinAnswer.Allowed);
            return pin;
        }
    }

    /// <summary>Turns down whatever is waiting. False when nothing was.</summary>
    public bool Refuse(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (Look(_id, now) != PinAnswer.Waiting) return false;
            (_pin, _answer) = (null, PinAnswer.Refused);
            return true;
        }
    }
}

/// <summary>A new PIN waiting for a parent's OK.</summary>
public sealed record PinAsk(string Id, DateTimeOffset At);
