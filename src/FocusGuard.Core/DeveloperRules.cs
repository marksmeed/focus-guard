namespace FocusGuard.Core;

/// <summary>
/// Rules made before FocusGuard told individual developers apart name the organisation that all their certificates share.
/// Each is tied once to the developer who signed the program that is there now.
/// </summary>
public static class DeveloperRules
{
    private const string Company = "O=";

    public static bool IsDue(LimiterConfig config) => !config.DevelopersTold && config.Rules.Any(NamesShared);

    /// <summary>
    /// The settings with those rules changed, and the names of the programs. A rule stays as it is, and so matches nothing, when
    /// its program is gone, isn't validly signed by an individual developer, or has copies by more than one.
    /// </summary>
    /// <param name="seen">Programs seen on this PC, for rules whose folder isn't written out in full.</param>
    /// <param name="publisherOf">The signer's certificate subject for a program, or null when it isn't there or isn't validly signed.</param>
    public static (LimiterConfig Config, List<string> Names) Tie(LimiterConfig config, IReadOnlyCollection<string> seen, Func<string, string?> publisherOf)
    {
        var names = new List<string>();
        if (!IsDue(config)) return (config, names);
        Rule Tied(Rule rule)
        {
            if (rule.Replaced is { } before) rule = rule with { Replaced = Tied(before) };
            if (!IsShared(rule) || DeveloperOf(rule, seen, publisherOf) is not { } developer) return rule;
            names.Add(rule.Name);
            return rule with { SignedBy = WithoutShared(rule.SignedBy).Append(Company + developer).ToList() };
        }
        var rules = config.Rules.Select(Tied).ToList();
        return (config with { Rules = rules, DevelopersTold = true }, names.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    /// <summary>The makers on a rule, without the organisation that individual developers share.</summary>
    internal static List<string> WithoutShared(List<string> signedBy) => signedBy.Any(IsShared) ? signedBy.Where(s => !IsShared(s)).ToList() : signedBy;

    private static string? DeveloperOf(Rule rule, IReadOnlyCollection<string> seen, Func<string, string?> publisherOf)
    {
        // The program the rule was made for comes first. Copies further down, or in a folder only partly named, count when it isn't there.
        var own = rule.Folders.Select(AppFolders.Expand).OfType<string>().Where(f => f.Length > 2 && f[1] == ':')
            .SelectMany(f => rule.ExeNames.Select(e => f.TrimEnd('\\') + "\\" + e));
        var others = seen.Where(p => rule.ExeNames.Contains(new AppInfo(p).ExeName, StringComparer.OrdinalIgnoreCase) && AppFolders.Matches(rule, p));
        foreach (var paths in new[] { own, others })
        {
            var developers = paths.Select(publisherOf).Where(Signers.IsDeveloper).Select(Signers.Organisation).Distinct().ToList();
            if (developers.Count > 0) return developers is [{ } one] ? one : null;
        }
        return null;
    }

    private static bool NamesShared(Rule rule) => IsShared(rule) || (rule.Replaced is { } before && NamesShared(before));

    private static bool IsShared(Rule rule) => rule.Kind == RuleKind.App && rule.SignedBy.Any(IsShared);

    private static bool IsShared(string entry) => entry.StartsWith(Company, StringComparison.OrdinalIgnoreCase) && Signers.IsShared(entry[Company.Length..].Trim('"'));
}
