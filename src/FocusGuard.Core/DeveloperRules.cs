namespace FocusGuard.Core;

/// <summary>
/// Moves older rules for individual developers' programs over to the developer's own name, once.
/// </summary>
public static class DeveloperRules
{
    private const string Company = "O=";

    public static bool IsDue(LimiterConfig config) => !config.DevelopersTold && config.Rules.Any(NamesShared);

    /// <summary>
    /// The settings with those rules changed, and the names of the programs. A rule stays as it is, and so matches nothing, when
    /// its program is gone, isn't validly signed by an individual developer, or has copies by more than one. A parent has to
    /// choose those again.
    /// </summary>
    /// <param name="seen">Programs seen on this PC, for rules whose folder isn't written out in full.</param>
    /// <param name="publisherOf">The signer's certificate subject for a program, or null when it isn't there or isn't validly signed.</param>
    public static (LimiterConfig Config, List<string> Names, List<string> ToChoose) Tie(LimiterConfig config, IReadOnlyCollection<string> seen, Func<string, string?> publisherOf)
    {
        var (names, toChoose) = (new List<string>(), new List<string>());
        if (!IsDue(config)) return (config, names, toChoose);
        Rule Tied(Rule rule)
        {
            if (rule.Replaced is { } before) rule = rule with { Replaced = Tied(before) };
            if (!IsShared(rule)) return rule;
            var developer = DeveloperOf(rule, seen, publisherOf);
            (developer is null ? toChoose : names).Add(rule.Name);
            if (developer is null) return rule;
            return rule with { SignedBy = WithoutShared(rule.SignedBy).Append(Company + developer).ToList() };
        }
        var rules = config.Rules.Select(Tied).ToList();
        return (config with { Rules = rules, DevelopersTold = true }, names, toChoose);
    }

    /// <summary>How often a program that is there but gives no signer is looked at, with <see cref="Tie"/>'s own look as the last.</summary>
    public const int Looks = 3;

    /// <summary>
    /// To call before <see cref="Tie"/>: a file can give no signer for a moment, and the rules are only moved once. Programs of
    /// all rules are looked at together, so there are never more than two waits.
    /// </summary>
    /// <param name="isThere">False for a program that is gone, which isn't waited for.</param>
    /// <param name="forget">Drops what is remembered about a program, so that it is read again.</param>
    public static void LookAgain(LimiterConfig config, IReadOnlyCollection<string> seen, Func<string, string?> publisherOf, Func<string, bool> isThere, Action<string> forget, Action wait)
    {
        if (!IsDue(config)) return;
        IEnumerable<Rule> WithReplaced(Rule rule) => rule.Replaced is { } before ? WithReplaced(before).Prepend(rule) : new[] { rule };
        var paths = config.Rules.SelectMany(WithReplaced).Where(IsShared).SelectMany(r => OwnPaths(r).Concat(OtherPaths(r, seen)))
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(isThere).ToList();
        for (var look = 1; look < Looks; look++)
        {
            paths = paths.Where(p => publisherOf(p) is null).ToList();
            if (paths.Count == 0) return;
            wait();
            paths.ForEach(forget);
        }
    }

    /// <summary>The makers on a rule, without the organisation that individual developers share.</summary>
    internal static List<string> WithoutShared(List<string> signedBy) => signedBy.Any(IsShared) ? signedBy.Where(s => !IsShared(s)).ToList() : signedBy;

    private static string? DeveloperOf(Rule rule, IReadOnlyCollection<string> seen, Func<string, string?> publisherOf)
    {
        // The program the rule was made for comes first. Copies further down, or in a folder only partly named, count when it isn't there.
        foreach (var paths in new[] { OwnPaths(rule), OtherPaths(rule, seen) })
        {
            var developers = paths.Select(publisherOf).Where(Signers.IsDeveloper).Select(Signers.Organisation).Distinct().ToList();
            if (developers.Count > 0) return developers is [{ } one] ? one : null;
        }
        return null;
    }

    private static IEnumerable<string> OwnPaths(Rule rule) => rule.Folders.Select(AppFolders.Expand).OfType<string>().Where(f => f.Length > 2 && f[1] == ':')
        .SelectMany(f => rule.ExeNames.Select(e => f.TrimEnd('\\') + "\\" + e));

    private static IEnumerable<string> OtherPaths(Rule rule, IReadOnlyCollection<string> seen) =>
        seen.Where(p => rule.ExeNames.Contains(new AppInfo(p).ExeName, StringComparer.OrdinalIgnoreCase) && AppFolders.Matches(rule, p));

    private static bool NamesShared(Rule rule) => IsShared(rule) || (rule.Replaced is { } before && NamesShared(before));

    private static bool IsShared(Rule rule) => rule.Kind == RuleKind.App && rule.SignedBy.Any(IsShared);

    private static bool IsShared(string entry) => entry.StartsWith(Company, StringComparison.OrdinalIgnoreCase) && Signers.IsShared(entry[Company.Length..].Trim('"'));
}
