using System.Security.Cryptography;

namespace FocusGuard.Core;

public sealed record PinHash(string Salt, string Hash, int Iterations);

/// <summary>Hashes the parent PIN with PBKDF2 so the config file never holds it in plain text.</summary>
public static class PinHasher
{
    private const int DefaultIterations = 200_000;
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    public static PinHash Create(string pin)
    {
        ValidatePin(pin);
        return Hash(pin);
    }

    internal static PinHash Hash(string pin)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(pin, salt, DefaultIterations, HashAlgorithmName.SHA256, HashBytes);
        return new PinHash(Convert.ToBase64String(salt), Convert.ToBase64String(hash), DefaultIterations);
    }

    public static bool Verify(string pin, PinHash? stored)
    {
        if (stored is null || string.IsNullOrEmpty(pin)) return false;
        var salt = Convert.FromBase64String(stored.Salt);
        var expected = Convert.FromBase64String(stored.Hash);
        var actual = Rfc2898DeriveBytes.Pbkdf2(pin, salt, stored.Iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    public static void ValidatePin(string pin)
    {
        if (pin.Length < 4 || pin.Length > 12 || !pin.All(char.IsAsciiDigit))
            throw new ArgumentException("The PIN must be 4 to 12 digits.");
    }
}

/// <summary>Locks out PIN entry after repeated wrong guesses.</summary>
public sealed class PinAttemptLimiter
{
    private readonly object _gate = new();
    private readonly int _maxFailures;
    private readonly TimeSpan _lockout;
    // Capped at an hour: anyone at the PC can type wrong PINs, and a longer lockout would shut the parent out too.
    private readonly TimeSpan _maxLockout;
    private PinAttempts _now;

    public PinAttemptLimiter(int maxFailures = 5, TimeSpan? lockout = null, PinAttempts? saved = null, TimeSpan? maxLockout = null)
    {
        _maxFailures = maxFailures;
        _lockout = lockout ?? TimeSpan.FromMinutes(5);
        _maxLockout = maxLockout ?? TimeSpan.FromHours(1);
        _now = saved ?? new PinAttempts();
    }

    /// <summary>Called after each change, with the counts to save, so a restart doesn't reset them.</summary>
    public Action<PinAttempts>? Changed { get; set; }

    public PinAttempts Current { get { lock (_gate) return _now; } }

    public bool IsLockedOut(DateTimeOffset now, out DateTimeOffset until)
    {
        lock (_gate)
        {
            until = _now.LockedUntil ?? DateTimeOffset.MinValue;
            return now < until;
        }
    }

    /// <summary>
    /// Checks a PIN guess and counts it as one locked step, so guesses made at the same time can't slip past the
    /// limit. Returns null if <paramref name="verify"/> said yes, otherwise when the next guess is allowed (now if
    /// not locked out).
    /// </summary>
    public (bool Ok, DateTimeOffset? LockedUntil) Check(Func<bool> verify, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_now.LockedUntil is { } locked && now < locked) return (false, locked);
            var ok = verify();
            RecordLocked(ok, now);
            return (ok, _now.LockedUntil is { } l && now < l ? l : null);
        }
    }

    public void RecordResult(bool success, DateTimeOffset now)
    {
        lock (_gate) RecordLocked(success, now);
    }

    private void RecordLocked(bool success, DateTimeOffset now)
    {
        var before = _now;
        if (success)
        {
            _now = new PinAttempts();
        }
        else if (_now.Failures + 1 >= _maxFailures)
        {
            // Each lockout in a row is twice as long as the last: 5 minutes, 10, 20, 40, then an hour.
            var length = TimeSpan.FromTicks(Math.Min(_maxLockout.Ticks, _lockout.Ticks << Math.Min(_now.Lockouts, 16)));
            _now = new PinAttempts { Failures = 0, Lockouts = _now.Lockouts + 1, LockedUntil = now + length };
        }
        else
        {
            _now = _now with { Failures = _now.Failures + 1 };
        }
        if (_now != before) Changed?.Invoke(_now);
    }
}

/// <summary>Wrong PIN guesses so far, kept in the state file so restarting the service doesn't reset them.</summary>
public sealed record PinAttempts
{
    public int Failures { get; init; }
    /// <summary>Lockouts in a row since the last right PIN; each one lasts longer.</summary>
    public int Lockouts { get; init; }
    public DateTimeOffset? LockedUntil { get; init; }
}
