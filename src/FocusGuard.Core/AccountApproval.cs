using System.Security.Cryptography;
using System.Text;

namespace FocusGuard.Core;

/// <summary>A Windows account for the parent that someone at the PC wants to make, waiting for a parent's OK.</summary>
public sealed record AccountAsk(string Id, string Name, DateTimeOffset At);

/// <summary>
/// Making the parent's account also needs a yes from a connected phone, because the account stays after the PIN is changed.
/// The PC asks, a phone allows it, and then the PC sends the same name and password again. Kept in memory for 15 minutes,
/// without the password. Only one can be waiting.
/// </summary>
public sealed class AccountApproval
{
    public static readonly TimeSpan Lifetime = PinApproval.Lifetime;

    private readonly object _gate = new();
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    private AccountAsk? _ask;
    private byte[] _what = [];
    private PinAnswer _answer = PinAnswer.Gone;

    private byte[] Mark(string name, string password) => HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes($"{name.Trim()}\0{password}"));

    /// <summary>Starts waiting, in place of any earlier one. Returns its id.</summary>
    public string Ask(string name, string password, DateTimeOffset now)
    {
        lock (_gate)
        {
            (_ask, _what, _answer) = (new AccountAsk(PhoneCrypto.RandomId(), name.Trim(), now), Mark(name, password), PinAnswer.Waiting);
            return _ask.Id;
        }
    }

    public AccountAsk? Current(DateTimeOffset now)
    {
        lock (_gate) return Look(_ask?.Id, now) == PinAnswer.Waiting ? _ask : null;
    }

    /// <summary>What a parent said about it. Gone when it took too long, was replaced, was used or was never asked.</summary>
    public PinAnswer Look(string? id, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (id is null || id != _ask?.Id) return PinAnswer.Gone;
            return _answer != PinAnswer.Refused && now - _ask.At > Lifetime ? PinAnswer.Gone : _answer;
        }
    }

    /// <summary>A parent's yes. False when that one isn't waiting any more.</summary>
    public bool Allow(string? id, DateTimeOffset now) => Answer(id, PinAnswer.Allowed, now);

    /// <summary>Turns down whatever is waiting. False when nothing was.</summary>
    public bool Refuse(DateTimeOffset now)
    {
        lock (_gate) return Answer(_ask?.Id, PinAnswer.Refused, now);
    }

    private bool Answer(string? id, PinAnswer answer, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (Look(id, now) != PinAnswer.Waiting) return false;
            _answer = answer;
            return true;
        }
    }

    /// <summary>Uses up the yes. Only for the name and password it was given for, because the id isn't a secret.</summary>
    public bool Take(string? id, string name, string password, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (Look(id, now) != PinAnswer.Allowed || !CryptographicOperations.FixedTimeEquals(_what, Mark(name, password))) return false;
            (_ask, _what, _answer) = (null, [], PinAnswer.Gone);
            return true;
        }
    }
}
