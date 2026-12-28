using System.Text.Json;
using System.Text.Json.Nodes;

namespace FocusGuard.Core;

/// <summary>
/// Google without AI answers, which a child can't turn off. Chrome and Brave install our extension from Chrome's store by
/// themselves and keep it on. Its store id comes with the signed list of AI helpers, so there is no switch until that has one.
/// </summary>
public static class NoAiAnswers
{
    /// <summary>The extension's id in Chrome's store, or null while it isn't there.</summary>
    public static string? Extension => AiSites.Current.Extension;

    /// <summary>The extension's own setting: on, with its switch greyed out.</summary>
    public const string Setting = "WebResultsOnly";

    /// <summary>Edge only takes extensions from its own store on a home PC, so there Google's results stay blocked.</summary>
    public static bool Installs(string policyKey) => policyKey != @"Microsoft\Edge";

    private const string Store = "https://clients2.google.com/service/update2/crx";

    /// <summary>An entry for the browsers' list of extensions that install by themselves and can't be removed.</summary>
    public static string InstallEntry(string id) => $"{id};{Store}";

    /// <summary>
    /// The browsers' detailed settings for extensions, with ours installed for good and free to work on Google. The rest of what
    /// the PC had there stays.
    /// </summary>
    public static string ExtensionSettings(string? own, string id)
    {
        JsonObject all;
        try { all = JsonNode.Parse(own ?? "{}") as JsonObject ?? new JsonObject(); all.Count.ToString(); }
        catch (Exception ex) when (ex is JsonException or ArgumentException) { all = new JsonObject(); }
        // One entry can be for several extensions, with commas between them.
        foreach (var key in all.Select(e => e.Key).Where(k => k.Split(',').Any(part => part.Trim().Equals(id, StringComparison.OrdinalIgnoreCase))).ToList()) all.Remove(key);
        all[id] = new JsonObject { ["installation_mode"] = "force_installed", ["update_url"] = Store };
        return all.ToJsonString();
    }

    /// <summary>
    /// The profiles last used in a browser, from its own "Local State" file. These are the ones that have to have the extension.
    /// </summary>
    public static IReadOnlyList<string> ProfilesInUse(string localState)
    {
        try
        {
            using var json = JsonDocument.Parse(localState);
            if (!json.RootElement.TryGetProperty("profile", out var profile)) return new[] { "Default" };
            var names = profile.TryGetProperty("last_active_profiles", out var active) && active.ValueKind == JsonValueKind.Array
                ? active.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.String).Select(p => p.GetString()!).ToList() : new List<string>();
            if (profile.TryGetProperty("last_used", out var last) && last.ValueKind == JsonValueKind.String) names.Add(last.GetString()!);
            // Only a folder's name, never a path to somewhere else.
            names = names.Where(n => n.Length > 0 && n != "." && n != ".." && n.IndexOfAny(new[] { '/', '\\', ':' }) < 0).Distinct().ToList();
            return names.Count > 0 ? names : new[] { "Default" };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return new[] { "Default" }; }
    }

    /// <summary>Where a browser keeps its profiles, under the account's local app data.</summary>
    public static string ProfilesFolder(string policyKey) => policyKey == @"BraveSoftware\Brave" ? @"BraveSoftware\Brave-Browser\User Data" : $@"{policyKey}\User Data";

    /// <summary>The folder a browser was told to keep its profiles in, or null for the usual one.</summary>
    public static string? OwnProfiles(IReadOnlyList<string> commandLine) =>
        commandLine.Select(p => p.TrimStart('-', '/')).LastOrDefault(p => p.StartsWith("user-data-dir=", StringComparison.OrdinalIgnoreCase)) is { } found ? found["user-data-dir=".Length..].Trim('"') : null;

    /// <summary>Started with this, a browser leaves out every extension that isn't named after it.</summary>
    public static bool LeavesExtensionsOut(IEnumerable<string> commandLine) =>
        commandLine.Any(p => p.TrimStart('-', '/').StartsWith("disable-extensions-except", StringComparison.OrdinalIgnoreCase));

    /// <summary>The Google sites our extension works on, all with "www." in front. The same as in its manifest.</summary>
    public static IReadOnlyList<string> Handled { get; } = Sites("com co.uk ie de fr es it nl pl pt be at ch dk se no fi cz gr hu ro ca com.au co.nz co.in co.za com.br com.mx co.jp");

    /// <summary>Other names Google's search answers to, which the extension doesn't work on.</summary>
    internal static IReadOnlyList<string> OtherHosts { get; } = new[] { "images.google.com", "ipv4.google.com", "ipv6.google.com", "maps.google.com" };

    /// <summary>What stays open on www.google.com while its search is blocked: maps, links from Gmail and Docs, and the check that someone isn't a robot.</summary>
    internal static IReadOnlyList<string> NotSearch { get; } = new[] { "/maps", "/recaptcha", "/sorry", "/url" };

    /// <summary>Every Google site with results.</summary>
    public static IReadOnlyList<string> GoogleSites { get; } = Handled.Union(Sites(
        "ad ae al am as az ba bf bg bi bj bs bt by cat cd cf cg ci cl cm cn com.af com.ag com.ar com.bd com.bh com.bn com.bo com.bz com.co com.cu com.cy com.do com.ec " +
        "com.eg com.et com.fj com.gh com.gi com.gt com.hk com.jm com.kh com.kw com.lb com.ly com.mm com.mt com.my com.na com.ng com.ni com.np com.om com.pa com.pe com.pg " +
        "com.ph com.pk com.pr com.py com.qa com.sa com.sb com.sg com.sl com.sv com.tj com.tr com.tw com.ua com.uy com.vc com.vn co.ao co.bw co.ck co.cr co.id co.il co.ke " +
        "co.kr co.ls co.ma co.mz co.th co.tz co.ug co.uz co.ve co.vi co.zm co.zw cv dj dm dz ee fm ga ge gg gl gm gy hn hr ht im iq is je jo kg ki kz la li lk lt lu lv " +
        "md me mg mk ml mn mu mv mw ne nr nu pn ps rs ru rw sc sh si sk sm sn so sr st td tg tl tm tn to tt vu ws")).ToList();

    private static List<string> Sites(string endings) => endings.Split(' ').Select(e => "google." + e).ToList();

    /// <summary>Where a browser keeps the settings of one extension, under SOFTWARE\Policies.</summary>
    public static string SettingsKey(string policyKey, string id) => $@"{policyKey}\3rdparty\extensions\{id}\policy";

    /// <summary>Search engines with AI answers of their own, which the extension doesn't change.</summary>
    public static IReadOnlyList<string> OtherSearches { get; } = new[]
    {
        "bing.com", "duckduckgo.com", "ecosia.org", "qwant.com", "search.brave.com", "search.yahoo.com", "startpage.com",
        "yandex.com",
    };

    /// <summary>Windows that open without extensions, with the value that turns them off.</summary>
    public static IReadOnlyList<(string Name, int Off)> PrivateWindows(string policyKey) => policyKey switch
    {
        @"Microsoft\Edge" => Array.Empty<(string, int)>(),
        @"BraveSoftware\Brave" => new[] { ("IncognitoModeAvailability", 1), ("BrowserGuestModeEnabled", 0), ("TorDisabled", 1) },
        _ => new[] { ("IncognitoModeAvailability", 1), ("BrowserGuestModeEnabled", 0) },
    };

    internal static bool IsId(string? id) => id is { Length: 32 } && id.All(c => c is >= 'a' and <= 'p');
}
