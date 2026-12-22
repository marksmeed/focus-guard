using System.Security.Cryptography;

namespace FocusGuard.Core;

/// <summary>
/// The certificate authorities whose signatures on programs count. This is Microsoft's public list of the ones Windows
/// trusts for signing programs, kept in code-signing-roots.txt (tools/code-signing-roots.ps1 writes it).
/// </summary>
public static class SigningRoots
{
    private static HashSet<string>? _known;

    private static HashSet<string> Known => _known ??= Load();

    /// <param name="certificate">The certificate at the top of a signature's chain, as it is in the file (DER).</param>
    public static bool IsKnown(byte[] certificate) => Known.Contains(Convert.ToHexString(SHA256.HashData(certificate)));

    internal static int Count => Known.Count;

    private static HashSet<string> Load()
    {
        using var stream = typeof(SigningRoots).Assembly.GetManifestResourceStream("FocusGuard.Core.code-signing-roots.txt")
            ?? throw new InvalidOperationException("The list of certificate authorities is missing.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>One per line: the SHA-256 fingerprint, a space, and the name. Lines starting with # are notes.</summary>
    internal static HashSet<string> Parse(string text) => text.Split('\n')
        .Select(line => line.Trim()).Where(line => line.Length > 0 && line[0] != '#')
        .Select(line => line.Split(' ')[0].ToUpperInvariant())
        .Where(print => print.Length == 64 && print.All(char.IsAsciiHexDigitUpper)).ToHashSet(StringComparer.Ordinal);
}
