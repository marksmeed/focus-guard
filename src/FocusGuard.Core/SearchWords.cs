using System.Text.RegularExpressions;

namespace FocusGuard.Core;

/// <summary>Words searched for on a page that is open. <paramref name="Page"/> is as <see cref="SiteNames.PageFromAddress"/> gives it.</summary>
public sealed record SiteSearch(string Page, string Words);

/// <summary>
/// The words typed into Google, Bing or YouTube, read from the address of the results. Everything else in an address can
/// hold private things (names, sign-in codes), so nothing but these words is ever taken, and only from these sites.
/// </summary>
public static class SearchWords
{
    private const int MaxLength = 200;

    internal static bool IsGoogle(string host) => Google.IsMatch(host);

    /// <summary>A part of Google with a name of its own, such as images.google.com.</summary>
    internal static bool IsUnderGoogle(string host) => host.IndexOf(".google.", StringComparison.Ordinal) is >= 0 and var at && IsGoogle(host[(at + 1)..]);

    private static readonly Regex Google = new(@"^google\.(com|[a-z]{2}|(co|com)\.[a-z]{2})$", RegexOptions.CultureInvariant);

    public static SiteSearch? FromAddress(string? address)
    {
        address = address?.Trim() ?? "";
        if (address.StartsWith("view-source:", StringComparison.OrdinalIgnoreCase)) address = address["view-source:".Length..];
        if (SiteNames.PageFromAddress(address) is not { } page) return null;
        var host = SiteNames.HostOf(page);
        if (host.StartsWith("www.", StringComparison.Ordinal)) host = host[4..];
        var rest = address[SiteNames.SchemeLength(address)..];
        rest = rest.Split('#')[0];
        var question = rest.IndexOf('?');
        var slash = rest.IndexOf('/');
        if (slash < 0 || question < slash) return null;
        var path = rest[slash..question].TrimEnd('/').ToLowerInvariant();
        var name = Google.IsMatch(host) && path == "/search" ? "q"
            : host == "bing.com" && path is "/search" or "/images/search" or "/videos/search" ? "q"
            : host is "youtube.com" or "m.youtube.com" && path == "/results" ? "search_query"
            : null;
        if (name is null) return null;
        var value = rest[(question + 1)..].Split('&').FirstOrDefault(p => p.StartsWith(name + "=", StringComparison.Ordinal));
        if (value is null || Clean(Uri.UnescapeDataString(value[(name.Length + 1)..].Replace('+', ' '))) is not { Length: > 0 } words) return null;
        return new SiteSearch(page, words);
    }

    /// <summary>One line of a sensible length.</summary>
    public static string Clean(string words)
    {
        var line = string.Join(' ', new string(words.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= MaxLength ? line : line[..MaxLength];
    }
}
