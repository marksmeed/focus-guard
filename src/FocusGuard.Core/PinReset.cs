using System.Security.Cryptography;
using System.Text;

namespace FocusGuard.Core;

/// <summary>
/// One-time codes for resetting a forgotten PIN. The code is emailed to the parent; only its hash is kept, in memory,
/// for 15 minutes, with at most 5 tries and one new code every 2 minutes.
/// </summary>
public sealed class PinReset
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan MinInterval = TimeSpan.FromMinutes(2);
    public const int MaxTries = 5;

    private byte[]? _hash;
    private DateTimeOffset _expires;
    private DateTimeOffset _lastIssued = DateTimeOffset.MinValue;
    private int _tries;

    /// <summary>Makes a new 6-digit code, or returns null with how long to wait if one was sent very recently.</summary>
    public string? Issue(DateTimeOffset now, out TimeSpan wait)
    {
        wait = _lastIssued + MinInterval - now;
        if (wait > TimeSpan.Zero) return null;
        wait = TimeSpan.Zero;
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        _hash = Hash(code);
        _expires = now + Lifetime;
        _lastIssued = now;
        _tries = 0;
        return code;
    }

    /// <summary>Lets a send that failed be retried straight away.</summary>
    public void Cancel()
    {
        _hash = null;
        _lastIssued = DateTimeOffset.MinValue;
    }

    /// <summary>The code stops working. Another still can't be asked for straight away.</summary>
    public void Forget() => _hash = null;

    /// <summary>Checks a code. A right code can be used once; too many wrong ones cancel it.</summary>
    /// <param name="second">Another check needed as well, such as an authenticator app's code. A wrong one counts as a try.</param>
    public string? Verify(string? code, DateTimeOffset now, Func<bool>? second = null)
    {
        if (_hash is null || now > _expires) return "That code has expired. Ask for a new one.";
        if (_tries >= MaxTries) return "Too many wrong codes. Ask for a new one.";
        var given = Hash((code ?? "").Trim());
        if (!CryptographicOperations.FixedTimeEquals(given, _hash))
        {
            _tries++;
            return _tries >= MaxTries ? "Too many wrong codes. Ask for a new one." : "That code isn't right.";
        }
        if (second is not null && !second())
        {
            _tries++;
            return _tries >= MaxTries ? "Too many wrong codes. Ask for a new one." : "The code from the authenticator app isn't right. It changes every 30 seconds, so try the one showing now.";
        }
        _hash = null;
        return null;
    }

    private static byte[] Hash(string code) => SHA256.HashData(Encoding.UTF8.GetBytes("focusguard-reset:" + code));
}
