using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace FocusGuard.Core;

/// <summary>
/// Codes from an authenticator app such as Google Authenticator (RFC 6238: SHA-1, 6 digits, a new one every 30 seconds),
/// as a second step for Forgot PIN. The secret stays in this PC's settings and the parent's app; nothing goes online.
/// </summary>
public static class Authenticator
{
    private const int Step = 30;
    private const string Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>A new secret, as the letters that apps also let people type.</summary>
    public static string NewSecret() => ToLetters(RandomNumberGenerator.GetBytes(20));

    /// <summary>The text for the QR code.</summary>
    public static string Link(string secret, string pcName) =>
        $"otpauth://totp/{Uri.EscapeDataString("FocusCollie")}:{Uri.EscapeDataString(pcName)}?secret={secret}&issuer=FocusCollie";

    /// <summary>Whether it is the code showing now, or the one just before or after in case the clocks differ a little.</summary>
    public static bool IsRight(string? secret, string? code, DateTimeOffset now)
    {
        code = new string((code ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (string.IsNullOrEmpty(secret) || code.Length != 6) return false;
        var step = now.ToUnixTimeSeconds() / Step;
        var right = false;
        for (var i = -1; i <= 1; i++)
            right |= CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(CodeAt(secret, step + i)), Encoding.UTF8.GetBytes(code));
        return right;
    }

    public static string Code(string secret, DateTimeOffset now) => CodeAt(secret, now.ToUnixTimeSeconds() / Step);

    private static string CodeAt(string secret, long step)
    {
        Span<byte> message = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(message, step);
        var hash = HMACSHA1.HashData(FromLetters(secret), message);
        var number = BinaryPrimitives.ReadUInt32BigEndian(hash.AsSpan(hash[^1] & 0xf)) & 0x7fffffff;
        return (number % 1_000_000).ToString("D6");
    }

    private static string ToLetters(byte[] bytes)
    {
        var text = new StringBuilder();
        int bits = 0, value = 0;
        foreach (var b in bytes)
        {
            value = (value << 8 | b) & 0xffff;
            for (bits += 8; bits >= 5; bits -= 5) text.Append(Letters[value >> (bits - 5) & 31]);
        }
        if (bits > 0) text.Append(Letters[value << (5 - bits) & 31]);
        return text.ToString();
    }

    private static byte[] FromLetters(string text)
    {
        var bytes = new List<byte>();
        int bits = 0, value = 0;
        foreach (var c in text)
        {
            value = (value << 5 | Letters.IndexOf(c)) & 0xffff;
            if ((bits += 5) < 8) continue;
            bits -= 8;
            bytes.Add((byte)(value >> bits));
        }
        return bytes.ToArray();
    }
}
