namespace FocusGuard.Core;

/// <summary>What a parent is told about "Stop blocked apps from opening" (see <see cref="AppRules"/>).</summary>
public static class AppRulesWords
{
    /// <summary>For the alert and Activity when Windows has been set to refuse FocusGuard's own programs.</summary>
    public const string OwnRefusedTitle = "Windows is set to block FocusGuard";

    public const string OwnRefused = "Windows on this PC has app rules that refuse FocusGuard's own programs, so its icon and windows may not open. " +
        "Someone with an administrator account set them. To remove them, open Local Security Policy in Windows, then Application Control Policies, AppLocker, and delete the rules that name FocusGuard.";

    public const string Title = "Stop blocked apps from opening";

    /// <summary>In Activity, when a PC that gets beta versions has the setting turned on for it.</summary>
    public const string OnWithBeta = "Turned on by FocusGuard, because this PC gets beta versions. It can be turned off under Rules for apps.";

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
