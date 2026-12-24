namespace FocusGuard.Core;

/// <summary>
/// Safe search, which a child can't turn off. Google and YouTube have a browser setting for it, and so does Bing in Edge.
/// Bing in the other browsers and DuckDuckGo offer an address of their own that always gives safe results: the browsers
/// send those two through <see cref="SiteChecker"/>, which connects them to that address.
/// </summary>
public static class SafeSearch
{
    /// <summary>The browser settings, with the value for "on". YouTube's 1 is its moderate level; 2 hides far more, school videos included.</summary>
    public static IReadOnlyList<(string Name, int On)> Settings(string policyKey) =>
        policyKey == @"Microsoft\Edge" ? new[] { ("ForceGoogleSafeSearch", 1), ("ForceYouTubeRestrict", 1), ("ForceBingSafeSearch", 2) }
        : new[] { ("ForceGoogleSafeSearch", 1), ("ForceYouTubeRestrict", 1) };

    /// <summary>The addresses the search engines say to use, each connected to with its usual name and certificate.</summary>
    private static readonly Dictionary<string, string> Safe = new(StringComparer.OrdinalIgnoreCase)
    {
        ["www.bing.com"] = "strict.bing.com",
        ["edgeservices.bing.com"] = "strict.bing.com",
        ["duckduckgo.com"] = "safe.duckduckgo.com",
    };

    /// <summary>Where to connect for this site's safe results, or null for a site without such an address.</summary>
    public static string? HostFor(string host) => Safe.GetValueOrDefault(host.TrimEnd('.'));

    /// <summary>The sites that need the script: with none of them open, there is nothing to send through the checker.</summary>
    public static IEnumerable<string> Sites { get; } = new[] { "bing.com", "duckduckgo.com" };

    /// <summary>The line in the browsers' script that sends those sites to the checker, whatever rule they have.</summary>
    public static string ScriptLine(int port) =>
        $$"""if({{{string.Join(",", Safe.Keys.Order(StringComparer.Ordinal).Select(h => $"\"{h}\":1"))}}}[host.toLowerCase().replace(/\.+$/,"")]===1)return"PROXY 127.0.0.1:{{port}}";""";

    /// <summary>The whole script when no ready-made lists have to be checked.</summary>
    public static string Script(int port) => $"function FindProxyForURL(url,host){{{ScriptLine(port)}return\"DIRECT\"}}";
}
