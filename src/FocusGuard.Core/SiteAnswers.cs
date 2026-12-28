using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FocusGuard.Core;

/// <summary>
/// What kind of website each looked-up name is, by a code made from the name. The file never holds a name. It is signed with
/// the same key as <see cref="ProgramAnswers"/>, and an answer can only ever close a website or ask a parent about it.
/// </summary>
public sealed record SiteAnswers
{
    public const string FileKind = "site-answers";
    public const string Url = "https://focusguard.uk/api/site-answers.php";
    public const int MaxBytes = 2 * 1024 * 1024;

    [JsonPropertyName("kind")] public string Kind { get; init; } = "";
    [JsonPropertyName("version")] public long Version { get; init; }
    [JsonPropertyName("sites")] public Dictionary<string, string> Sites { get; init; } = new();

    /// <summary>The same as siteCode in server/api/site-lookups.php.</summary>
    public static string CodeOf(string site) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("focusguard-site|" + site))).ToLowerInvariant()[..16];

    public string? For(string site) => Sites.TryGetValue(CodeOf(site), out var kind) && SiteKinds.IsKnown(kind) ? kind : null;

    private sealed record Signed([property: JsonPropertyName("data")] byte[]? Data, [property: JsonPropertyName("signature")] byte[]? Signature);

    /// <summary>Null when it isn't signed with the right key or isn't a file of answers about websites.</summary>
    public static SiteAnswers? Read(byte[] file, string publicKey = ProgramAnswers.PublicKey)
    {
        try
        {
            if (file.Length > MaxBytes || JsonSerializer.Deserialize<Signed>(file) is not { Data: { } data, Signature: { } signature }) return null;
            if (!Updates.VerifySignature(data, signature, publicKey)) return null;
            return JsonSerializer.Deserialize<SiteAnswers>(data) is { Kind: FileKind, Version: > 0, Sites: not null } read ? read : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>The kinds of website an answer can give: the ready-made groups' ids, and some that are most likely fine.</summary>
public static class SiteKinds
{
    public const string Unclear = "unclear";

    private static readonly Dictionary<string, string> LooksLike = new()
    {
        ["games"] = "It looks like a games website.", ["streaming"] = "It looks like a website for video or music.", ["social"] = "It looks like a social website.",
        ["learning"] = "It looks like a website for learning.", ["reference"] = "It looks like a website for looking things up.", ["news"] = "It looks like a news website.",
        ["shopping"] = "It looks like a shop.", ["sport"] = "It looks like a website about sport.", ["hobby"] = "It looks like a website about a hobby.",
        ["music"] = "It looks like a website about music.", ["health"] = "It looks like a website about health.", ["business"] = "It looks like a company’s website.",
        ["community"] = "It looks like the website of a club, charity or place.",
    };

    /// <summary>The group for a kind that is one, or null.</summary>
    public static SiteListGroup? GroupOf(string? kind) => SiteListGroups.Find(kind) is { Sources.Length: > 0 } group ? group : null;

    public static bool IsKnown(string? kind) => kind == Unclear || GroupOf(kind) is not null || (kind is not null && LooksLike.ContainsKey(kind));

    /// <summary>A parent can be asked whether to allow it.</summary>
    public static bool CanAsk(string? kind) => kind is not null && LooksLike.ContainsKey(kind);

    /// <summary>One line for a parent who is deciding about it, or null when there is nothing to say.</summary>
    public static string? About(string? kind) => kind is null ? null
        : kind == Unclear ? "FocusCollie couldn’t tell what this website is, so have a look before you allow it." : LooksLike.GetValueOrDefault(kind);
}
