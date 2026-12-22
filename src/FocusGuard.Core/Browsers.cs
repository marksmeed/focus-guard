namespace FocusGuard.Core;

/// <summary>Which browsers the website rules work in.</summary>
public static class Browsers
{
    /// <summary>Browsers that take the rules as policies, with their registry key under SOFTWARE\Policies.</summary>
    public static IReadOnlyList<(string ExeName, string PolicyKey)> Controlled { get; } = new[]
    {
        ("chrome.exe", @"Google\Chrome"),
        ("msedge.exe", @"Microsoft\Edge"),
        ("brave.exe", @"BraveSoftware\Brave"),
    };

    /// <summary>
    /// Every place the rules are written, under SOFTWARE\Policies. Other builds of Chrome read
    /// their own.
    /// </summary>
    public static IReadOnlyList<string> PolicyKeys { get; } =
        Controlled.Select(b => b.PolicyKey).Append("Chromium").Append(@"Google\Chrome for Testing").ToList();

    /// <summary>The setting that turns off a browser's own game: Edge has a surfing game, the others Chrome's dinosaur.</summary>
    public static string GameSetting(string policyKey) => policyKey == @"Microsoft\Edge" ? "AllowSurfGame" : "AllowDinosaurEasterEgg";

    private static readonly HashSet<string> Others = new(StringComparer.OrdinalIgnoreCase)
    {
        "firefox.exe", "opera.exe", "vivaldi.exe", "chromium.exe", "librewolf.exe", "waterfox.exe", "floorp.exe", "zen.exe", "palemoon.exe",
        "seamonkey.exe", "duckduckgo.exe", "arc.exe", "thorium.exe", "iexplore.exe", "maxthon.exe", "ucbrowser.exe", "browser.exe",
        "torbrowser.exe", "epic.exe", "iridium.exe", "whale.exe", "360chrome.exe", "min.exe", "falkon.exe", "comet.exe",
    };

    /// <summary>A browser that would ignore the website rules.</summary>
    public static bool IsUncontrolled(string exeName) => Others.Contains(exeName);

    public static bool IsControlled(string exeName) => Controlled.Any(b => string.Equals(b.ExeName, exeName, StringComparison.OrdinalIgnoreCase));
}
