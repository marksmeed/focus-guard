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

    /// <summary>The settings that turn off the AI helpers built into a browser, with the value that means off.</summary>
    public static IReadOnlyList<(string Name, int Off)> AiSettings(string policyKey) => policyKey switch
    {
        @"Microsoft\Edge" => EdgeAi,
        @"BraveSoftware\Brave" => BraveAi,
        _ => ChromeAi,
    };

    private static readonly (string, int)[] ChromeAi = { ("GeminiSettings", 1), ("AIModeSettings", 1), ("SearchContentSharingSettings", 1), ("ThirdPartyAiChatSettings", 1), ("HelpMeWriteSettings", 2) };
    private static readonly (string, int)[] EdgeAi = { ("HubsSidebarEnabled", 0) };
    private static readonly (string, int)[] BraveAi = { ("BraveAIChatEnabled", 0) };

    private static readonly HashSet<string> Others = new(StringComparer.OrdinalIgnoreCase)
    {
        "firefox.exe", "opera.exe", "vivaldi.exe", "chromium.exe", "librewolf.exe", "waterfox.exe", "floorp.exe", "zen.exe", "palemoon.exe",
        "seamonkey.exe", "duckduckgo.exe", "arc.exe", "thorium.exe", "iexplore.exe", "maxthon.exe", "ucbrowser.exe", "browser.exe",
        "torbrowser.exe", "epic.exe", "iridium.exe", "whale.exe", "360chrome.exe", "min.exe", "falkon.exe", "comet.exe",
        "operagx.exe", "mullvadbrowser.exe", "basilisk.exe", "icecat.exe", "k-meleon.exe", "slimjet.exe", "dragon.exe", "icedragon.exe",
        "avastbrowser.exe", "avgbrowser.exe", "ccleanerbrowser.exe", "wavebrowser.exe", "wavebox.exe", "sidekick.exe", "ghostbrowser.exe",
        "qutebrowser.exe", "midori.exe", "otter-browser.exe", "puffin.exe", "lunascape.exe", "iron.exe", "qqbrowser.exe",
        "sogouexplorer.exe", "cryptotabbrowser.exe", "r3dfox.exe", "safari.exe",
    };

    /// <summary>A browser that would ignore the website rules.</summary>
    public static bool IsUncontrolled(string exeName) => Others.Contains(exeName);

    /// <summary>
    /// Website rules work in it. In Firefox too, once FocusGuard has its extension, but it stays one of the browsers that are blocked
    /// until a parent allows them: an update must not open it by itself.
    /// </summary>
    public static bool HasRules(string exeName) => IsControlled(exeName) || (FirefoxRules.Ready && FirefoxRules.IsFirefox(exeName));

    /// <summary>The browsers the rules work in, as a parent reads it.</summary>
    public static string Named => FirefoxRules.Ready ? "Chrome, Edge, Brave and Firefox" : "Chrome, Edge and Brave";

    /// <summary>The names of such browsers that a parent has listed and not blocked, so website rules don't reach everywhere.</summary>
    public static List<string> AllowedOthers(IEnumerable<SeenApp> apps) =>
        apps.Where(a => a.RuleId is not null && a.Group != Group.Blocked && IsUncontrolled(a.ExeName) && !HasRules(a.ExeName)).Select(a => a.DisplayName).Distinct().Order(StringComparer.Ordinal).ToList();

    public static bool IsControlled(string exeName) => Controlled.Any(b => string.Equals(b.ExeName, exeName, StringComparison.OrdinalIgnoreCase));
}
