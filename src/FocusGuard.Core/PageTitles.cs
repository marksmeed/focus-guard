namespace FocusGuard.Core;

/// <summary>What a browser tab's title says about the page in it.</summary>
public static class PageTitles
{
    private static readonly string[] Separators = { " - ", " | ", " – ", " — ", " · " };

    /// <summary>
    /// True when the tab shows the browser's own "blocked" page: its title is just the site's name, where a real page
    /// has a title of its own.
    /// </summary>
    public static bool IsBlockedPage(string tabTitle, string host)
    {
        tabTitle = tabTitle.Trim();
        return IsJust(tabTitle, host) || IsJust(tabTitle, "www." + host);
    }

    /// <summary>The same, from a window's title, which ends with the browser's name.</summary>
    public static bool IsBlockedWindow(string windowTitle, string host) =>
        new[] { "Google Chrome", "Chromium", "Brave", "Microsoft" }.Any(b =>
            windowTitle.StartsWith($"{host} - {b}", StringComparison.OrdinalIgnoreCase) ||
            windowTitle.StartsWith($"www.{host} - {b}", StringComparison.OrdinalIgnoreCase)) || IsBlockedPage(windowTitle, host);

    // Chrome may add " - Memory usage - 90 MB" and similar to a tab's name.
    private static bool IsJust(string title, string name) =>
        title.Equals(name, StringComparison.OrdinalIgnoreCase) || title.StartsWith(name + " - Memory usage", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The part of a title that stays the same across a site's pages, e.g. "YouTube" in "Song name - YouTube".
    /// Null when it's too short to mean anything.
    /// </summary>
    public static string? SiteMark(string tabTitle)
    {
        var usage = tabTitle.IndexOf(" - Memory usage", StringComparison.OrdinalIgnoreCase);
        if (usage >= 0) tabTitle = tabTitle[..usage];
        var start = Separators.Select(s => tabTitle.LastIndexOf(s, StringComparison.Ordinal) is >= 0 and var i ? i + s.Length : 0).Max();
        var mark = tabTitle[start..].Trim();
        return mark.Length >= 4 ? mark : null;
    }

    /// <summary>Could a tab with this title belong to the site with that mark?</summary>
    public static bool HasMark(string tabTitle, string mark) =>
        tabTitle.Equals(mark, StringComparison.Ordinal) || tabTitle.StartsWith(mark + " - ", StringComparison.Ordinal) ||
        Separators.Any(s => tabTitle.EndsWith(s + mark, StringComparison.Ordinal) || tabTitle.Contains(s + mark + " - ", StringComparison.Ordinal));
}
