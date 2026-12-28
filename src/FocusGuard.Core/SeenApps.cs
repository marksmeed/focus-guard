namespace FocusGuard.Core;

/// <summary>An app that has run on the PC, with the group it falls in today. Helps the parent build the lists.</summary>
public sealed record SeenApp
{
    public string ExeName { get; init; } = "";
    /// <summary>The program's own name from its file details, e.g. "Google Chrome". Falls back to the file name.</summary>
    public string DisplayName { get; init; } = "";
    public string Path { get; init; } = "";
    public DateTimeOffset FirstSeen { get; init; }
    /// <summary>When it first came onto this list, running or only installed. Null on a list from an older version.</summary>
    public DateTimeOffset? ListedAt { get; init; }
    public DateTimeOffset LastSeen { get; init; }
    /// <summary>How many times it was started.</summary>
    public int Starts { get; init; }
    /// <summary>The rule it matches, or null when it is on no list.</summary>
    public string? RuleId { get; init; }
    public string? RuleName { get; init; }
    public Group Group { get; init; }
    /// <summary>For apps at set times: the app group (e.g. "games") and its name.</summary>
    public string? GroupId { get; init; }
    public string? GroupName { get; init; }
    /// <summary>Its app group is always allowed, so it isn't at set times (see <see cref="AppGroup.AlwaysAllowed"/>).</summary>
    public bool GroupAlways { get; init; }
    /// <summary>It works in homework mode (see <see cref="HomeworkRules"/>).</summary>
    public bool InHomework { get; init; }
    /// <summary>FocusGuard put it in its group, not a parent.</summary>
    public bool AutoSorted { get; init; }
    /// <summary>Left open until it is sorted, because it was running when the PC was checked.</summary>
    public bool Unchecked { get; init; }
    /// <summary>Waiting for a parent to sort it. These are under "Unsorted" on the Apps page.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsUnsorted => (RuleId is null && !KeptOpen && (PartOf is null || Installed)) || Unchecked;
    /// <summary>Running, or opened not long ago. Such a program is always shown to the parent, even when its file is gone now.</summary>
    public bool OpenedLately(DateTimeOffset now) => Starts > 0 && now - LastSeen < TimeSpan.FromDays(7);
    /// <summary>Never closed when it was last looked at: antivirus, or something the PC needs. The Apps page shows these only when asked.</summary>
    public bool KeptOpen { get; init; }
    /// <summary>For a crash helper or updater on no list: the rule of the app it goes with (see <see cref="AppParts"/>). It isn't on the Apps page, unless it is also in the Start menu.</summary>
    public string? PartOf { get; init; }
    /// <summary>Found in the Start menu or as a Store app. Such apps are listed even before they are first opened.</summary>
    public bool Installed { get; init; }
    /// <summary>FocusGuard keeps it from starting with the PC. Worked out each time for the Parent panel, not saved.</summary>
    public bool StartupStopped { get; init; }
}

/// <summary>A program found in the Start menu or among Store apps.</summary>
public sealed record InstalledApp(string Path, string DisplayName);

/// <summary>Keeps the list of seen apps, one entry per program path.</summary>
public sealed class SeenAppsTracker
{
    private const int MaxApps = 1000;
    private static readonly TimeSpan LastSeenResolution = TimeSpan.FromMinutes(1);

    private readonly Dictionary<string, SeenApp> _apps = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, string> _processes = new();

    public SeenAppsTracker(IEnumerable<SeenApp>? existing = null)
    {
        foreach (var app in existing ?? Enumerable.Empty<SeenApp>()) _apps[app.Path] = app;
    }

    /// <summary>Records one running process. Returns true when the list changed in a way worth saving.</summary>
    public bool Observe(int processId, string path, Rule? rule, Group group, DateTimeOffset now, string? displayName = null, bool keptOpen = false, string? partOf = null)
    {
        var newProcess = !_processes.TryGetValue(processId, out var knownPath)
            || !string.Equals(knownPath, path, StringComparison.OrdinalIgnoreCase);
        if (newProcess) _processes[processId] = path;

        if (!_apps.TryGetValue(path, out var app))
        {
            var exe = System.IO.Path.GetFileName(path.Replace('/', '\\').Split('\\').Last());
            _apps[path] = new SeenApp
            {
                ExeName = exe,
                DisplayName = string.IsNullOrWhiteSpace(displayName) ? System.IO.Path.GetFileNameWithoutExtension(exe) : displayName.Trim(),
                Path = path, FirstSeen = now, LastSeen = now, ListedAt = now, Starts = 1,
                RuleId = rule?.Id, RuleName = rule?.Name, Group = group, KeptOpen = keptOpen, PartOf = partOf,
            };
            Trim();
            return true;
        }

        var updated = app with
        {
            Starts = newProcess ? app.Starts + 1 : app.Starts,
            LastSeen = now - app.LastSeen >= LastSeenResolution || newProcess ? now : app.LastSeen,
            RuleId = rule?.Id, RuleName = rule?.Name, Group = group, KeptOpen = keptOpen, PartOf = partOf,
            DisplayName = string.IsNullOrWhiteSpace(app.DisplayName) && !string.IsNullOrWhiteSpace(displayName) ? displayName.Trim() : app.DisplayName,
        };
        if (updated == app) return false;
        _apps[path] = updated;
        return true;
    }

    /// <summary>Forgets process ids that are no longer running, so a reused id counts as a new start.</summary>
    public void KeepOnly(IReadOnlySet<int> runningProcessIds)
    {
        foreach (var pid in _processes.Keys.Where(p => !runningProcessIds.Contains(p)).ToList()) _processes.Remove(pid);
    }

    /// <summary>
    /// Adds installed programs that haven't run yet (0 starts) and marks known ones as installed. Uses the Start
    /// menu or Store name when the list only had a file name. Returns true when anything changed.
    /// </summary>
    public bool AddInstalled(IEnumerable<InstalledApp> installed, Func<string, (Rule? Rule, Group Group)> classify, DateTimeOffset now)
    {
        var changed = false;
        foreach (var item in installed)
        {
            if (string.IsNullOrWhiteSpace(item.Path)) continue;
            if (_apps.TryGetValue(item.Path, out var app))
            {
                var exeOnly = string.Equals(app.DisplayName, System.IO.Path.GetFileNameWithoutExtension(app.ExeName), StringComparison.OrdinalIgnoreCase);
                var updated = app with
                {
                    Installed = true, ListedAt = app.ListedAt ?? (app.FirstSeen != DateTimeOffset.MinValue ? app.FirstSeen : now),
                    DisplayName = exeOnly && !string.IsNullOrWhiteSpace(item.DisplayName) ? item.DisplayName.Trim() : app.DisplayName,
                };
                if (updated == app) continue;
                _apps[item.Path] = updated;
                changed = true;
                continue;
            }
            var (rule, group) = classify(item.Path);
            var exe = System.IO.Path.GetFileName(item.Path.Replace('/', '\\').Split('\\').Last());
            _apps[item.Path] = new SeenApp
            {
                ExeName = exe,
                DisplayName = string.IsNullOrWhiteSpace(item.DisplayName) ? System.IO.Path.GetFileNameWithoutExtension(exe) : item.DisplayName.Trim(),
                Path = item.Path, FirstSeen = DateTimeOffset.MinValue, LastSeen = DateTimeOffset.MinValue, ListedAt = now, Starts = 0,
                RuleId = rule?.Id, RuleName = rule?.Name, Group = group, Installed = true,
            };
            changed = true;
        }
        if (changed) Trim();
        return changed;
    }

    /// <summary>
    /// The list with each app's rule and group worked out again from the current rules, so a change the parent
    /// just made shows at once, not only the next time the app runs. Rules that match on the publisher can only be
    /// checked while the app runs, so those apps keep what was last seen.
    /// </summary>
    public List<SeenApp> Snapshot(Func<SeenApp, (Rule? Rule, Group Group)?>? classify)
    {
        var list = _apps.Values.OrderByDescending(a => a.LastSeen).ToList();
        if (classify is null) return list;
        return list.Select(a => classify(a) is { } c ? a with { RuleId = c.Rule?.Id, RuleName = c.Rule?.Name, Group = c.Group } : a).ToList();
    }

    public List<SeenApp> Snapshot() => Snapshot(null);

    /// <summary>When the newest program came onto the list.</summary>
    public DateTimeOffset NewestListed => _apps.Values.Max(a => a.ListedAt) ?? DateTimeOffset.MinValue;

    public SeenApp? Find(string path) => _apps.TryGetValue(path, out var app) ? app : null;

    /// <summary>
    /// The entries to take out, each with the path that carries on its history, if any: FocusGuard's own Setup, and what an app
    /// leaves behind when it updates into a new version folder. Reads files, so not for use in a lock.
    /// </summary>
    /// <param name="paths">The most recently seen first, as in <see cref="Snapshot()"/>.</param>
    /// <param name="isOwnSetup">Looks inside the file: another program with Setup's name stays on the list.</param>
    public static Dictionary<string, string?> Leftovers(IEnumerable<string> paths, Func<string, bool> isOwnSetup, Func<string, bool> exists)
    {
        var gone = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var all = paths.ToList();
        foreach (var path in all.Where(SetupSignature.MayBeSetup))
            if (isOwnSetup(path) || !exists(path)) gone[path] = null;
        foreach (var copies in all.Where(p => !gone.ContainsKey(p)).GroupBy(p => AppFolders.Of(p) + new AppInfo(p).ExeName, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToList())
        {
            var there = copies.Where(exists).ToList();
            if (there.Count == 0) continue; // Uninstalled, or on a drive that isn't connected.
            foreach (var old in copies.Except(there)) gone[old] = there[0];
        }
        return gone;
    }

    /// <summary>Takes these entries out. The path each one gives, if any, gets its history.</summary>
    public bool Forget(Dictionary<string, string?> gone)
    {
        var changed = false;
        foreach (var (path, now) in gone)
        {
            if (!_apps.Remove(path, out var old)) continue;
            changed = true;
            if (now is null || !_apps.TryGetValue(now, out var app)) continue;
            _apps[now] = app with
            {
                Starts = app.Starts + old.Starts, Installed = app.Installed || old.Installed,
                FirstSeen = old.FirstSeen != DateTimeOffset.MinValue && (app.FirstSeen == DateTimeOffset.MinValue || old.FirstSeen < app.FirstSeen) ? old.FirstSeen : app.FirstSeen,
                ListedAt = old.ListedAt is { } listed && !(app.ListedAt < listed) ? listed : app.ListedAt,
                LastSeen = old.LastSeen > app.LastSeen ? old.LastSeen : app.LastSeen,
            };
        }
        return changed;
    }

    private void Trim()
    {
        if (_apps.Count <= MaxApps) return;
        // Installed programs stay; the oldest of the rest go first.
        foreach (var old in _apps.Values.Where(a => !a.Installed).OrderBy(a => a.LastSeen).Take(_apps.Count - MaxApps).ToList()) _apps.Remove(old.Path);
    }
}

public static class RuleEditor
{
    /// <summary>
    /// Puts one program into a group. If a rule is for that program alone (that file name in that folder), its
    /// group changes. Otherwise a new rule for just that program goes first in the list, so it wins over broader
    /// rules, and other programs that share a broader rule keep their group.
    /// </summary>
    public static LimiterConfig SetAppGroup(LimiterConfig config, string exePath, Group group, string? displayName = null, string? groupId = null)
    {
        config = AppGroups.Ensure(config);
        if (groupId is not null && config.Groups.All(g => g.Id != groupId)) throw new ArgumentException("That group no longer exists.");
        var exe = Path.GetFileName(exePath.Replace('/', '\\').Split('\\').Last());
        if (string.IsNullOrWhiteSpace(exe)) throw new ArgumentException("No program given.");

        var folder = AppFolders.Of(exePath);
        var folders = folder.Length > 0 ? new List<string> { folder } : new List<string>();
        var rules = config.Rules.ToList();
        var index = OwnRuleIndex(rules, exePath, exe);
        if (index >= 0)
        {
            groupId = TimedGroup(config, rules[index], group, groupId);
            rules[index] = rules[index] with
            {
                // Moving it is a new choice about when it works, so one made on the Homework page doesn't outlast it.
                AllowInHomework = rules[index].Group == group && rules[index].GroupId == groupId ? rules[index].AllowInHomework : null,
                Group = group, GroupId = groupId, AutoSorted = false, FollowsAiHelpers = false, Replaced = null, Unchecked = false, Sha256 = null,
                // One that is left open is tied to its maker; a block or set times cover every copy in the folder. A starter app
                // gets its makers back when it is allowed again.
                SignedBy = !AppGroups.IsAlways(config, group, groupId) ? new() : DefaultConfig.StarterSigners(rules[index]) ?? DeveloperRules.WithoutShared(rules[index].SignedBy),
                // An older rule for the file name only now stands for this copy of it alone.
                Folders = rules[index].Folders.Count > 0 ? rules[index].Folders : folders,
            };
        }
        else
        {
            var id = NewId(rules, Path.GetFileNameWithoutExtension(exe));
            rules.Insert(0, new Rule
            {
                Id = id, Name = string.IsNullOrWhiteSpace(displayName) ? Path.GetFileNameWithoutExtension(exe) : displayName.Trim(), Kind = RuleKind.App, Group = group,
                ExeNames = new() { exe }, Folders = folders,
            });
            rules[0] = rules[0] with { GroupId = TimedGroup(config, rules[0], group, groupId) };
        }
        return config with { Rules = rules };
    }

    /// <summary>The rule that changes when this program is moved, or null when only a broader one covers it.</summary>
    internal static Rule? OwnRule(List<Rule> rules, string exePath) =>
        OwnRuleIndex(rules, exePath, new AppInfo(exePath).ExeName) is >= 0 and var i ? rules[i] : null;

    private static int OwnRuleIndex(List<Rule> rules, string exePath, string exe)
    {
        // A rule for this program alone: just this file name, nothing broader, and (if it has folders) this folder.
        var index = rules.FindIndex(r => r.Kind == RuleKind.App && r.PathContains.Count == 0 && r.Publishers.Count == 0 &&
            r.ExeNames.Count == 1 && string.Equals(r.ExeNames[0], exe, StringComparison.OrdinalIgnoreCase) &&
            (r.Folders.Count == 0 || AppFolders.Matches(r, exePath)));
        return index >= 0 ? index
            : rules.FindIndex(r => (r.WithHelpers || DefaultConfig.IsStarterApp(r)) && r.ExeNames.Contains(exe, StringComparer.OrdinalIgnoreCase) && AppFolders.Matches(r, exePath));
    }

    /// <summary>An id for a new rule that no other rule has.</summary>
    internal static string NewId(IReadOnlyCollection<Rule> rules, string name)
    {
        var baseId = new string(name.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        if (baseId.Length == 0) baseId = "app";
        var id = baseId;
        for (var n = 2; rules.Any(r => r.Id == id); n++) id = $"{baseId}-{n}";
        return id;
    }

    /// <summary>The app group for a rule moved to "At set times": the one asked for, the one it had, or the first.</summary>
    private static string? TimedGroup(LimiterConfig config, Rule rule, Group group, string? groupId)
    {
        if (group != Group.Scheduled) return null;
        if (groupId is not null) return groupId;
        if (config.Groups.Any(g => g.Id == rule.GroupId && !g.AlwaysAllowed)) return rule.GroupId;
        return AppGroups.DefaultFor(config)?.Id ?? throw new ArgumentException("Choose a group.");
    }
}
