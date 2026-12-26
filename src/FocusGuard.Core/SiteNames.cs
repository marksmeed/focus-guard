using System.Globalization;
using System.Text.RegularExpressions;

namespace FocusGuard.Core;

/// <summary>Working out website names from what a parent types or a browser shows.</summary>
public static class SiteNames
{
    /// <summary>Second-level parts used with two-letter country endings, e.g. "co" in bbc.co.uk.</summary>
    private static readonly HashSet<string> CountrySecondLevel = new() { "co", "org", "ac", "gov", "sch", "ltd", "plc", "me", "net", "com", "edu", "nhs", "police" };

    /// <summary>Endings that are also websites in their own right.</summary>
    private static readonly HashSet<string> RealSites = new() { "gov.uk", "nhs.uk", "police.uk" };

    /// <summary>Hosts where every subdomain is a different person's site, so one approval must not cover them all.</summary>
    private static readonly HashSet<string> SharedHosts = new()
    {
        "github.io", "blogspot.com", "wordpress.com", "weebly.com", "wixsite.com", "netlify.app", "vercel.app", "web.app",
        "firebaseapp.com", "pages.dev", "workers.dev", "glitch.me", "replit.app", "repl.co", "neocities.org", "itch.io",
        "herokuapp.com", "onrender.com", "surge.sh", "gitlab.io", "google.com", "translate.goog", "cloudfront.net", "amazonaws.com",
        "azurewebsites.net", "fly.dev", "notion.site", ExtensionPages,
    };

    private static readonly Regex Valid = new(@"^(?=.{4,253}$)([a-z0-9_]([a-z0-9_-]{0,61}[a-z0-9])?\.)+[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])$", RegexOptions.CultureInvariant);

    private static readonly Regex Ipv4 = new(@"^\d{1,3}(\.\d{1,3}){3}$", RegexOptions.CultureInvariant);

    /// <summary>
    /// The site name in an address, e.g. "youtube.com" from "https://www.youtube.com/watch?v=1", or null when the text
    /// isn't a website address (a search, a browser page, a file, or a whole ending such as "co.uk").
    /// </summary>
    public static string? FromAddress(string? text) => FromAddress(text, LongestAddress);

    private const int LongestAddress = 4096;

    private static string? FromAddress(string? text, int longest)
    {
        text = text?.Trim() ?? "";
        if (text.Length == 0 || text.Length > longest || text.Any(char.IsWhiteSpace)) return null;
        if (text.StartsWith("view-source:", StringComparison.OrdinalIgnoreCase)) text = text["view-source:".Length..];
        var scheme = SchemeLength(text);
        if (scheme > 0 && text[..(scheme - 3)].ToLowerInvariant() is not ("http" or "https")) return null;
        var host = RuleEngine.NormalizeHost(text);
        if (!host.All(char.IsAscii))
        {
            try { host = new IdnMapping().GetAscii(host); }
            catch (ArgumentException) { return null; }
        }
        if (Ipv4.IsMatch(host)) return host;
        return Valid.IsMatch(host) && !(IsEnding(host.Split('.')) && !RealSites.Contains(host)) ? host : null;
    }

    /// <summary>
    /// The page in a browser's address, as far as the rules need it: the site and the path, e.g. "bbc.co.uk/iplayer/live".
    /// Web pages saved on this PC, pages inside browser extensions and pages with no website behind them count as sites of
    /// their own. Null when it's none of these.
    /// </summary>
    /// <param name="longest">Text longer than this isn't taken for an address. A browser's own list of tabs is certain to hold addresses.</param>
    public static string? PageFromAddress(string? text, int longest = LongestAddress)
    {
        text = text?.Trim() ?? "";
        if (text.Length > longest) return null;
        if (text.StartsWith("view-source:", StringComparison.OrdinalIgnoreCase)) text = text["view-source:".Length..];
        if (text.StartsWith("blob:", StringComparison.OrdinalIgnoreCase)) text = text["blob:".Length..];
        if (ExtensionPage.Match(text) is { Success: true } extension)
            return extension.Groups[2].Value.ToLowerInvariant() is var id && IsExtensionId(id) ? $"{id}.{ExtensionPages}" : ExtensionPages;
        if (LocalPage.IsMatch(text)) return LocalPages;
        if (LocalFile.IsMatch(text))
        {
            var file = text.Split('?', '#')[0];
            return file.EndsWith('/') || file.EndsWith('\\') || NotWebPages.Contains(Path.GetExtension(file)) ? null : SavedPages;
        }
        if (FromAddress(SitePart.Match(text).Value, longest) is not { } host) return null; // The path may have spaces in it.
        var path = PathOf(text);
        if (AiSearch(host, path, text) is { } helper) return helper;
        return path.Length > 200 ? host + path[..200] : host + path;
    }

    /// <summary>
    /// The AI helper that a search page is, or null. Google's AI Mode is a search with "udm=50" in its address, in every country,
    /// and DuckDuckGo's chat one with "ia=chat". That is all that is looked at here, and never the words searched for.
    /// </summary>
    private static string? AiSearch(string host, string path, string address)
    {
        bool Asks(string setting) => address.Split('#')[0].Split('?', 2) is [_, var question] && question.Split('&').Any(p => Uri.UnescapeDataString(p) == setting);
        bool At(string part) => RuleEngine.IsPathUnder(path, part);
        if (SearchWords.IsGoogle(host) ? At("/ai") || Asks("udm=50") : SearchWords.IsUnderGoogle(host) && Asks("udm=50")) return AiSites.GoogleAiMode;
        return IsUnder(host, "duckduckgo.com") && (At("/chat") || At("/aichat") || Asks("ia=chat")) ? AiSites.DuckAi : null;
    }

    /// <summary>
    /// True for text that <see cref="PageFromAddress"/> could have given. The path is already decoded, so it must not be
    /// worked out a second time.
    /// </summary>
    public static bool IsPage(string? page)
    {
        if (page is null || page.Length > 500) return false;
        var host = HostOf(page);
        return FromAddress(host) == host;
    }

    /// <summary>A rule's entry in its plain form: a site such as "bbc.co.uk", or part of one such as "bbc.co.uk/iplayer".</summary>
    public static string Key(string entry) => RuleEngine.NormalizeHost(entry) + PathOf(entry);

    /// <summary>One Google Site: "sites.google.com/view/name", or ".../school.org/name" for a school's own.</summary>
    /// <remarks>An address copied while signed in to several accounts starts with "u/0/", which says nothing about the site.</remarks>
    private static readonly Regex GoogleSite = new(@"^(https?://)?sites\.google\.com/(u/\d+/)?(?!u/\d+(?:[/?#]|$))([^/\\?#\s]+/[^/\\?#\s]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// The entry for an address a parent adds. Usually the whole site, but every Google Site belongs to someone else, so only
    /// that one is added. Null for the start of a Google Site's address without its name, which would cover many of them.
    /// </summary>
    public static string? ToAdd(string? address)
    {
        if (GoogleSite.Match(address?.Trim() ?? "") is { Success: true } site) return Key("sites.google.com/" + site.Groups[3].Value);
        // A part of a site that is an AI helper, such as Google's AI Mode, isn't the whole site either.
        if (PageFromAddress(address) is { } page && AiSites.Current.Find(page) is var (_, entry) && entry.Contains('/')) return entry;
        var host = FromAddress(address);
        return host == "sites.google.com" && PathOf(address!).Length > 0 ? null : host;
    }

    /// <summary>
    /// The length of the "https://" an address starts with, or 0. Browsers leave it out of the address bar, and another
    /// address can follow later on ("example.com/open?page=https://..."), which must not be taken for the start.
    /// </summary>
    internal static int SchemeLength(string address) => Scheme.Match(address).Length;
    private static readonly Regex Scheme = new(@"^[a-z][a-z0-9+.-]*://", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The site in "bbc.co.uk/iplayer".</summary>
    public static string HostOf(string page) => page.Split('/')[0];

    /// <summary>The path in an address without its last slash, or "" for a site's front page.</summary>
    private static string PathOf(string address)
    {
        address = address.Trim();
        address = address[SchemeLength(address)..];
        address = address.Split('?', '#')[0].Replace('\\', '/');
        var slash = address.IndexOf('/');
        return slash < 0 ? "" : Uri.UnescapeDataString(address[slash..]).TrimEnd('/');
    }

    private const string SavedPages = "saved-pages.local", ExtensionPages = "extension-pages.local";
    /// <summary>Pages from this PC itself, such as a web server running on it, or written inside their own address.</summary>
    public const string LocalPages = "local-pages.local";
    private static readonly Regex LocalPage = new(@"^(data:|(https?://)?(localhost|\[[0-9a-f:.]+\])([:/?#]|$))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex SitePart = new(@"^([a-z][a-z0-9+.-]*://)?[^/\\?#]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ExtensionPage = new(@"^(chrome-|edge-|moz-)?extension://([^/?#]*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex LocalFile = new(@"^(file:|/?[a-z]:[/\\]|\\\\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    /// <summary>Files a browser only shows. Anything else could be a web page.</summary>
    private static readonly HashSet<string> NotWebPages = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".txt", ".csv", ".log", ".md", ".json", ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".avif", ".ico",
        ".mp3", ".m4a", ".wav", ".ogg", ".flac", ".mp4", ".webm", ".mov",
    };

    /// <summary>True for pages that don't come from the web, which the browser's own lists can't block one kind of.</summary>
    public static bool IsOnThisPc(string page) => page is SavedPages or LocalPages || IsInExtension(page);

    /// <summary>True for a page inside a browser extension. Each extension is a site of its own, under one name for them all.</summary>
    public static bool IsInExtension(string page) => IsUnder(HostOf(page), ExtensionPages);

    /// <summary>The extension's id in such a page or site, or null.</summary>
    public static string? ExtensionId(string page) =>
        IsInExtension(page) && page.Split('.')[0] is var id && IsExtensionId(id) ? id : null;

    /// <summary>Browsers give every extension an id of 32 letters from a to p.</summary>
    public static bool IsExtensionId(string id) => id.Length == 32 && id.All(c => c is >= 'a' and <= 'p');

    /// <summary>What to call a site on no list.</summary>
    public static string Display(string site) => site switch
    {
        SavedPages => "Web pages saved on this PC",
        ExtensionPages => "Pages inside browser extensions",
        LocalPages => "Pages with no website (on this PC)",
        _ when site.Contains('/') && AiSites.Current.Find(site) is var (helper, entry) && entry == site => helper.Name,
        _ when ExtensionId(site) is { } id => BrowserExtensions.NameOf(id) is { } name ? $"{name} (browser extension)" : $"Browser extension {id[..6]}…",
        _ => site,
    };

    internal static bool IsEnding(string[] labels) =>
        labels.Length == 2 && labels[1].Length == 2 && CountrySecondLevel.Contains(labels[0]);

    /// <summary>The whole site a host belongs to: "m.example.co.uk" gives "example.co.uk".</summary>
    public static string MainSite(string host)
    {
        var labels = host.Split('.');
        if (labels.Length <= 2 || labels.All(l => l.All(char.IsAsciiDigit))) return host;
        var keep = IsEnding(labels[^2..]) ? (labels[^2] == "sch" ? 4 : 3) : 2; // school.county.sch.uk
        if (SharedHosts.Contains(string.Join('.', labels[^2..]))) keep = 3;
        return string.Join('.', labels[^Math.Min(keep, labels.Length)..]);
    }

    /// <summary>Somebody's own website at an address many people have one at, e.g. "sam.github.io".</summary>
    public static bool IsPersonalPage(string host) => host.Split('.') is { Length: >= 2 } labels && SharedHosts.Contains(string.Join('.', labels[^2..]));

    /// <summary>True when <paramref name="host"/> is the domain itself or a subdomain of it.</summary>
    public static bool IsUnder(string host, string domain) =>
        host == domain || host.EndsWith("." + domain, StringComparison.Ordinal);

    // ---------- Ids for sites on no list ----------

    private const string Prefix = "site:";

    /// <summary>The id used to ask for, or unlock, one site that is on no list, e.g. "site:example.com".</summary>
    public static string IdFor(string site) => Prefix + site;

    /// <summary>The site in such an id, or null for any other id.</summary>
    public static string? FromId(string? id) =>
        id is not null && id.StartsWith(Prefix, StringComparison.Ordinal) && id[Prefix.Length..] is var site
        && (FromAddress(site) == site || AiSites.Current.Sites.Contains(site)) ? site : null;
}
