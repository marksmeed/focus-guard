using System.Security.Cryptography;
using System.Text.Json;

namespace FocusGuard.Core;

/// <summary>
/// The update feed on the parent's own hosting: latest.json describes the newest release, and latest.json.sig is
/// an ECDSA P-256 signature of those exact bytes. The PC only installs a release whose feed is signed with the
/// private key that matches <see cref="PublicKey"/>, and whose zip matches the SHA-256 in the feed.
/// </summary>
public static class Updates
{
    public const string FeedUrl = "https://focusguard.uk/updates/latest.json";
    public const string SignatureUrl = FeedUrl + ".sig";

    /// <summary>The signed list used to sort new apps into groups (see <see cref="AppCategories"/>).</summary>
    public const string CategoriesUrl = "https://focusguard.uk/updates/app-categories.json";

    /// <summary>The signed list of programs the PC needs and antivirus makers (see <see cref="KnownPrograms"/>).</summary>
    public const string KnownProgramsUrl = "https://focusguard.uk/updates/known-programs.json";

    /// <summary>The signed list of websites schools use (see <see cref="SchoolSites"/>).</summary>
    public const string SchoolSitesUrl = "https://focusguard.uk/updates/school-sites.json";

    /// <summary>The signed list of websites schools set homework on (see <see cref="HomeworkProviders"/>).</summary>
    public const string HomeworkProvidersUrl = "https://focusguard.uk/updates/homework-providers.json";

    /// <summary>The signed list of AI helpers (see <see cref="AiSites"/>).</summary>
    public const string AiSitesUrl = "https://focusguard.uk/updates/ai-sites.json";

    /// <summary>SubjectPublicKeyInfo (DER, base64) of the release signing key.</summary>
    public const string PublicKey =
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAECl5C8ndJsacbG0TXyyLCmXb4TZIjIQiUq+xPhdzKjfgWvtoAJMPodEphblk3J72XnmBf6NK42yKYdPZ59m9kzQ==";

    /// <summary>True if <paramref name="signature"/> (DER, as openssl writes it) is a valid signature of <paramref name="data"/>.</summary>
    public static bool VerifySignature(byte[] data, byte[] signature, string publicKey = PublicKey)
    {
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            return ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <summary>Reads a feed that has already passed <see cref="VerifySignature"/>. Throws if it is malformed or unsafe.</summary>
    public static UpdateManifest ParseManifest(byte[] json)
    {
        var m = JsonSerializer.Deserialize<UpdateManifest>(json, Store.JsonOptions)
            ?? throw new InvalidDataException("Empty update feed.");
        if (!System.Version.TryParse(m.Version, out _)) throw new InvalidDataException($"Bad version '{m.Version}'.");
        if (!Uri.TryCreate(m.Url, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException("The download must be an https address.");
        if (m.Sha256.Length != 64 || !m.Sha256.All(Uri.IsHexDigit)) throw new InvalidDataException("Bad SHA-256.");
        if (m.Size <= 0) throw new InvalidDataException("Bad size.");
        return m;
    }

    /// <summary>True if <paramref name="candidate"/> is a higher version than <paramref name="current"/>.</summary>
    public static bool IsNewer(string candidate, Version current) =>
        System.Version.TryParse(candidate, out var c) && Normalize(c) > Normalize(current);

    public static Version Normalize(Version v) =>
        new(Math.Max(v.Major, 0), Math.Max(v.Minor, 0), Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    public static string Sha256Hex(Stream stream) => Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
}

/// <param name="Version">e.g. "0.3.0"</param>
/// <param name="Url">https address of the release zip (the same zip as a manual install).</param>
/// <param name="Sha256">Lower-case hex SHA-256 of the zip.</param>
/// <param name="Size">Size of the zip in bytes.</param>
/// <param name="Notes">A short line about what changed, shown in the Parent panel.</param>
public sealed record UpdateManifest(string Version, string Url, string Sha256, long Size, string? Notes = null);
