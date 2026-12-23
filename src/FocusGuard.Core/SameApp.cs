using System.Text.RegularExpressions;

namespace FocusGuard.Core;

/// <summary>
/// Several rules can be one app to a parent: each copy, version folder or helper of a program gets its own rule.
/// Lists that a parent picks from show one line for them, and unlocking one unlocks them all.
/// </summary>
public static class SameApp
{
    /// <summary>
    /// What a rule has in common with others of the same app, beyond the name, or null when only the name would say so.
    /// FocusGuard's own AI helper rules already go together. Otherwise only things a program can't give itself count:
    /// Windows' protected Store folder, or the maker that signed it (from the rule, or from its copies on this PC).
    /// </summary>
    /// <param name="signerOfCopies">Who signed every copy of the program this rule matched, when they all agree.</param>
    public static string? Key(Rule rule, string? signerOfCopies = null)
    {
        if (rule.Kind != RuleKind.App) return null;
        // An unsigned one is on that list by its file name, but it already follows the AI helpers' choice, so nothing is added.
        if (rule.FollowsAiHelpers) return "ai";
        if (StorePackage(rule) is { } package) return "store:" + package;
        var signer = signerOfCopies ?? rule.SignedBy.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
        return Maker(signer) is { } maker ? "signed:" + maker : null;
    }

    /// <summary>The name to show. A name that is only the file name of a ".Root" program, such as "WhatsApp.Root", loses that part.</summary>
    public static string Name(Rule rule)
    {
        var name = rule.Name.Trim();
        const string root = ".Root";
        if (rule.Kind != RuleKind.App || !name.EndsWith(root, StringComparison.OrdinalIgnoreCase) || name.Length == root.Length) return name;
        var isFileName = rule.ExeNames.Any(e => string.Equals(Path.GetFileNameWithoutExtension(e), name, StringComparison.OrdinalIgnoreCase));
        return isFileName ? name[..^root.Length] : name;
    }

    /// <summary>One line per app: rules with the same name and the same <see cref="Key"/> together, every other rule on its own.</summary>
    public static List<(string Name, List<string> Ids)> Lines(IEnumerable<RuleSummary> rules) =>
        rules.GroupBy(r => (Name: r.Name.ToLowerInvariant(), Same: r.Same ?? "rule:" + r.Id))
            .Select(g => (g.First().Name, g.Select(r => r.Id).ToList()))
            .ToList();

    /// <summary>
    /// The Store package a rule is for, by name, such as "5319275a.whatsappdesktop". Only Windows' protected folder counts,
    /// written out in full, or in FocusGuard's own short form "\WindowsApps\name_" that it gives Store apps it sorts.
    /// </summary>
    public static string? StorePackage(Rule rule)
    {
        var protectedRoot = (AppFolders.Expand("%ProgramFiles%") ?? "").TrimEnd('\\') + "\\WindowsApps\\";
        foreach (var entry in rule.Folders.Concat(rule.PathContains))
        {
            var path = entry.Replace('/', '\\');
            var start = path.StartsWith(protectedRoot, StringComparison.OrdinalIgnoreCase) && protectedRoot.Length > "\\WindowsApps\\".Length ? protectedRoot.Length
                : rule.PathContains.Contains(entry) && path.StartsWith("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) ? "\\WindowsApps\\".Length
                : -1;
            if (start < 0) continue;
            var package = path[start..].Split('\\')[0];
            if (package.IndexOf('_') is > 0 and var cut) return package[..cut].ToLowerInvariant();
        }
        return null;
    }

    // The organisation in a signer, as in "O=Anthropic, PBC" or "CN=Anthropic, PBC, O=Anthropic, PBC, L=San Francisco, C=US".
    private static readonly Regex Organisation = new(@"(?:^|,\s*)O=(""[^""]*""|.*?)(?=,\s*[A-Z]{1,6}=|$)", RegexOptions.IgnoreCase);

    private static string? Maker(string? signer)
    {
        if (string.IsNullOrWhiteSpace(signer)) return null;
        var found = Organisation.Match(signer);
        var maker = (found.Success ? found.Groups[1].Value : signer).Trim().Trim('"').Trim();
        return maker.Length == 0 ? null : maker.ToLowerInvariant();
    }
}
