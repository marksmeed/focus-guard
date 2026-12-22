using System.Security.Cryptography;
using System.Text;

namespace FocusGuard.Core;

/// <summary>
/// Recognises FocusGuard's own Setup, so blocking doesn't close it. tools/make-release.sh adds this to the end of the
/// file: the signature, its length (2 bytes, low byte first) and <see cref="Mark"/>. What is signed is
/// "focusguard-setup:" and the SHA-256 of everything before it, with the same key as updates.
/// Setup asks for the parent PIN itself.
/// </summary>
public static class SetupSignature
{
    public const long MaxBytes = 400L * 1024 * 1024;
    private const string Purpose = "focusguard-setup:";
    private static readonly byte[] Mark = Encoding.ASCII.GetBytes("FGSETUP1");

    /// <summary>True for a name Setup can have, such as "FocusGuard-Setup-0.7.2 (1).exe". Only these files are read.</summary>
    public static bool MayBeSetup(string path) =>
        path.Replace('/', '\\').Split('\\').Last() is var file &&
        file.StartsWith("FocusGuard-Setup", StringComparison.OrdinalIgnoreCase) && file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    public static bool IsSetup(Stream file, string publicKey = Updates.PublicKey)
    {
        var tail = Mark.Length + 2;
        if (file.Length <= tail || file.Length > MaxBytes) return false;
        var end = new byte[tail];
        file.Position = file.Length - tail;
        file.ReadExactly(end);
        if (!end.AsSpan(2).SequenceEqual(Mark)) return false;
        var size = end[0] | end[1] << 8;
        var program = file.Length - tail - size;
        if (size is < 8 or > 200 || program <= 0) return false;
        var signature = new byte[size];
        file.Position = program;
        file.ReadExactly(signature);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1024 * 1024];
        file.Position = 0;
        for (var left = program; left > 0;)
        {
            var read = file.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
            if (read == 0) return false;
            hash.AppendData(buffer, 0, read);
            left -= read;
        }
        var signed = Encoding.ASCII.GetBytes(Purpose + Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
        return Updates.VerifySignature(signed, signature, publicKey);
    }
}
