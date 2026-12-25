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

    /// <summary>Edge only takes extensions from its own store on a home PC, so there Google's results are blocked instead.</summary>
    public static bool Installs(string policyKey) => policyKey != @"Microsoft\Edge";

    /// <summary>An entry for the browsers' list of extensions that install by themselves and can't be removed.</summary>
    public static string InstallEntry(string id) => $"{id};https://clients2.google.com/service/update2/crx";

    /// <summary>Where a browser keeps the settings of one extension, under SOFTWARE\Policies.</summary>
    public static string SettingsKey(string policyKey, string id) => $@"{policyKey}\3rdparty\extensions\{id}\policy";

    /// <summary>Search engines with AI answers of their own, which the extension doesn't change.</summary>
    public static IReadOnlyList<string> OtherSearches { get; } = new[]
    {
        "bing.com/copilotsearch", "bing.com/search", "duckduckgo.com", "ecosia.org", "qwant.com", "search.brave.com", "search.yahoo.com", "startpage.com",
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
