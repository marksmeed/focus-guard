using System.Text.Json;
using System.Text.Json.Serialization;

namespace FocusGuard.Core;

/// <summary>
/// The websites schools set homework on, from school-sites.json: the ready-made group "School and homework". Allowed unless
/// a parent changes that. A copy ships inside FocusGuard; newer ones come signed from focusguard.uk, so a missing site doesn't
/// need a new version.
/// </summary>
public sealed record SchoolSites
{
    public const string FileKind = "school-sites";
    public const int MaxBytes = 64 * 1024;
    /// <summary>The browsers' own lists hold 1,000 entries, and a parent's own rules go in them as well.</summary>
    internal const int MaxSites = 300;

    [JsonPropertyName("kind")] public string Kind { get; init; } = "";
    [JsonPropertyName("version")] public int Version { get; init; }
    [JsonPropertyName("sites")] public List<string> Sites { get; init; } = new();
    /// <summary>
    /// Addresses that signing in to a school site goes through, such as "are you a person?" checks. They have nothing of their
    /// own to look at, so they stay allowed even when the rest of the site they are part of isn't.
    /// </summary>
    [JsonPropertyName("signIn")] public List<string> SignIn { get; init; } = new();

    private static readonly Lazy<SchoolSites> LazyBuiltIn = new(LoadBuiltIn);
    private static volatile SchoolSites? _current;

    public static SchoolSites BuiltIn => LazyBuiltIn.Value;

    /// <summary>The list in use.</summary>
    public static SchoolSites Current => _current ?? BuiltIn;

    /// <summary>Starts using a downloaded list if it is newer than the built-in one.</summary>
    public static void Use(SchoolSites? downloaded) => _current = downloaded is not null && downloaded.Version > BuiltIn.Version ? downloaded : null;

    /// <summary>The entry that covers this host, e.g. "maths.org" for "nrich.maths.org", or null.</summary>
    public string? EntryFor(string host) => SiteLists.Endings(host).FirstOrDefault(Sites.Contains);

    public bool IsSignIn(string host) => SiteLists.Endings(host).Any(SignIn.Contains);

    private static SchoolSites LoadBuiltIn()
    {
        using var stream = typeof(SchoolSites).Assembly.GetManifestResourceStream("FocusGuard.Core.school-sites.json")
            ?? throw new InvalidOperationException("The built-in list of school sites is missing.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return Parse(copy.ToArray());
    }

    /// <summary>Reads a list whose signature has already been checked. One bad entry refuses the whole file.</summary>
    public static SchoolSites Parse(byte[] json)
    {
        if (json.Length > MaxBytes) throw new InvalidDataException("The list of school sites is too big.");
        var list = JsonSerializer.Deserialize<SchoolSites>(json) ?? throw new InvalidDataException("Empty list of school sites.");
        if (list.Kind != FileKind) throw new InvalidDataException($"Not a list of school sites: '{list.Kind}'.");
        if (list.Version < 1) throw new InvalidDataException("Bad version.");
        if (list.Sites is null || list.SignIn is null || list.Sites.Count is 0 or > MaxSites || list.SignIn.Count > 20) throw new InvalidDataException("Too few or too many school sites.");
        // Whole names only: an ending such as "co.uk" would open far too much.
        if (list.Sites.Concat(list.SignIn).FirstOrDefault(s => s is null || SiteNames.FromAddress(s) != s) is { } bad) throw new InvalidDataException($"Not a website: '{bad}'.");
        return list;
    }
}
