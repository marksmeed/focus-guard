namespace FocusGuard.Core;

/// <summary>
/// What FocusGuard changed by itself (an app put in a group, a newer list, an update), so a parent can see it, be told
/// about it and undo it. Shown on the Activity page under "Changed by FocusGuard".
/// </summary>
public static class OwnChanges
{
    /// <summary>How many undone sorts are remembered.</summary>
    internal const int MaxUndone = 200;

    /// <summary>No notification about changes before or after these hours of the day.</summary>
    internal const int FirstHour = 9, LastHour = 20;

    /// <summary>Changes often come several at a time, so a notification waits until there has been no other for this long.</summary>
    internal static readonly TimeSpan Settle = TimeSpan.FromMinutes(10);

    public static bool IsOne(ActivityEntry entry) => entry.Kind is ActivityType.Sorted or ActivityType.Changed;

    /// <summary>The changes a parent hasn't looked at yet, newest first.</summary>
    public static List<ActivityEntry> Unseen(IEnumerable<ActivityEntry> entries, DateTimeOffset? seenUpTo) =>
        entries.Where(e => IsOne(e) && !(e.At <= seenUpTo)).OrderByDescending(e => e.At).ToList();

    // ---------- Words ----------

    /// <summary>Why an app was put in a group, for its line in Activity.</summary>
    public static string WhySorted(string groupName, SuggestionSource source) => $"Put in {groupName}, because " + source switch
    {
        SuggestionSource.GameFolder => "it's in a folder that games are installed in",
        SuggestionSource.StoreCategory => "of what the Microsoft Store says it is",
        SuggestionSource.KnownTool => "FocusCollie's app list says it's an everyday tool",
        _ => "it's on FocusCollie's app list",
    };

    /// <summary>One change in a few words, e.g. "Roblox: put in Games".</summary>
    public static string InShort(ActivityEntry entry)
    {
        if (entry.Kind != ActivityType.Sorted || entry.Detail is not { Length: > 0 } detail) return entry.ItemName;
        var what = detail.Split(", because ")[0];
        return $"{entry.ItemName}: {char.ToLowerInvariant(what[0])}{what[1..]}";
    }

    /// <summary>The one notification that covers several changes.</summary>
    public static (string Title, string Body) Notification(IReadOnlyList<ActivityEntry> changes, string pcName) =>
        ($"FocusCollie made {(changes.Count == 1 ? "a change" : $"{changes.Count} changes")} on {pcName}",
         string.Join(". ", changes.Take(3).Select(InShort)) + (changes.Count > 3 ? $". And {changes.Count - 3} more." : "."));

    /// <summary>
    /// The changes to tell a phone about now, or none: at most one notification a day, in the daytime, once the changes have
    /// stopped coming.
    /// </summary>
    /// <param name="unseen">Changes no parent has looked at.</param>
    /// <param name="toldAt">When this phone was last told, or was connected.</param>
    /// <param name="toldToday">It has had its notification for today.</param>
    public static List<ActivityEntry> ToTell(IEnumerable<ActivityEntry> unseen, DateTimeOffset toldAt, bool toldToday, DateTimeOffset now)
    {
        if (toldToday || now.Hour < FirstHour || now.Hour >= LastHour) return new();
        var changes = unseen.Where(e => e.At > toldAt).ToList();
        return changes.Count == 0 || now - changes.Max(e => e.At) < Settle ? new() : changes;
    }

    /// <summary>What was added to a list, e.g. "Added: Roblox, Steam and 4 more". Null when nothing was.</summary>
    private static string? Added(IEnumerable<string> before, IEnumerable<string> after)
    {
        var added = after.Except(before, StringComparer.OrdinalIgnoreCase).ToList();
        return added.Count == 0 ? null : $"Added: {StartupApps.Names(added, 3)}";
    }

    private const string Corrections = "Corrections only, nothing was added";

    public static ActivityEntry NewList(CategoryList before, CategoryList after, DateTimeOffset now)
    {
        static IEnumerable<string> Names(CategoryList l) => l.Apps.Select(a => a.Names.FirstOrDefault() ?? Path.GetFileNameWithoutExtension(a.ExeNames.FirstOrDefault() ?? "")).Concat(l.Tools.Select(t => t.Name)).Where(n => n.Length > 0);
        return new(now, ActivityType.Changed, $"App list updated to version {after.Version}", Added(Names(before), Names(after)) ?? Corrections);
    }

    public static ActivityEntry NewList(KnownPrograms before, KnownPrograms after, DateTimeOffset now)
    {
        static IEnumerable<string> Names(KnownPrograms l) => l.Makers.Select(m => m.Companies[0]).Concat(l.Packages.Select(p => p.Name.TrimEnd('.'))).Concat(l.Security);
        return new(now, ActivityType.Changed, $"List of programs PCs need updated to version {after.Version}", Added(Names(before), Names(after)) ?? Corrections);
    }

    public static ActivityEntry NewList(SchoolSites before, SchoolSites after, DateTimeOffset now) =>
        new(now, ActivityType.Changed, $"School websites updated to version {after.Version}", Added(before.Sites, after.Sites) ?? Corrections);

    public static ActivityEntry NewList(AiSites before, AiSites after, DateTimeOffset now) =>
        new(now, ActivityType.Changed, $"AI helpers updated to version {after.Version}", Added(before.Helpers.Select(h => h.Name), after.Helpers.Select(h => h.Name)) ?? Corrections);

    public static ActivityEntry NewList(HomeworkProviders before, HomeworkProviders after, DateTimeOffset now) =>
        new(now, ActivityType.Changed, $"Homework websites updated to version {after.Version}", Added(before.Providers.Select(p => p.Name), after.Providers.Select(p => p.Name)) ?? Corrections);

    /// <summary>For programs that stay open because a newer list knows them.</summary>
    /// <param name="wereWaiting">They were marked "Open for now". Otherwise they were being closed.</param>
    public static ActivityEntry NowKnown(IReadOnlyCollection<string> names, bool wereWaiting, DateTimeOffset now)
    {
        var several = names.Distinct(StringComparer.CurrentCultureIgnoreCase).Count() > 1;
        return new(now, ActivityType.Changed, $"{StartupApps.Names(names)} can stay open",
            $"FocusCollie's list now leaves {(several ? "them" : "it")} open{(wereWaiting ? $", so {(several ? "they're" : "it's")} no longer \u201COpen for now\u201D" : "")}");
    }

    /// <summary>For programs whose rule now goes by the developer's own name.</summary>
    public static ActivityEntry TiedToDeveloper(IReadOnlyCollection<string> names, DateTimeOffset now) =>
        new(now, ActivityType.Changed, $"Checked who made {StartupApps.Names(names)}",
            "FocusCollie now goes by the developer's own name. Nothing else has changed");

    /// <summary>For programs whose rule couldn't be moved over to the developer's own name, so they are closed.</summary>
    public static ActivityEntry ToChooseAgain(IReadOnlyCollection<string> names, DateTimeOffset now)
    {
        var several = names.Distinct(StringComparer.CurrentCultureIgnoreCase).Count() > 1;
        return new(now, ActivityType.Changed, $"{StartupApps.Names(names)} {(several ? "need" : "needs")} choosing again",
            several ? "FocusCollie couldn't check who made them, so they're closed for now. To allow them, choose their places again on the Apps page"
                : "FocusCollie couldn't check who made it, so it's closed for now. To allow it, choose its place again on the Apps page");
    }

    /// <summary>A different version is running from last time. Null when there is nothing to say.</summary>
    public static ActivityEntry? NewVersion(string? before, string running, DateTimeOffset now) =>
        before == running ? null
        : new(now, ActivityType.Changed, Version.TryParse(before, out var old) && Version.TryParse(running, out var current) && current < old
            ? $"FocusCollie went back to version {running}" : $"FocusCollie updated to version {running}", before is null ? null : $"It was version {before} before");

    /// <summary>What a new version added to a parent's own lists. Null when it added nothing.</summary>
    public static ActivityEntry? NewInLists(LimiterConfig before, LimiterConfig after, DateTimeOffset now)
    {
        var rules = before.Rules.Select(r => r.Id).ToHashSet();
        var groups = before.Groups.Select(g => g.Id).ToHashSet();
        var added = after.Groups.Where(g => !groups.Contains(g.Id)).Select(g => $"the {g.Name} group").Concat(after.Rules.Where(r => !rules.Contains(r.Id)).Select(r => r.Name)).ToList();
        if (after.AiHelpersStarted && !before.AiHelpersStarted) added.Insert(0, after.WebsitesOn && SiteListGroups.ChoiceFor(after, SiteListGroups.Ai).Group == Group.Blocked
            ? "the AI helpers group (ChatGPT, Gemini and others, blocked until you allow them)" : "the AI helpers group (ChatGPT, Gemini and others, off in homework mode)");
        return added.Count == 0 ? null : new(now, ActivityType.Changed, "New in your lists", $"Added: {StartupApps.Names(added, 4)}. You can move them on the Apps and Websites pages");
    }

    // ---------- Undo ----------

    /// <summary>The rule that <see cref="Undo"/> would take away, if FocusGuard made it and no parent has changed it since.</summary>
    public static Rule? Undoable(LimiterConfig config, string? ruleId) =>
        ruleId is null ? null : config.Rules.FirstOrDefault(r => r.Id == ruleId && r is { Kind: RuleKind.App, AutoSorted: true });

    /// <summary>Marks the entries that can be undone. Only the newest for each rule, because an old id can be used again.</summary>
    public static List<ActivityEntry> MarkUndoable(IEnumerable<ActivityEntry> newestFirst, LimiterConfig config)
    {
        var done = new HashSet<string>();
        return newestFirst.Select(e => e.Kind == ActivityType.Sorted && e.RuleId is { } id && done.Add(id) && Undoable(config, id) is not null
            ? e with { CanUndo = true } : e).ToList();
    }

    /// <summary>
    /// Takes an app out of the group FocusGuard put it in, puts back what was there before, and keeps FocusGuard from sorting
    /// it again. Throws when a parent has moved it since.
    /// </summary>
    public static (LimiterConfig Config, Rule Undone) Undo(LimiterConfig config, string? ruleId)
    {
        if (Undoable(config, ruleId) is not { } rule) throw new ArgumentException("That has already been changed. Look for the app on the Apps page.");
        var rules = config.Rules.Where(r => r.Id != rule.Id).ToList();
        if (rule.Replaced is { } before) rules.Add(before);
        // Also for later versions of the file, whoever signed them.
        var remembered = rule with { Replaced = null, SignedBy = new(), Sha256 = null };
        return (config with { Rules = rules, UndoneSorts = config.UndoneSorts.Append(remembered).TakeLast(MaxUndone).ToList() }, rule);
    }

    /// <summary>True for an app a parent took out of the group FocusGuard had put it in.</summary>
    internal static bool WasUndone(LimiterConfig config, AppToSort app) =>
        config.UndoneSorts.Count > 0 && new RuleEngine(config with { Rules = config.UndoneSorts }, new LimiterState()).MatchApp(new AppInfo(app.Path)) is not null;
}
