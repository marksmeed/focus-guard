using System.Security.Cryptography;
using System.Text;

namespace FocusGuard.Core;

/// <summary>
/// The sealing used between the PC and a parent's phone (see docs/phone-link.md): P-256 ECDH to agree keys while
/// pairing, then AES-256-GCM. The phone does the same with the browser's Web Crypto.
/// </summary>
public static class PhoneCrypto
{
    private const int NonceSize = 12;
    private const int TagSize = 16;

    public static string Encode(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] Decode(string text)
    {
        var s = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }

    public static string RandomId(int bytes = 16) => Encode(RandomNumberGenerator.GetBytes(bytes));

    public static byte[] Derive(byte[] key, string info, byte[]? salt = null, int length = 32) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, key, length, salt ?? Array.Empty<byte>(), Encoding.UTF8.GetBytes(info));

    public static string PairId(byte[] secret) => Encode(Derive(secret, "focusguard/pair-id/v1", length: 16));

    public static byte[] PairKey(byte[] secret) => Derive(secret, "focusguard/pair/v1");

    /// <summary>The keys for each direction once both public keys are known.</summary>
    public static (byte[] Up, byte[] Down) LinkKeys(ECDiffieHellman own, byte[] otherPublic, byte[] secret, string pcId, string phoneId)
    {
        var shared = SharedSecret(own, otherPublic);
        return (Derive(shared, $"focusguard/up/v1|{pcId}|{phoneId}", secret), Derive(shared, $"focusguard/down/v1|{pcId}|{phoneId}", secret));
    }

    public static byte[] SharedSecret(ECDiffieHellman own, byte[] otherPublic)
    {
        if (otherPublic.Length != 65 || otherPublic[0] != 4) throw new CryptographicException("Not a P-256 public key.");
        using var other = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = otherPublic[1..33], Y = otherPublic[33..65] },
        });
        using var publicKey = other.PublicKey;
        return own.DeriveRawSecretAgreement(publicKey);
    }

    /// <summary>The public half as 65 bytes: 4, X, Y.</summary>
    public static byte[] PublicBytes(ECDiffieHellman key)
    {
        var q = key.ExportParameters(false).Q;
        var result = new byte[65];
        result[0] = 4;
        q.X!.CopyTo(result, 1);
        q.Y!.CopyTo(result, 33);
        return result;
    }

    public static string Seal(byte[] key, string place, byte[] plain)
    {
        var output = new byte[NonceSize + plain.Length + TagSize];
        RandomNumberGenerator.Fill(output.AsSpan(0, NonceSize));
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(output.AsSpan(0, NonceSize), plain, output.AsSpan(NonceSize, plain.Length), output.AsSpan(NonceSize + plain.Length), Encoding.UTF8.GetBytes(place));
        return Encode(output);
    }

    /// <summary>Opens a sealed message. Throws <see cref="CryptographicException"/> if it was changed, or sealed for another place or key.</summary>
    public static byte[] Open(byte[] key, string place, string message)
    {
        byte[] data;
        try { data = Decode(message); }
        catch (FormatException) { throw new CryptographicException("Not a sealed message."); }
        if (data.Length < NonceSize + TagSize) throw new CryptographicException("Not a sealed message.");
        var plain = new byte[data.Length - NonceSize - TagSize];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(data.AsSpan(0, NonceSize), data.AsSpan(NonceSize, plain.Length), data.AsSpan(NonceSize + plain.Length), plain, Encoding.UTF8.GetBytes(place));
        return plain;
    }

    /// <summary>
    /// Encrypts an alert for one browser's push subscription (RFC 8291, aes128gcm), so only that phone can read it.
    /// </summary>
    public static byte[] EncryptPush(byte[] plain, byte[] phonePublic, byte[] phoneAuth)
    {
        using var own = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        return EncryptPush(plain, phonePublic, phoneAuth, own, RandomNumberGenerator.GetBytes(16));
    }

    internal static byte[] EncryptPush(byte[] plain, byte[] phonePublic, byte[] phoneAuth, ECDiffieHellman own, byte[] salt)
    {
        var ownPublic = PublicBytes(own);
        var info = Encoding.ASCII.GetBytes("WebPush: info\0").Concat(phonePublic).Concat(ownPublic).ToArray();
        var ikm = HKDF.DeriveKey(HashAlgorithmName.SHA256, SharedSecret(own, phonePublic), 32, phoneAuth, info);
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 16, salt, Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0"));
        var nonce = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 12, salt, Encoding.ASCII.GetBytes("Content-Encoding: nonce\0"));

        // Header: salt, record size (4096), key length, key. Then one record, whose text ends with the byte 2.
        var padded = plain.Append((byte)2).ToArray();
        var cipher = new byte[padded.Length];
        var tag = new byte[TagSize];
        using (var aes = new AesGcm(key, TagSize)) aes.Encrypt(nonce, padded, cipher, tag);
        return salt.Concat(new byte[] { 0, 0, 16, 0, 65 }).Concat(ownPublic).Concat(cipher).Concat(tag).ToArray();
    }
}
