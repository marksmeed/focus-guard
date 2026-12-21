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
        "herokuapp.com", "onrender.com", "surge.sh", "gitlab.io", "google.com", "translate.goog",
    };

    private static readonly Regex Valid = new(@"^(?=.{4,253}$)([a-z0-9_]([a-z0-9_-]{0,61}[a-z0-9])?\.)+[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])$", RegexOptions.CultureInvariant);

    /// <summary>
    /// The site name in an address, e.g. "youtube.com" from "https://www.youtube.com/watch?v=1", or null when the text
    /// isn't a website address (a search, a browser page, a file, or a whole ending such as "co.uk").
    /// </summary>
    public static string? FromAddress(string? text)
    {
        text = text?.Trim() ?? "";
        if (text.Length is 0 or > 4096 || text.Any(char.IsWhiteSpace)) return null;
        if (text.StartsWith("view-source:", StringComparison.OrdinalIgnoreCase)) text = text["view-source:".Length..];
        var scheme = text.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0 && text[..scheme].ToLowerInvariant() is not ("http" or "https")) return null;
        var host = RuleEngine.NormalizeHost(text);
        if (!host.All(char.IsAscii))
        {
            try { host = new IdnMapping().GetAscii(host); }
            catch (ArgumentException) { return null; }
        }
        return Valid.IsMatch(host) && !(IsEnding(host.Split('.')) && !RealSites.Contains(host)) ? host : null;
    }

    private static bool IsEnding(string[] labels) =>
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

    /// <summary>True when <paramref name="host"/> is the domain itself or a subdomain of it.</summary>
    public static bool IsUnder(string host, string domain) =>
        host == domain || host.EndsWith("." + domain, StringComparison.Ordinal);

    // ---------- Ids for sites on no list ----------

    private const string Prefix = "site:";

    /// <summary>The id used to ask for, or unlock, one site that is on no list, e.g. "site:example.com".</summary>
    public static string IdFor(string site) => Prefix + site;

    /// <summary>The site in such an id, or null for any other id.</summary>
    public static string? FromId(string? id) =>
        id is not null && id.StartsWith(Prefix, StringComparison.Ordinal) && FromAddress(id[Prefix.Length..]) is { } site
        && id == Prefix + site ? site : null;
}
