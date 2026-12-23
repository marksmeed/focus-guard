namespace FocusGuard.Core;

/// <summary>
/// Several rules can be one app to a parent: each copy, version folder or helper of a program gets its own rule.
/// Lists that a parent picks from show one line for them, and picking it covers them all.
/// </summary>
public static class SameApp
{
    /// <summary>
    /// What a rule has in common with others of the same app, beyond the name, or null when only the name would say so.
    /// Only things a program can't give itself count: the maker that signed it, Windows' protected Store package,
    /// or FocusGuard's own list of AI helpers, which is matched that way too.
    /// </summary>
    public static string? Key(Rule rule)
    {
        if (rule.Kind != RuleKind.App) return null;
        if (rule.FollowsAiHelpers) return "ai";
        if (rule.SignedBy.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) is { } signer) return "signed:" + signer.Trim().ToLowerInvariant();
        if (rule.PathContains.Select(StorePublisher).FirstOrDefault(p => p is not null) is { } publisher) return "store:" + publisher;
        return null;
    }

    /// <summary>The name to show. A name that is only the program's file name, such as "WhatsApp.Root", loses what follows the first dot.</summary>
    public static string Name(Rule rule)
    {
        var name = rule.Name.Trim();
        if (rule.Kind != RuleKind.App || name.Contains(' ') || name.IndexOf('.') is not (> 0 and var dot)) return name;
        var isFileName = rule.ExeNames.Any(e => string.Equals(Path.GetFileNameWithoutExtension(e), name, StringComparison.OrdinalIgnoreCase));
        return isFileName ? name[..dot] : name;
    }

    /// <summary>One line per app: rules with the same name and the same <see cref="Key"/> together, every other rule on its own.</summary>
    public static List<(string Name, List<string> Ids)> Lines(IEnumerable<RuleSummary> rules) =>
        rules.GroupBy(r => (Name: r.Name.ToLowerInvariant(), Same: r.Same ?? "rule:" + r.Id))
            .Select(g => (g.First().Name, g.Select(r => r.Id).ToList()))
            .ToList();

    // The publisher part of a Store package folder, as in "\WindowsApps\Claude_1.0.0.0_x64__pzs8sxrjxfjjc\".
    private static string? StorePublisher(string path)
    {
        var at = path.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase);
        if (at < 0) return null;
        var package = path[(at + "\\WindowsApps\\".Length)..].Split('\\')[0];
        var publisher = package.Split('_').Last();
        return package.Contains('_') && publisher.Length == 13 && publisher.All(char.IsLetterOrDigit) ? publisher.ToLowerInvariant() : null;
    }
}
