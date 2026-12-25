using System.Text.Json;
using System.Text.Json.Serialization;

namespace FocusGuard.Core;

/// <summary>One AI helper, such as ChatGPT, with every address it answers on.</summary>
public sealed record AiHelper
{
    [JsonPropertyName("name")] public string Name { get; init; } = "";
    /// <summary>Whole sites, or part of one ("bing.com/chat"). The first is the one the helper is known by.</summary>
    [JsonPropertyName("sites")] public List<string> Sites { get; init; } = new();
}

/// <summary>
/// An AI helper's own program. Its file name, or its name in the Start menu, is enough for closing it. It is only left open as
/// one when it really is the maker's own, by its Store package or signature.
/// </summary>
public sealed record AiApp
{
    [JsonPropertyName("name")] public string Name { get; init; } = "";
    [JsonPropertyName("names")] public List<string> Names { get; init; } = new();
    [JsonPropertyName("exeNames")] public List<string> ExeNames { get; init; } = new();
    /// <summary>Store packages, as "Name_PublisherId".</summary>
    [JsonPropertyName("packages")] public List<string> Packages { get; init; } = new();
    /// <summary>The companies that sign it outside the Store, as written in <see cref="Rule.SignedBy"/>. Only makers whose other programs are AI helpers too.</summary>
    [JsonPropertyName("signedBy")] public List<string> SignedBy { get; init; } = new();
}

/// <summary>
/// The AI helpers in ai-sites.json: the ready-made group "AI helpers". A copy ships inside FocusGuard; newer ones come signed
/// from focusguard.uk, because new helpers appear all the time.
/// </summary>
public sealed record AiSites
{
    public const string FileKind = "ai-sites";
    public const int MaxBytes = 64 * 1024;
    internal const int MaxSites = 200;

    /// <summary>Google's AI Mode. It has no site of its own: it is a kind of search result (see <see cref="SiteNames.PageFromAddress"/>).</summary>
    public const string GoogleAiMode = "google.com/ai";

    /// <summary>DuckDuckGo's AI chat, which also opens as a kind of search result on duckduckgo.com.</summary>
    public const string DuckAi = "duck.ai";

    [JsonPropertyName("kind")] public string Kind { get; init; } = "";
    [JsonPropertyName("version")] public int Version { get; init; }
    [JsonPropertyName("helpers")] public List<AiHelper> Helpers { get; init; } = new();
    [JsonPropertyName("apps")] public List<AiApp> Apps { get; init; } = new();

    /// <summary>Our browser extension's id in Chrome's store (see <see cref="NoAiAnswers"/>), once it is there.</summary>
    [JsonPropertyName("extension")] public string? Extension { get; init; }

    [JsonIgnore] public IEnumerable<string> Sites => Helpers.SelectMany(h => h.Sites);

    private static readonly Lazy<AiSites> LazyBuiltIn = new(LoadBuiltIn);
    private static volatile AiSites? _current;

    public static AiSites BuiltIn => LazyBuiltIn.Value;

    /// <summary>The list in use.</summary>
    public static AiSites Current => _current ?? BuiltIn;

    /// <summary>Starts using a downloaded list if it is newer than the built-in one.</summary>
    public static void Use(AiSites? downloaded) => _current = downloaded is not null && downloaded.Version > BuiltIn.Version ? downloaded : null;

    /// <summary>The helper a page belongs to and the entry that covers it, the most exact one first, or null.</summary>
    public (AiHelper Helper, string Entry)? Find(string page)
    {
        var host = SiteNames.HostOf(page);
        var path = page[host.Length..];
        (AiHelper Helper, string Entry)? best = null;
        foreach (var helper in Helpers)
            foreach (var entry in helper.Sites)
            {
                var domain = SiteNames.HostOf(entry);
                if (SiteNames.IsUnder(host, domain) && RuleEngine.IsPathUnder(path, entry[domain.Length..]) &&
                    (best is null || RuleEngine.Exactness(entry) > RuleEngine.Exactness(best.Value.Entry))) best = (helper, entry);
            }
        return best;
    }

    /// <summary>The AI helper this program is, or says it is, or null.</summary>
    /// <param name="package">See <see cref="AppToSort.Package"/>.</param>
    public AiApp? AppFor(string path, string? displayName, string? package = null)
    {
        if (package is not null && Apps.FirstOrDefault(a => a.Packages.Contains(FamilyOf(package), StringComparer.OrdinalIgnoreCase)) is { } real) return real;
        var exe = path.Replace('/', '\\').Split('\\').Last();
        var name = displayName?.Trim() ?? "";
        // A website made into an app has its name but opens the browser, where the website rules see to it.
        var inBrowser = Browsers.IsControlled(exe) || exe.Contains("_proxy", StringComparison.OrdinalIgnoreCase) || exe.Contains("pwa", StringComparison.OrdinalIgnoreCase);
        return Apps.FirstOrDefault(a => a.ExeNames.Contains(exe, StringComparer.OrdinalIgnoreCase) || (!inBrowser && a.Names.Contains(name, StringComparer.OrdinalIgnoreCase)));
    }

    /// <summary>"Claude_1.2.0.0_x64__pzs8sxrjxfjjc" is in the family "Claude_pzs8sxrjxfjjc".</summary>
    private static string FamilyOf(string package) => package.Split('_') is { Length: > 1 } parts ? $"{parts[0]}_{parts[^1]}" : package;

    private static AiSites LoadBuiltIn()
    {
        using var stream = typeof(AiSites).Assembly.GetManifestResourceStream("FocusGuard.Core.ai-sites.json")
            ?? throw new InvalidOperationException("The built-in list of AI helpers is missing.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return Parse(copy.ToArray());
    }

    /// <summary>Reads a list whose signature has already been checked. One bad entry refuses the whole file.</summary>
    public static AiSites Parse(byte[] json)
    {
        if (json.Length > MaxBytes) throw new InvalidDataException("The list of AI helpers is too big.");
        var list = JsonSerializer.Deserialize<AiSites>(json) ?? throw new InvalidDataException("Empty list of AI helpers.");
        if (list.Kind != FileKind) throw new InvalidDataException($"Not a list of AI helpers: '{list.Kind}'.");
        if (list.Version < 1) throw new InvalidDataException("Bad version.");
        if (list.Helpers is null || list.Apps is null || list.Helpers.Any(h => h is not { Name.Length: > 0, Sites.Count: > 0 }) || list.Sites.Count() is 0 or > MaxSites)
            throw new InvalidDataException("Too few or too many AI helpers.");
        // Whole names only: an ending such as "co.uk" would cover far too much. A path has to be a real part of a site.
        if (list.Sites.FirstOrDefault(s => s is null || SiteNames.FromAddress(s) != SiteNames.HostOf(s) || SiteNames.Key(s) != s) is { } bad) throw new InvalidDataException($"Not a website: '{bad}'.");
        if (list.Apps.Any(a => a is not { Name.Length: > 0 } || a.Names is null || a.ExeNames is null || a.Packages is null || a.SignedBy is null || !a.Packages.All(StartupApps.IsPackageFamily) || a.SignedBy.Any(s => s is not { Length: >= 6 } || !s.StartsWith("O=", StringComparison.Ordinal)) || a.Names.Concat(a.ExeNames).Any(n => n is not { Length: >= 4 })))
            throw new InvalidDataException("Not a program.");
        if (list.Extension is not null && !NoAiAnswers.IsId(list.Extension)) throw new InvalidDataException("Not an extension.");
        return list;
    }
}

/// <summary>
/// Keeps the AI helpers' own programs in step with the group of websites, so blocking ChatGPT in the browser doesn't leave its app
/// open. Its rules never leave open a program that only has a helper's name.
/// </summary>
public static class AiApps
{
    /// <summary>
    /// What applies to the programs. Until a parent chooses something for the group, they do as other apps on no list do, but stay
    /// out of homework mode. Null when there is nothing to add to how apps on no list are handled.
    /// </summary>
    /// <param name="real">It really is the maker's own. One that isn't stays closed where apps on no list are.</param>
    private static SiteListChoice? ChoiceFor(LimiterConfig config, bool real)
    {
        if (config.DefaultGroup != Group.Always && !real) return null;
        if (config.SiteLists.Any(c => c.Id == SiteListGroups.Ai.Id)) return SiteListGroups.ChoiceFor(config, SiteListGroups.Ai);
        return config.DefaultGroup == Group.Always ? new(SiteListGroups.Ai.Id, Group.Always) { AllowInHomework = false } : null;
    }

    private static bool IsForReal(Rule rule) => rule.SignedBy.Count > 0 || rule.PathContains.Count > 0;

    /// <summary>Gives the programs that follow the group what applies to it now. Returns the same instance when nothing changed.</summary>
    public static LimiterConfig Follow(LimiterConfig config)
    {
        if (!config.Rules.Any(r => r.FollowsAiHelpers)) return config;
        var rules = new List<Rule>();
        foreach (var rule in config.Rules)
            if (!rule.FollowsAiHelpers) rules.Add(rule);
            else if (ChoiceFor(config, IsForReal(rule)) is { } choice)
                rules.Add(rule.Group == choice.Group && rule.GroupId == choice.GroupId && rule.AllowInHomework == choice.AllowInHomework ? rule
                    : rule with { Group = choice.Group, GroupId = choice.GroupId, AllowInHomework = choice.AllowInHomework });
        return rules.SequenceEqual(config.Rules) ? config : config with { Rules = rules };
    }

    /// <summary>The rule for an AI helper's program that no rule covers yet, or null when it isn't one or there is nothing to add.</summary>
    /// <param name="list">A program that only has the name, but is a game by its folder, belongs with the games.</param>
    internal static Rule? RuleFor(LimiterConfig config, AppToSort app, CategoryList list)
    {
        if (AiSites.Current.AppFor(app.Path, app.DisplayName, app.Package) is not { } known) return null;
        var path = app.Path.Replace('/', '\\');
        var exe = path.Split('\\').Last();
        var folders = AppFolders.Of(path) is { Length: > 0 } f ? new List<string> { f } : new();
        // The whole start of the path, because only Windows' own folder for Store apps is protected.
        Rule how;
        if (app.Package is { } package && known == AiSites.Current.AppFor("", null, package) && path.IndexOf("\\" + package + "\\", StringComparison.OrdinalIgnoreCase) is > 0 and var at)
            how = new Rule { PathContains = new() { path[..(at + 1)] + package.Split('_')[0] + "_" } };
        else if (known.SignedBy.Any(s => AppFolders.IsSignedBy(app.Publisher, s)))
            how = new Rule { ExeNames = new() { exe }, Folders = folders, SignedBy = known.SignedBy.ToList() };
        else if (AppCategories.Suggest(list, app) is null)
            how = new Rule { ExeNames = new() { exe }, Folders = folders };
        else return null;
        return ChoiceFor(config, IsForReal(how)) is { } choice
            ? how with { Name = known.Name, Kind = RuleKind.App, FollowsAiHelpers = true, AutoSorted = true, Group = choice.Group, GroupId = choice.GroupId, AllowInHomework = choice.AllowInHomework }
            : null;
    }
}
