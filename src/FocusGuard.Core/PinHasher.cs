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
    private readonly int _maxFailures;
    private readonly TimeSpan _lockout;
    private int _failures;
    private DateTimeOffset _lockedUntil = DateTimeOffset.MinValue;

    public PinAttemptLimiter(int maxFailures = 5, TimeSpan? lockout = null)
    {
        _maxFailures = maxFailures;
        _lockout = lockout ?? TimeSpan.FromMinutes(5);
    }

    public bool IsLockedOut(DateTimeOffset now, out DateTimeOffset until)
    {
        until = _lockedUntil;
        return now < _lockedUntil;
    }

    public void RecordResult(bool success, DateTimeOffset now)
    {
        if (success)
        {
            _failures = 0;
            return;
        }
        if (++_failures >= _maxFailures)
        {
            _failures = 0;
            _lockedUntil = now + _lockout;
        }
    }
}
