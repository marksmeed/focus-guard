using System.Text.RegularExpressions;

namespace FocusGuard.Core;

/// <summary>
/// The background parts that come with an app, such as Firefox's crash helper and updater. Nobody opens them, so the child
/// isn't told when one is closed, and a crash helper or updater may be open whenever its app may.
/// What a file says it is only counts when its maker signed it: the child may be an administrator, who can give any file any
/// name and put it in any folder.
/// </summary>
public static class AppParts
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly Regex CrashOrUpdate = new(
        @"(?<![a-z])crash[ _-]?(helper|report|handler|pad|processor|sender)|(?<![a-z])(auto[ _-]?)?updater(?![a-z])|(?<![a-z_])[a-z]*_?auto[ _-]?update(?![a-z])|(?<![a-z])update[ _-]?(service|helper|agent|checker|notifier)(?![a-z])", Options);

    private static readonly Regex Notifications = new(@"notification|notifier", Options);

    /// <summary>Windows starts this part of App Installer when a program asks it for updates.</summary>
    private static readonly Regex InstallHelper = new(@"^WindowsPackageManagerServer(\.exe)?$", Options);

    /// <summary>True for a signed background part of an app, one people don't open: a crash helper, an updater, what shows its notifications, or App Installer's helper.</summary>
    /// <param name="details">The file's own details (see <see cref="ProgramFacts"/>).</param>
    public static bool IsPart(string path, string? publisher, string details) => Says(path, publisher, details, CrashOrUpdate) || Says(path, publisher, details, Notifications) || Says(path, publisher, details, InstallHelper);

    /// <summary>
    /// What the details alone say, before the signature is read: that reads the whole file, and closing other programs waits for it.
    /// </summary>
    public static bool MayBePart(string path, string details) => IsPart(path, "", details);

    /// <summary>
    /// The rule of the app that a crash helper or updater comes with, or null when it isn't one or its app has no rule. The
    /// app's program must be in the same folder, or up to two above it, and be signed by the same company.
    /// </summary>
    /// <param name="publisherOf">The signer's certificate subject for a program, or null when it isn't there or isn't validly signed.</param>
    /// <param name="ruleFor">The rule a program matches.</param>
    public static Rule? AppRule(string path, string? publisher, string details, IReadOnlyCollection<Rule> rules, Func<string, string?> publisherOf, Func<string, Rule?> ruleFor)
    {
        if (!Says(path, publisher, details, CrashOrUpdate) || Signers.Organisation(publisher) is not { } company) return null;
        path = path.Replace('/', '\\');
        var folder = path;
        for (var up = 0; up < 3; up++)
        {
            var cut = folder.LastIndexOf('\\');
            if (cut < 3) return null; // The top of a drive isn't an app's folder.
            folder = folder[..cut];
            foreach (var rule in rules.Where(r => r.Kind == RuleKind.App))
                foreach (var exe in rule.ExeNames)
                {
                    var app = folder + "\\" + exe;
                    if (exe.Length == 0 || exe.Contains('\\') || string.Equals(app, path, StringComparison.OrdinalIgnoreCase) || !AppFolders.Matches(rule, app)) continue;
                    if (Signers.IsBy(publisherOf(app), company) && ruleFor(app)?.Id == rule.Id) return rule;
                }
        }
        return null;
    }

    private static bool Says(string path, string? publisher, string details, Regex what)
    {
        if (publisher is null || Browsers.IsUncontrolled(new AppInfo(path).ExeName) || Browsers.IsControlled(new AppInfo(path).ExeName)) return false;
        // Description | product | original file name | internal name. Not the product, which an app's main program has too.
        var parts = details.Split(" | ");
        return parts.Where((_, i) => i != 1).Any(what.IsMatch);
    }
}
