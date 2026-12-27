namespace FocusGuard.Core;

/// <summary>What a parent is told about "Stop blocked apps from opening" (see <see cref="AppRules"/>).</summary>
public static class AppRulesWords
{
    /// <summary>For the alert and Activity when Windows has been set to refuse FocusGuard's own programs.</summary>
    public const string OwnRefusedTitle = "Windows is set to block FocusGuard";

    private const string ByHand = "To clear them, open Local Security Policy in Windows, then Application Control Policies, right-click AppLocker and choose Clear Policy.";

    public const string OwnRefused = "Windows on this PC has app rules that refuse FocusGuard's own programs, so its icon and windows may not open. " +
        "Someone with an administrator account set them. ";

    /// <summary>Rules that came from a work or school network, which FocusGuard leaves as they are.</summary>
    public const string OwnRefusedByNetwork = OwnRefused + "This PC belongs to a work or school network, so FocusGuard has left them as they are.";

    /// <summary>When they keep coming back, or Windows doesn't let FocusGuard take them out.</summary>
    public const string OwnRefusedStill = OwnRefused + "FocusGuard couldn't keep them out, so they are still there. " + ByHand;

    /// <summary>Rules that refuse nothing by name, but allow only other programs.</summary>
    public const string OwnLeftOut = "Windows on this PC has app rules that only let listed programs start, and FocusGuard's own programs aren't among them, so its icon and windows may not open. " +
        "Someone with an administrator account set them. " + ByHand;

    /// <summary>Some rules couldn't be read, or couldn't be taken out.</summary>
    public const string OwnCannotTell = "Windows on this PC has app rules that FocusGuard can't read or can't change, so it can't be sure they leave its own programs alone. " +
        "Someone with an administrator account set them. " + ByHand;

    /// <summary>Windows itself said it refused one of them.</summary>
    public static string OwnStartRefused(string file) =>
        $"Windows refused to start {file}, one of FocusGuard's own programs, so its icon and windows may not open. App rules on this PC are stopping it. " + ByHand;

    /// <summary>Each time FocusGuard takes such rules out again.</summary>
    public static string OwnRemoved(int rules, bool forGood, bool othersLeft) =>
        $"FocusGuard removed {(rules == 1 ? "an app rule" : $"{rules} app rules")} from Windows that refused FocusGuard's own programs. Someone with an administrator account on this PC set {(rules == 1 ? "it" : "them")}." +
        (forGood ? "" : " Windows may put them back, because FocusGuard couldn't change where this PC keeps its own policy.") +
        (othersLeft ? " Other app rules are still set on this PC. While they are, Windows only starts what they allow, and FocusGuard closes blocked apps instead of stopping them opening. " + ByHand : "");

    public const string Title = "Stop blocked apps from opening";

    /// <summary>In Activity, when FocusGuard turns the setting on for a PC where nobody has chosen.</summary>
    public const string OnByItself = "Turned on by FocusGuard. Once FocusGuard has closed a blocked app, Windows itself won't open it until it is allowed again. It can be turned off under Rules for apps.";

    public const string Hint = "When FocusGuard closes an app because it isn't allowed now, Windows itself then refuses to open it again until it is allowed. " +
        "This still works if something stops FocusGuard closing apps. Apps on no list are closed as before.";

    public const string Others = "This PC already has app rules of its own, from work, school or someone who set them. FocusGuard leaves those alone and closes blocked apps as before.";

    public const string NotObeyed = "Windows on this PC didn't refuse an app it was asked to, so FocusGuard has taken its list back and closes blocked apps as before. It tries again tomorrow.";

    public const string OthersAppeared = "App rules that aren't FocusGuard's appeared on this PC, so FocusGuard took its own list back and closes blocked apps as before. Check who set them.";

    public const string Trouble = "FocusGuard couldn't give Windows its list just now. Blocked apps are closed as before, and it tries again later.";

    public const string Changed = "The list FocusGuard gave Windows of apps not to open was changed or removed by someone else. FocusGuard put it back. Blocked apps are still closed.";

    public const string ServiceStopped = "The part of Windows that applies app rules (Application Identity) isn't running, so Windows isn't refusing blocked apps. FocusGuard started it again. Blocked apps are still closed.";

    public const string ServiceCantStart = "The part of Windows that applies app rules (Application Identity) isn't running and FocusGuard couldn't start it, so Windows isn't refusing blocked apps. Blocked apps are still closed.";

    public const string ServiceDown = "On, but not working: the part of Windows that applies app rules (Application Identity) isn't running and FocusGuard couldn't start it. Blocked apps are closed as before.";

    public static string Working(IReadOnlyList<string> names) => names.Count switch
    {
        0 => "On. Windows isn't refusing anything at the moment.",
        <= 4 => $"On. Windows won't open: {string.Join(", ", names)}.",
        _ => $"On. Windows won't open {names.Count} apps, {string.Join(", ", names.Take(3))} among them.",
    };
}
