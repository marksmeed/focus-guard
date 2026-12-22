using System.Text.RegularExpressions;

namespace FocusGuard.Core;

/// <summary>What a browser tab's title says about the page in it.</summary>
public static class PageTitles
{
    private static readonly string[] Separators = { " - ", " | ", " – ", " — ", " · " };

    /// <summary>
    /// What browsers add to a tab's name for screen readers, e.g. "example.com - Network error" for a blocked page or
    /// "Song - YouTube - Audio playing - Memory usage - 90 MB".
    /// </summary>
    private static readonly Regex Extras = new(
        @"( - (Network error|Crashed|Audio playing|Audio muted|Memory usage\b.*|Inactive tab\b.*|Part of (unnamed )?group\b.*|Pinned|Playing in picture-in-picture))+$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string PageTitle(string tabName) => Extras.Replace(tabName.Trim(), "");

    /// <summary>True when the browser itself says the page in this tab failed to load.</summary>
    public static bool SaysFailed(string tabName) => tabName.Contains(" - Network error", StringComparison.OrdinalIgnoreCase);

    /// <summary>True for a tab that is playing sound, or whose video is in a pop-out.</summary>
    public static bool IsPlaying(string tabName) =>
        tabName.Contains(" - Audio playing", StringComparison.OrdinalIgnoreCase) || tabName.Contains(" - Playing in picture-in-picture", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when the tab shows the browser's own "blocked" page: its title is just the site's name, where a real page
    /// has a title of its own.
    /// </summary>
    public static bool IsBlockedPage(string tabTitle, string host)
    {
        tabTitle = PageTitle(tabTitle);
        return IsJust(tabTitle, host) || IsJust(tabTitle, "www." + host);
    }

    /// <summary>The same, from a window's title, which ends with the browser's name.</summary>
    public static bool IsBlockedWindow(string windowTitle, string host) =>
        new[] { "Google Chrome", "Chromium", "Brave", "Microsoft" }.Any(b =>
            windowTitle.StartsWith($"{host} - {b}", StringComparison.OrdinalIgnoreCase) ||
            windowTitle.StartsWith($"www.{host} - {b}", StringComparison.OrdinalIgnoreCase)) || IsBlockedPage(windowTitle, host);

    private static bool IsJust(string title, string name) => title.Equals(name, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The part of a title that stays the same across a site's pages, e.g. "YouTube" in "Song name - YouTube".
    /// Null when it's too short to mean anything.
    /// </summary>
    public static string? SiteMark(string tabTitle)
    {
        tabTitle = PageTitle(tabTitle);
        var start = Separators.Select(s => tabTitle.LastIndexOf(s, StringComparison.Ordinal) is >= 0 and var i ? i + s.Length : 0).Max();
        var mark = tabTitle[start..].Trim();
        return mark.Length >= 4 ? mark : null;
    }

    /// <summary>Could a tab with this title belong to the site with that mark?</summary>
    public static bool HasMark(string tabTitle, string mark) =>
        tabTitle.Equals(mark, StringComparison.Ordinal) || tabTitle.StartsWith(mark + " - ", StringComparison.Ordinal) ||
        Separators.Any(s => tabTitle.EndsWith(s + mark, StringComparison.Ordinal) || tabTitle.Contains(s + mark + " - ", StringComparison.Ordinal));
}
