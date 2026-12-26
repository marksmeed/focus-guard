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

    /// <summary>The feed for PCs whose parent asked for beta versions. Signed the same way. Not there when there is no beta.</summary>
    public const string BetaFeedUrl = "https://focusguard.uk/updates/beta.json";

    /// <summary>What a beta's feed says in "channel", so that one uploaded as the other feed is refused.</summary>
    public const string BetaChannel = "beta";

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
    /// <param name="beta">Whether it came from <see cref="BetaFeedUrl"/>. Each feed only takes its own kind of release.</param>
    public static UpdateManifest ParseManifest(byte[] json, bool beta = false)
    {
        var m = JsonSerializer.Deserialize<UpdateManifest>(json, Store.JsonOptions)
            ?? throw new InvalidDataException("Empty update feed.");
        if (!System.Version.TryParse(m.Version, out _)) throw new InvalidDataException($"Bad version '{m.Version}'.");
        if (!Uri.TryCreate(m.Url, UriKind.Absolute, out var url) || (url.Scheme != Uri.UriSchemeHttps && !LocalTest(url)))
            throw new InvalidDataException("The download must be an https address.");
        if (m.Sha256.Length != 64 || !m.Sha256.All(Uri.IsHexDigit)) throw new InvalidDataException("Bad SHA-256.");
        if (m.Size <= 0) throw new InvalidDataException("Bad size.");
        // The number is checked too: a beta called 0.9.7 would keep a PC from ever getting the real 0.9.7.
        if (m.IsBeta != beta || IsBetaVersion(m.Version) != beta) throw new InvalidDataException(beta ? "This isn't a beta version." : "This is a beta version.");
        return m;
    }

    /// <summary>Only a DEBUG build takes a download from the same PC, for testing.</summary>
    private static bool LocalTest(Uri url) =>
#if DEBUG
        url.IsLoopback;
#else
        false;
#endif

    /// <summary>
    /// What to install, best first: the beta if it is higher than the full version, then the full version. Both only if they
    /// are newer than what is running. So a beta that doesn't work out never keeps a PC from the full version.
    /// </summary>
    /// <param name="skip">A version that already failed here.</param>
    public static List<UpdateManifest> ToTry(UpdateManifest full, UpdateManifest? beta, Version running, Func<UpdateManifest, bool> skip)
    {
        var all = new List<UpdateManifest>();
        if (beta is not null && System.Version.TryParse(full.Version, out var v) && IsNewer(beta.Version, v)) all.Add(beta);
        all.Add(full);
        return all.Where(m => IsNewer(m.Version, running) && !skip(m)).ToList();
    }

    /// <summary>
    /// The versions that didn't install, one a line: the last full version and the last beta. Both are kept, or a PC where
    /// neither installs would forget one each time it tried the other, and download them over and over.
    /// </summary>
    public static string NoteFailed(string? before, string version) =>
        string.Join("\n", Lines(before).Where(v => IsBetaVersion(v) != IsBetaVersion(version)).Append(version));

    public static bool HasFailed(string? noted, string version) => Lines(noted).Contains(version.Trim());

    private static string[] Lines(string? text) =>
        (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// Betas have a fourth number above the last full version (0.9.6.1, 0.9.6.2), and full versions never do. So the next
    /// full version (0.9.7) is higher than every beta before it.
    /// </summary>
    public static bool IsBetaVersion(string? version) => System.Version.TryParse(version, out var v) && v.Revision > 0;

    /// <summary>"0.9.6.1 (beta)", or just the number of a full version.</summary>
    public static string VersionName(string version) => IsBetaVersion(version) ? version + " (beta)" : version;

    /// <summary>What the switch on the About page says under its name.</summary>
    public static string BetaHint(bool on, string? running) =>
        on ? "This PC looks for a new beta every 5 minutes, and gets full versions too."
        : IsBetaVersion(running) ? "This PC keeps this beta until the next full version is out, then moves to that."
        : "Try new versions on this PC before other families get them. They have had less testing, so something may not work.";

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
/// <param name="Channel"><see cref="Updates.BetaChannel"/> for a beta. Missing for a full version.</param>
public sealed record UpdateManifest(string Version, string Url, string Sha256, long Size, string? Notes = null, string? Channel = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsBeta => Channel == Updates.BetaChannel;
}

/// <summary>
/// Says whether the beta feed has something to act on, as it is looked at every few minutes. The same feed is only acted on
/// again after an hour, so a beta that won't download or install doesn't use up the network.
/// </summary>
public sealed class BetaWatch
{
    private static readonly TimeSpan Again = TimeSpan.FromHours(1);
    private byte[] _seen = Array.Empty<byte>();
    private TimeSpan _notBefore;

    /// <param name="clock">Time since any fixed moment.</param>
    public bool IsNews(byte[] feed, TimeSpan clock)
    {
        if (clock < _notBefore && feed.AsSpan().SequenceEqual(_seen)) return false;
        (_seen, _notBefore) = (feed, clock + Again);
        return true;
    }

    /// <summary>This feed was checked and holds nothing newer than what is running.</summary>
    public void Settle(byte[] feed) => (_seen, _notBefore) = (feed, TimeSpan.MaxValue);
}
