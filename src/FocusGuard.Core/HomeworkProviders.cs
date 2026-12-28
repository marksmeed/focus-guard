using System.Text.Json;
using System.Text.Json.Serialization;

namespace FocusGuard.Core;

/// <summary>Where a "read" provider's page keeps the homework, as plain CSS selectors. Never code.</summary>
public sealed record HomeworkReading
{
    /// <summary>A tab to choose first. The tray only ever clicks something the page itself says is a tab.</summary>
    [JsonPropertyName("tab")] public string? Tab { get; init; }
    /// <summary>On the page once the homework has loaded, also when there is none.</summary>
    [JsonPropertyName("ready")] public string Ready { get; init; } = "";
    [JsonPropertyName("rows")] public string Rows { get; init; } = "";
    // These are looked for inside each row.
    [JsonPropertyName("subject")] public string Subject { get; init; } = "";
    [JsonPropertyName("title")] public string Title { get; init; } = "";
    [JsonPropertyName("due")] public string Due { get; init; } = "";
    [JsonPropertyName("dueFormat")] public string DueFormat { get; init; } = "";
    /// <summary>There when the homework is marked as done.</summary>
    [JsonPropertyName("done")] public string? Done { get; init; }
    /// <summary>What has the page's own number for the homework, and in which attribute.</summary>
    [JsonPropertyName("key")] public string Key { get; init; } = "";
    [JsonPropertyName("keyAttribute")] public string KeyAttribute { get; init; } = "";
    /// <summary>For a website that has the child's lessons too.</summary>
    [JsonPropertyName("lessons")] public LessonsReading? Lessons { get; init; }
}

/// <summary>A website that schools set homework on.</summary>
public sealed record HomeworkProvider
{
    public const string Read = "read", Reminder = "reminder", Link = "link";

    [JsonPropertyName("id")] public string Id { get; init; } = "";
    [JsonPropertyName("name")] public string Name { get; init; } = "";
    /// <summary>"read": FocusGuard reads the list. "reminder": a parent chooses a day, and nothing is read. "link": only a button that opens it.</summary>
    [JsonPropertyName("kind")] public string Kind { get; init; } = "";
    /// <summary>For a reminder: what the homework is in.</summary>
    [JsonPropertyName("subject")] public string? Subject { get; init; }
    /// <summary>The page with the homework.</summary>
    [JsonPropertyName("start")] public string Start { get; init; } = "";
    /// <summary>The provider's own addresses, each written out in full.</summary>
    [JsonPropertyName("addresses")] public List<string> Addresses { get; init; } = new();
    /// <summary>Where else signing in goes. Only addresses in <see cref="HomeworkProviders.SignInAddresses"/> count.</summary>
    [JsonPropertyName("signIn")] public List<string> SignIn { get; init; } = new();
    /// <summary>The part of the provider's own site that asks to sign in.</summary>
    [JsonPropertyName("signInPath")] public string? SignInPath { get; init; }
    /// <summary>
    /// The button there that goes on to Microsoft, which may still remember the child. The tray presses it when the website
    /// has ended a sign-in, and only a button that sends nothing the child would type.
    /// </summary>
    [JsonPropertyName("signInAgain")] public string? SignInAgain { get; init; }
    [JsonPropertyName("read")] public HomeworkReading? Reading { get; init; }

    [JsonIgnore] public bool IsRead => Kind == Read;
    [JsonIgnore] public bool IsReminder => Kind == Reminder;
    [JsonIgnore] public bool IsLink => Kind == Link;

    /// <summary>Every address its window may open, sorted. A parent agrees to these when adding the provider.</summary>
    public List<string> AllAddresses() => Addresses.Concat(SignIn).Distinct().Order(StringComparer.Ordinal).ToList();

    /// <summary>Whether its window may open a page. Anything else is refused.</summary>
    public bool MayOpen(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0
        && AllAddresses().Contains(uri.IdnHost.ToLowerInvariant());

    /// <summary>The provider's own site is asking to sign in.</summary>
    public bool AsksToSignIn(string? address) =>
        SignInPath is not null && MayOpen(address) && new Uri(address!) is var uri && Addresses.Contains(uri.IdnHost.ToLowerInvariant()) && uri.AbsolutePath.StartsWith(SignInPath, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a cookie for this domain is one of the provider's own, and not Microsoft's.</summary>
    public bool OwnsCookie(string? domain) =>
        domain?.TrimStart('.').ToLowerInvariant() is { Length: > 0 } site && Addresses.Any(a => a == site || a.EndsWith("." + site, StringComparison.Ordinal));

    /// <summary>The provider's own page is showing, so the child is signed in.</summary>
    public bool IsSignedIn(string? address) =>
        MayOpen(address) && new Uri(address!) is var uri && Addresses.Contains(uri.IdnHost.ToLowerInvariant())
        && uri.AbsolutePath.StartsWith(new Uri(Start).AbsolutePath, StringComparison.OrdinalIgnoreCase)
        && (SignInPath is null || !uri.AbsolutePath.StartsWith(SignInPath, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// The homework websites FocusGuard knows, from homework-providers.json. A copy ships inside FocusGuard; newer ones come signed
/// from focusguard.uk. The file only describes websites: what may be done with them is decided here and in the tray.
/// </summary>
public sealed record HomeworkProviders
{
    public const string FileKind = "homework-providers";
    public const int MaxBytes = 64 * 1024;
    private const int Most = 50, MaxText = 400;

    /// <summary>Microsoft's sign-in pages: the only ones outside a provider's own site that a list can ask for.</summary>
    public static readonly HashSet<string> SignInAddresses = new(StringComparer.Ordinal)
    {
        "login.microsoftonline.com", "login.microsoft.com", "device.login.microsoftonline.com", "autologon.microsoftazuread-sso.com", "login.live.com",
        "mysignins.microsoft.com", // Where a school's pupils are asked to set up a second step, or skip it.
    };

    /// <summary>Sites with everything on them. No list can make one of these a homework website.</summary>
    private static readonly string[] General =
    {
        "google.com", "google.co.uk", "bing.com", "yahoo.com", "duckduckgo.com", "ecosia.org", "brave.com", "startpage.com", "msn.com", "wikipedia.org",
        "youtube.com", "youtu.be", "vimeo.com", "dailymotion.com", "twitch.tv", "netflix.com", "tiktok.com", "instagram.com", "facebook.com", "snapchat.com",
        "x.com", "twitter.com", "reddit.com", "discord.com", "whatsapp.com", "telegram.org", "pinterest.com", "tumblr.com", "roblox.com", "github.com", "github.io",
        "archive.org", "microsoft.com", "live.com", "office.com", "sharepoint.com",
    };

    /// <summary>Homework websites that are part of one of those. They can be opened in the child's browser, and never read.</summary>
    private static readonly string[] OnlyLinks = { "classroom.google.com" };

    [JsonPropertyName("kind")] public string Kind { get; init; } = "";
    [JsonPropertyName("version")] public int Version { get; init; }
    [JsonPropertyName("providers")] public List<HomeworkProvider> Providers { get; init; } = new();

    private static readonly Lazy<HomeworkProviders> LazyBuiltIn = new(LoadBuiltIn);
    private static volatile HomeworkProviders? _current;

    public static HomeworkProviders BuiltIn => LazyBuiltIn.Value;

    /// <summary>The list in use.</summary>
    public static HomeworkProviders Current => _current ?? BuiltIn;

    /// <summary>Starts using a downloaded list if it is newer than the built-in one.</summary>
    public static void Use(HomeworkProviders? downloaded) => _current = downloaded is not null && downloaded.Version > BuiltIn.Version ? downloaded : null;

    public HomeworkProvider? Find(string? id) => Providers.FirstOrDefault(p => p.Id == id);

    private static HomeworkProviders LoadBuiltIn()
    {
        using var stream = typeof(HomeworkProviders).Assembly.GetManifestResourceStream("FocusGuard.Core.homework-providers.json")
            ?? throw new InvalidOperationException("The built-in list of homework websites is missing.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return Parse(copy.ToArray());
    }

    /// <summary>
    /// Reads a list whose signature has already been checked. One bad entry refuses the whole file. A kind this version
    /// doesn't know is left out, so a later version can add one.
    /// </summary>
    public static HomeworkProviders Parse(byte[] json)
    {
        if (json.Length > MaxBytes) throw new InvalidDataException("The list of homework websites is too big.");
        var list = JsonSerializer.Deserialize<HomeworkProviders>(json) ?? throw new InvalidDataException("Empty list of homework websites.");
        if (list.Kind != FileKind) throw new InvalidDataException($"Not a list of homework websites: '{list.Kind}'.");
        if (list.Version < 1) throw new InvalidDataException("Bad version.");
        if (list.Providers is not { Count: > 0 and <= Most } || list.Providers.Any(p => p is null)) throw new InvalidDataException("Too few or too many homework websites.");
        var known = list.Providers.Where(p => p.Kind is HomeworkProvider.Read or HomeworkProvider.Reminder or HomeworkProvider.Link).ToList();
        foreach (var provider in known)
            if (Fault(provider) is { } fault) throw new InvalidDataException($"Homework website '{provider.Id}': {fault}");
        if (known.Select(p => p.Id).Distinct().Count() != known.Count) throw new InvalidDataException("The same homework website twice.");
        return list with { Providers = known };
    }

    private static string? Fault(HomeworkProvider p)
    {
        if (p.Id is not { Length: > 0 and <= 40 } || !p.Id.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9')) return "bad id";
        if (!IsText(p.Name, 40)) return "bad name";
        if (p.Addresses is not { Count: > 0 and <= 10 } || p.SignIn is null) return "no address";
        bool Fits(string? a) => IsOwnAddress(a) || (p.IsLink && OnlyLinks.Contains(a));
        if (p.Addresses.Any(a => !Fits(a))) return $"can't be on {string.Join(", ", p.Addresses.Where(a => !Fits(a)))}";
        if (p.SignIn.Any(a => a is null || !SignInAddresses.Contains(a))) return "not a sign-in address";
        if (!p.MayOpen(p.Start) || !p.Addresses.Contains(new Uri(p.Start).IdnHost)) return "bad start page";
        if (p.SignInPath is { } path && (path.Length is < 2 or > 100 || path[0] != '/' || new Uri(p.Start).AbsolutePath.StartsWith(path, StringComparison.OrdinalIgnoreCase))) return "bad sign-in path";
        if (p.SignInAgain is { } again && (!p.IsRead || p.SignInPath is null || p.SignIn.Count == 0 || !IsText(again, MaxText))) return "bad sign-in button";
        if (p.IsLink) return p.Reading is null && p.SignIn.Count == 0 && p.SignInPath is null && p.Subject is null ? null : "a link has nothing but its page";
        if (!p.IsRead) return p.Reading is null && p.SignIn.Count == 0 && IsText(p.Subject, ChildHomework.MaxSubject) ? null : "a reminder has a subject and nothing to read";
        if (p.Reading is not { } r) return "nothing to read";
        if (new[] { r.Ready, r.Rows, r.Subject, r.Title, r.Due, r.DueFormat, r.Key, r.KeyAttribute, r.Tab ?? "x", r.Done ?? "x" }.Any(t => !IsText(t, MaxText))) return "bad part of the page";
        if (r.Lessons is { } l && l.Parts().Any(t => !IsText(t, MaxText))) return "bad part of the lessons";
        return null;
    }

    private static bool IsText(string? text, int most) => text is { Length: > 0 } && text.Length <= most && !text.Any(char.IsControl) && text.Trim() == text;

    /// <summary>One exact address, not an ending such as "co.uk", nor a site with everything on it.</summary>
    private static bool IsOwnAddress(string? address) =>
        address is not null && SiteNames.FromAddress(address) is { } site && address == address.ToLowerInvariant() && !address.Contains('/') && !address.Contains('*')
        && Uri.TryCreate($"https://{address}/", UriKind.Absolute, out var uri) && uri.HostNameType == UriHostNameType.Dns && uri.IdnHost == address && address.Contains('.')
        && site.Length > 0 && !General.Any(g => SiteNames.IsUnder(address, g)) && AiSites.Current.Find(address) is null;
}
