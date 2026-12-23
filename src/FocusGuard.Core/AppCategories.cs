using System.Text.Json;
using System.Text.Json.Serialization;

namespace FocusGuard.Core;

/// <summary>
/// The list FocusGuard uses to suggest a group for a new app: folders that game launchers install into, and
/// common apps by file name or name. A copy ships inside FocusGuard; newer copies come signed through the update feed.
/// </summary>
public sealed record CategoryList
{
    /// <summary>Not in the first lists. When there is one, it must be "app-categories".</summary>
    [JsonPropertyName("kind")] public string? Kind { get; init; }
    [JsonPropertyName("version")] public int Version { get; init; }
    [JsonPropertyName("gamePaths")] public List<string> GamePaths { get; init; } = new();
    [JsonPropertyName("apps")] public List<CategoryEntry> Apps { get; init; } = new();
    /// <summary>Everyday tools for a group that is always allowed, so they are only known by their maker or fingerprint.</summary>
    [JsonPropertyName("tools")] public List<ToolEntry> Tools { get; init; } = new();
}

/// <summary>A tool with the helpers it comes with. A file with the same name that isn't the maker's own doesn't count.</summary>
public sealed record ToolEntry
{
    [JsonPropertyName("name")] public string Name { get; init; } = "";
    [JsonPropertyName("group")] public string Group { get; init; } = AppGroups.UtilitiesId;
    [JsonPropertyName("exeNames")] public List<string> ExeNames { get; init; } = new();
    /// <summary>The companies that sign it, as written in <see cref="Rule.SignedBy"/>.</summary>
    [JsonPropertyName("signedBy")] public List<string> SignedBy { get; init; } = new();
    /// <summary>For a tool nobody signs: the fingerprints of the maker's own files.</summary>
    [JsonPropertyName("sha256")] public List<string> Sha256 { get; init; } = new();
}

public sealed record CategoryEntry
{
    /// <summary>The app group id: "games", "videos" or "social".</summary>
    [JsonPropertyName("group")] public string Group { get; init; } = "";
    [JsonPropertyName("exeNames")] public List<string> ExeNames { get; init; } = new();
    /// <summary>Names as the Start menu or Store shows them, matched whole (case ignored).</summary>
    [JsonPropertyName("names")] public List<string> Names { get; init; } = new();
}

/// <summary>Where a suggestion came from, so the rule can match the app the right way.</summary>
public enum SuggestionSource { KnownApp, GameFolder, StoreCategory, KnownTool }

public sealed record Suggestion(string GroupId, SuggestionSource Source);

/// <summary>An app to think about sorting: its path, its name, and its Microsoft Store category if it has one.</summary>
/// <param name="Publisher">Who signed it. This and the fingerprint are only needed when <see cref="AppCategories.MayBeTool"/>.</param>
public sealed record AppToSort(string Path, string DisplayName, string? StoreCategory = null, string? Publisher = null, string? Sha256 = null);

/// <summary>An app FocusGuard put in a group, why, and the rule it made for it.</summary>
public sealed record SortedApp(string Name, string GroupName, SuggestionSource Source, string RuleId);

public static class AppCategories
{
    private static readonly string[] HelperWords = { "redist", "setup", "install", "unins", "crash", "report", "update", "helper", "prereq", "vc_", "dxsetup", "dotnet" };

    // Lazy, so two threads asking at once get the same list (the build check once saw two copies).
    private static readonly Lazy<CategoryList> _builtIn = new(LoadBuiltIn);

    /// <summary>The list that ships inside FocusGuard.</summary>
    public static CategoryList BuiltIn => _builtIn.Value;

    private static CategoryList LoadBuiltIn()
    {
        using var stream = typeof(AppCategories).Assembly.GetManifestResourceStream("FocusGuard.Core.app-categories.json")
            ?? throw new InvalidOperationException("The built-in app list is missing.");
        return Parse(stream);
    }

    public static CategoryList Parse(Stream json)
    {
        var list = JsonSerializer.Deserialize<CategoryList>(json) ?? throw new InvalidDataException("Empty app list.");
        return list.Kind is null or "app-categories" ? list : throw new InvalidDataException($"Not an app list: '{list.Kind}'.");
    }

    public static CategoryList Parse(byte[] json) => Parse(new MemoryStream(json));

    /// <summary>The newer of the built-in list and a downloaded one.</summary>
    public static CategoryList Newest(CategoryList? downloaded) =>
        downloaded is not null && downloaded.Version > BuiltIn.Version ? downloaded : BuiltIn;

    /// <summary>Maps a Microsoft Store category to an app group, or null for categories we leave alone.</summary>
    public static string? GroupForStoreCategory(string? category) => category?.Trim().ToLowerInvariant() switch
    {
        "games" => "games",
        "social" => "social",
        "entertainment" or "photo & video" or "movies & tv" => "videos",
        _ => null,
    };

    /// <summary>
    /// Reads a Microsoft Store catalogue answer. Games come back with a genre as their category (e.g. "Action &amp;
    /// adventure"), so a product of kind Game counts as "Games"; anything else uses its category, e.g. "Social".
    /// </summary>
    public static string? ParseStoreCategory(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("Products", out var products) || products.ValueKind != JsonValueKind.Array ||
            products.GetArrayLength() == 0) return null;
        var product = products[0];
        string? Text(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        if (string.Equals(Text(product, "ProductKind"), "Game", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Text(product, "ProductFamily"), "Games", StringComparison.OrdinalIgnoreCase))
            return "Games";
        return product.TryGetProperty("Properties", out var props) ? Text(props, "Category") : null;
    }

    /// <summary>Suggests an app group for one app, or null when nothing points to one.</summary>
    public static Suggestion? Suggest(CategoryList list, AppToSort app)
    {
        var path = app.Path.Replace('/', '\\');
        var exe = path.Split('\\').Last();
        var name = app.DisplayName.Trim();
        foreach (var entry in list.Apps)
        {
            if (entry.ExeNames.Any(e => string.Equals(e, exe, StringComparison.OrdinalIgnoreCase)) ||
                entry.Names.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
                return new Suggestion(entry.Group, SuggestionSource.KnownApp);
        }
        if (GameFolder(list, path) is not null && !LooksLikeHelper(exe, name))
            return new Suggestion("games", SuggestionSource.GameFolder);
        if (GroupForStoreCategory(app.StoreCategory) is { } group && StorePackage(path) is not null)
            return new Suggestion(group, SuggestionSource.StoreCategory);
        return ToolFor(list, app) is { } tool ? new Suggestion(tool.Group, SuggestionSource.KnownTool) : null;
    }

    /// <summary>True when the file name is one of a tool on the list, so its maker and fingerprint are worth reading.</summary>
    public static bool MayBeTool(CategoryList list, string path)
    {
        var exe = path.Replace('/', '\\').Split('\\').Last();
        return list.Tools.Any(t => t.ExeNames.Contains(exe, StringComparer.OrdinalIgnoreCase));
    }

    private static ToolEntry? ToolFor(CategoryList list, AppToSort app)
    {
        var exe = app.Path.Replace('/', '\\').Split('\\').Last();
        return list.Tools.FirstOrDefault(t => t.ExeNames.Contains(exe, StringComparer.OrdinalIgnoreCase) &&
            (t.SignedBy.Any(s => AppFolders.IsSignedBy(app.Publisher, s)) ||
             (app.Sha256 is { Length: > 0 } print && t.Sha256.Contains(print, StringComparer.OrdinalIgnoreCase))));
    }

    /// <summary>The game's own folder under a launcher's library, e.g. "\steamapps\common\Terraria\".</summary>
    public static string? GameFolder(CategoryList list, string path)
    {
        path = path.Replace('/', '\\');
        foreach (var marker in list.GamePaths)
        {
            var i = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (i < 0) continue;
            var start = i + marker.Length;
            var end = path.IndexOf('\\', start);
            if (end < 0) continue; // The exe sits directly in the library folder: no game folder to name.
            return path[i..(end + 1)];
        }
        return null;
    }

    /// <summary>For a Store app, "\WindowsApps\PackageName_", which stays the same when the app updates.</summary>
    public static string? StorePackage(string path)
    {
        const string marker = "\\WindowsApps\\";
        path = path.Replace('/', '\\');
        var i = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        var start = i + marker.Length;
        var underscore = path.IndexOf('_', start);
        var slash = path.IndexOf('\\', start);
        if (underscore < 0 || (slash >= 0 && underscore > slash)) return null;
        return path[i..(underscore + 1)];
    }

    private static bool LooksLikeHelper(string exe, string name) =>
        HelperWords.Any(w => exe.Contains(w, StringComparison.OrdinalIgnoreCase) || name.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Puts apps that no rule covers yet into their suggested group, at that group's times. Apps a parent has
    /// already sorted are never touched, and nor are groups that no longer exist. Returns the new config (the same
    /// instance if nothing changed) and the apps sorted, for the Activity page.
    /// </summary>
    public static (LimiterConfig Config, List<SortedApp> Sorted) AutoSort(
        LimiterConfig config, IEnumerable<AppToSort> apps, CategoryList list)
    {
        var sorted = new List<SortedApp>();
        if (!config.AutoSortApps) return (config, sorted);
        config = AppGroups.Ensure(config);
        var start = config;
        foreach (var app in apps)
        {
            var engine = new RuleEngine(config, new LimiterState());
            // One that was only left open for now is sorted as soon as the list knows it.
            var waiting = RunningScan.RuleFor(config, app.Path);
            if (engine.MatchApp(new AppInfo(app.Path, app.Publisher, app.Sha256)) is { } rule && rule.Id != waiting?.Id) continue;
            if (AiApps.RuleFor(config, app) is { } helper)
            {
                if (OwnChanges.WasUndone(config, app)) continue;
                if (waiting is not null) config = config with { Rules = config.Rules.Where(r => r.Id != waiting.Id).ToList() };
                config = Append(config, ByFile(helper with { Replaced = waiting }, app.Path.Replace('/', '\\')));
                sorted.Add(new SortedApp(Name(app), SiteListGroups.Ai.Name, SuggestionSource.KnownApp, config.Rules[^1].Id));
                continue;
            }
            if (Suggest(list, app) is not { } suggestion || OwnChanges.WasUndone(config, app)) continue;
            if (config.Groups.FirstOrDefault(g => g.Id == suggestion.GroupId) is not { } group) continue;
            // A parent's own group with that name can have times, where a tool would close.
            if (suggestion.Source == SuggestionSource.KnownTool && !group.AlwaysAllowed) continue;
            bool? homework = null;
            if (suggestion.Source == SuggestionSource.KnownTool) (config, homework) = WithoutOldTool(config, app.Path);
            if (waiting is not null) config = config with { Rules = config.Rules.Where(r => r.Id != waiting.Id).ToList() };
            config = AddRule(config, app, suggestion, group.Id, list, waiting, homework ?? waiting?.AllowInHomework);
            sorted.Add(new SortedApp(Name(app), group.Name, suggestion.Source, config.Rules[^1].Id));
        }
        return (sorted.Count == 0 ? start : config, sorted);
    }

    /// <summary>The companies that sign the tool this rule is for, going by its file names, or null when the list doesn't have it.</summary>
    public static List<string>? ToolSigners(CategoryList list, Rule rule) =>
        list.Tools.Select(t => (Tool: t, Same: t.ExeNames.Intersect(rule.ExeNames, StringComparer.OrdinalIgnoreCase).Count()))
            .Where(x => x.Same > 0 && x.Tool.SignedBy.Count > 0).OrderByDescending(x => x.Same).Select(x => x.Tool.SignedBy.ToList()).FirstOrDefault();

    /// <summary>A signed tool is known by its folder and maker, its helpers with it. Others count only as this very file.</summary>
    private static Rule ToolRule(Rule rule, ToolEntry tool, AppToSort app, string exe)
    {
        var folders = AppFolders.Of(app.Path) is { Length: > 0 } f ? new List<string> { f } : new();
        return tool.SignedBy.Any(s => AppFolders.IsSignedBy(app.Publisher, s))
            ? rule with { Name = tool.Name, ExeNames = tool.ExeNames.ToList(), Folders = folders, SignedBy = tool.SignedBy.ToList(), WithHelpers = true }
            : rule with { Name = tool.Name, ExeNames = new() { exe }, Folders = folders, Sha256 = app.Sha256 };
    }

    private static string Name(AppToSort app) =>
        string.IsNullOrWhiteSpace(app.DisplayName) ? System.IO.Path.GetFileNameWithoutExtension(app.Path.Replace('\\', '/')) : app.DisplayName.Trim();

    /// <summary>Takes out the rule for this tool's file as it was before an update, and gives what the parent chose for it in homework mode.</summary>
    private static (LimiterConfig Config, bool? InHomework) WithoutOldTool(LimiterConfig config, string path)
    {
        var exe = path.Replace('/', '\\').Split('\\').Last();
        var old = config.Rules.Where(r => r is { AutoSorted: true, Sha256: not null } && r.ExeNames.Contains(exe, StringComparer.OrdinalIgnoreCase) && AppFolders.Matches(r, path)).ToList();
        return (config with { Rules = config.Rules.Except(old).ToList() }, old.FirstOrDefault(r => r.AllowInHomework is not null)?.AllowInHomework);
    }

    private static LimiterConfig AddRule(LimiterConfig config, AppToSort app, Suggestion suggestion, string groupId, CategoryList list, Rule? replaced, bool? inHomework)
    {
        var path = app.Path.Replace('/', '\\');
        var exe = path.Split('\\').Last();
        var rule = new Rule
        {
            Name = Name(app), Kind = RuleKind.App, Group = Group.Scheduled, GroupId = groupId, AutoSorted = true, Replaced = replaced, AllowInHomework = inHomework,
        };
        // Match the way that stays true when the app updates: the game's folder, the Store package, or the file name.
        rule = suggestion.Source switch
        {
            SuggestionSource.KnownTool when ToolFor(list, app) is { } tool => ToolRule(rule, tool, app, exe),
            SuggestionSource.GameFolder when GameFolder(list, path) is { } folder => rule with { PathContains = new() { folder } },
            SuggestionSource.StoreCategory when StorePackage(path) is { } package => rule with { PathContains = new() { package } },
            _ => ByFile(rule, path),
        };
        return Append(config, rule);
    }

    /// <summary>The Store package if it's in one, or else the file name in its folder.</summary>
    private static Rule ByFile(Rule rule, string path) => StorePackage(path) is { } package
        ? rule with { PathContains = new() { package } }
        : rule with { ExeNames = new() { path.Split('\\').Last() }, Folders = AppFolders.Of(path) is { Length: > 0 } f ? new() { f } : new() };

    private static LimiterConfig Append(LimiterConfig config, Rule rule)
    {
        var baseId = new string(rule.Name.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        if (baseId.Length == 0) baseId = "app";
        var id = baseId;
        for (var n = 2; config.Rules.Any(r => r.Id == id); n++) id = $"{baseId}-{n}";
        // Added at the end, so any rule the parent made (which go first) still wins.
        return config with { Rules = config.Rules.Append(rule with { Id = id }).ToList() };
    }
}
