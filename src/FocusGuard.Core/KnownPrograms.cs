using System.Text.Json;
using System.Text.Json.Serialization;

namespace FocusGuard.Core;

/// <summary>A maker of parts for PCs, and which of its programs the PC needs.</summary>
public sealed record KnownMaker
{
    /// <summary>Below either Program Files folder, ending in a backslash.</summary>
    [JsonPropertyName("folder")] public string Folder { get; init; } = "";
    /// <summary>The whole name of the company that signed the program is one of these.</summary>
    [JsonPropertyName("companies")] public List<string> Companies { get; init; } = new();
    /// <summary>The program's details must contain one of these. Null only for makers of nothing but parts for PCs.</summary>
    [JsonPropertyName("details")] public List<string>? Details { get; init; }
    /// <summary>A hardware maker, whose installers put parts of its drivers in the Windows folder.</summary>
    [JsonPropertyName("driver")] public bool Driver { get; init; }
}

/// <summary>A Store package that is part of Windows or a driver.</summary>
public sealed record KnownPackage
{
    /// <summary>A name ending in "." stands for every package that starts with it.</summary>
    [JsonPropertyName("name")] public string Name { get; init; } = "";
    [JsonPropertyName("publisherId")] public string PublisherId { get; init; } = "";
    /// <summary>An app people open themselves, so it is on the apps list, where a parent can move it.</summary>
    [JsonPropertyName("show")] public bool Show { get; init; }
}

/// <summary>
/// Programs that <see cref="RunningScan"/> never leaves open by itself, because they run other programs or show other
/// screens, so a parent has to choose.
/// </summary>
public sealed record AskFirst
{
    /// <summary>Whole file names, without the ending and any version number after them.</summary>
    [JsonPropertyName("names")] public List<string> Names { get; init; } = new();
    /// <summary>Anywhere in the program's path, name or details.</summary>
    [JsonPropertyName("words")] public List<string> Words { get; init; } = new();
}

/// <summary>
/// The names used by <see cref="PcHelpers"/> and <see cref="SecuritySoftware"/>, from known-programs.json. A copy ships
/// inside FocusGuard; newer ones come signed from focusguard.uk, so a missing name doesn't need a new version.
/// The file only holds names. What a program must show to count, and what never counts, stays in those two classes.
/// </summary>
public sealed record KnownPrograms
{
    public const string FileKind = "known-programs";
    public const int MaxBytes = 256 * 1024;

    /// <summary>What the file is for, inside the signed part, so another signed file can't be used in its place.</summary>
    [JsonPropertyName("kind")] public string Kind { get; init; } = "";
    [JsonPropertyName("version")] public int Version { get; init; }
    [JsonPropertyName("makers")] public List<KnownMaker> Makers { get; init; } = new();
    [JsonPropertyName("packages")] public List<KnownPackage> Packages { get; init; } = new();
    /// <summary>
    /// Apps people open themselves that may stay open, such as Microsoft Access. They aren't parts the PC needs: they are on
    /// the apps list, where a parent can move them. Added in version 6, so an older list has none.
    /// </summary>
    [JsonPropertyName("apps")] public List<KnownMaker> Apps { get; init; } = new();
    /// <summary>Whole names of companies that make antivirus.</summary>
    [JsonPropertyName("security")] public List<string> Security { get; init; } = new();

    /// <summary>Added in version 2, so an older list has none.</summary>
    [JsonPropertyName("askFirst")] public AskFirst AskFirst { get; init; } = new();

    /// <summary>What programs do, for parents (see <see cref="ProgramGuide"/>). Added in version 4, so an older list has none.</summary>
    [JsonPropertyName("guide")] public List<GuideEntry> Guide { get; init; } = new();

    /// <summary>Whether a program was signed by a company this list says something about.</summary>
    public bool KnowsCompany(string publisher) =>
        Guide.SelectMany(e => e.Companies).Concat(Makers.Concat(Apps).SelectMany(m => m.Companies)).Any(c => Signers.IsBy(publisher, c));

    private static readonly Lazy<KnownPrograms> LazyBuiltIn = new(LoadBuiltIn);
    private static volatile KnownPrograms? _current;

    /// <summary>The list that ships inside FocusGuard.</summary>
    public static KnownPrograms BuiltIn => LazyBuiltIn.Value;

    /// <summary>The list in use.</summary>
    public static KnownPrograms Current => _current ?? BuiltIn;

    /// <summary>
    /// Starts using a downloaded list when it is newer than the built-in one and no older than <paramref name="lastUsed"/>,
    /// the newest version this PC has used. Otherwise the built-in list is used. Returns the version now in use.
    /// </summary>
    public static int Use(KnownPrograms? downloaded, int lastUsed)
    {
        var chosen = Choose(downloaded, lastUsed);
        _current = chosen;
        return chosen.Version;
    }

    internal static KnownPrograms Choose(KnownPrograms? downloaded, int lastUsed)
    {
        if (downloaded is null || downloaded.Version <= BuiltIn.Version || downloaded.Version < lastUsed) return BuiltIn;
        // A mistake in a downloaded list must not make FocusGuard close antivirus it knew about.
        // Nor may it leave open what the built-in list says a parent chooses.
        return downloaded with
        {
            Security = downloaded.Security.Union(BuiltIn.Security, StringComparer.OrdinalIgnoreCase).ToList(),
            AskFirst = new AskFirst
            {
                Names = downloaded.AskFirst.Names.Union(BuiltIn.AskFirst.Names, StringComparer.OrdinalIgnoreCase).ToList(),
                Words = downloaded.AskFirst.Words.Union(BuiltIn.AskFirst.Words, StringComparer.OrdinalIgnoreCase).ToList(),
            },
        };
    }

    private static KnownPrograms LoadBuiltIn()
    {
        using var stream = typeof(KnownPrograms).Assembly.GetManifestResourceStream("FocusGuard.Core.known-programs.json")
            ?? throw new InvalidOperationException("The built-in list of known programs is missing.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return Parse(copy.ToArray());
    }

    /// <summary>
    /// Reads a list whose signature has already been checked. One bad entry refuses the whole file, because an entry that is
    /// too wide would keep programs open that should close.
    /// </summary>
    public static KnownPrograms Parse(byte[] json)
    {
        if (json.Length > MaxBytes) throw new InvalidDataException("The list of known programs is too big.");
        var list = JsonSerializer.Deserialize<KnownPrograms>(json) ?? throw new InvalidDataException("Empty list of known programs.");
        if (list.Kind != FileKind) throw new InvalidDataException($"Not a list of known programs: '{list.Kind}'.");
        if (list.Version < 1) throw new InvalidDataException("Bad version.");
        if (list.Makers is null || list.Packages is null || list.Apps is null || list.Security is null || list.Guide is null || list.AskFirst is not { Names: not null, Words: not null }) throw new InvalidDataException("A part of the list is missing.");
        foreach (var maker in list.Makers) Require(IsSound(maker), maker?.Folder);
        foreach (var app in list.Apps) Require(IsSound(app) && app.Details is not null, app?.Folder);
        foreach (var package in list.Packages) Require(IsSound(package), package?.Name);
        foreach (var company in list.Security) Require(IsCompany(company) && !MakesEverything(company), company);
        foreach (var entry in list.AskFirst.Names.Concat(list.AskFirst.Words)) Require(!string.IsNullOrWhiteSpace(entry) && entry == entry.Trim(), entry);
        foreach (var entry in list.Guide) Require(entry is not null && entry.IsSound(), entry?.Name ?? entry?.What);
        return list;
    }

    private static void Require(bool ok, string? entry)
    {
        if (!ok) throw new InvalidDataException($"Bad entry in the list of known programs: '{entry}'.");
    }

    private static bool IsSound(KnownMaker? maker) =>
        maker is { Folder: not null, Companies: { Count: > 0 } } && IsFolder(maker.Folder) && maker.Companies.All(IsCompany) &&
        (maker.Details is null ? !maker.Companies.Any(MakesEverything)
                               : maker.Details.Count > 0 && maker.Details.All(d => d is not null && d.Trim().Length >= 4));

    /// <summary>
    /// A folder of one maker's own, below Program Files. Not a folder that many makers share, and nothing that leads out of it.
    /// </summary>
    private static bool IsFolder(string folder)
    {
        if (folder.Length < 3 || folder[^1] != '\\' || folder.IndexOfAny(new[] { '/', ':', '*', '?', '%', '"', '<', '>', '|' }) >= 0) return false;
        var parts = folder[..^1].Split('\\');
        if (parts.Any(p => p.Length < 2 || p != p.Trim() || p[^1] == '.')) return false;
        if (Is(parts[0], "WindowsApps") || Is(parts[0], "ModifiableWindowsApps")) return false; // Store packages have their own list
        var shared = Is(parts[0], "Common Files") || Is(parts[0], "Microsoft") || Is(parts[0], "Google");
        return !shared || parts.Length > 1;
    }

    private static bool IsSound(KnownPackage? package)
    {
        if (package is not { Name: not null, PublisherId: not null }) return false;
        if (package.PublisherId.Length != 13 || !package.PublisherId.All(char.IsAsciiLetterOrDigit)) return false;
        if (package.Name.Length < 8 || !package.Name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-')) return false;
        // "Microsoft." would take in Microsoft's games.
        return package.Name[^1] != '.' || package.Name.Length >= 17;
    }

    private static bool IsCompany(string? name) => name is not null && name.Count(char.IsLetterOrDigit) >= 5;

    /// <summary>Companies whose name alone says nothing about what a program is.</summary>
    private static bool MakesEverything(string company) =>
        new[] { "Microsoft Corporation", "Microsoft Windows", "Google LLC", "Google Inc" }.Any(c => Signers.SameCompany(c, company));

    private static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
