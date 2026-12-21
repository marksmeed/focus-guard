namespace FocusGuard.Core;

/// <summary>An app that has run on the PC, with the group it falls in today. Helps the parent build the lists.</summary>
public sealed record SeenApp
{
    public string ExeName { get; init; } = "";
    /// <summary>The program's own name from its file details, e.g. "Google Chrome". Falls back to the file name.</summary>
    public string DisplayName { get; init; } = "";
    public string Path { get; init; } = "";
    public DateTimeOffset FirstSeen { get; init; }
    public DateTimeOffset LastSeen { get; init; }
    /// <summary>How many times it was started.</summary>
    public int Starts { get; init; }
    /// <summary>The rule it matches, or null when it is on no list.</summary>
    public string? RuleId { get; init; }
    public string? RuleName { get; init; }
    public Group Group { get; init; }
}

/// <summary>Keeps the list of seen apps, one entry per program path.</summary>
public sealed class SeenAppsTracker
{
    private const int MaxApps = 300;
    private static readonly TimeSpan LastSeenResolution = TimeSpan.FromMinutes(1);

    private readonly Dictionary<string, SeenApp> _apps = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, string> _processes = new();

    public SeenAppsTracker(IEnumerable<SeenApp>? existing = null)
    {
        foreach (var app in existing ?? Enumerable.Empty<SeenApp>()) _apps[app.Path] = app;
    }

    /// <summary>Records one running process. Returns true when the list changed in a way worth saving.</summary>
    public bool Observe(int processId, string path, Rule? rule, Group group, DateTimeOffset now, string? displayName = null)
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
                Path = path, FirstSeen = now, LastSeen = now, Starts = 1,
                RuleId = rule?.Id, RuleName = rule?.Name, Group = group,
            };
            Trim();
            return true;
        }

        var updated = app with
        {
            Starts = newProcess ? app.Starts + 1 : app.Starts,
            LastSeen = now - app.LastSeen >= LastSeenResolution || newProcess ? now : app.LastSeen,
            RuleId = rule?.Id, RuleName = rule?.Name, Group = group,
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

    public List<SeenApp> Snapshot() => _apps.Values.OrderByDescending(a => a.LastSeen).ToList();

    public SeenApp? Find(string path) => _apps.TryGetValue(path, out var app) ? app : null;

    private void Trim()
    {
        if (_apps.Count <= MaxApps) return;
        foreach (var old in _apps.Values.OrderBy(a => a.LastSeen).Take(_apps.Count - MaxApps).ToList()) _apps.Remove(old.Path);
    }
}

public static class RuleEditor
{
    /// <summary>
    /// Puts one program into a group. If a rule lists exactly that file name, its group changes; otherwise a new
    /// rule for the file name goes first in the list, so it wins over broader path or publisher rules.
    /// </summary>
    public static LimiterConfig SetAppGroup(LimiterConfig config, string exePath, Group group, string? displayName = null)
    {
        var exe = Path.GetFileName(exePath.Replace('/', '\\').Split('\\').Last());
        if (string.IsNullOrWhiteSpace(exe)) throw new ArgumentException("No program given.");

        var rules = config.Rules.ToList();
        var index = rules.FindIndex(r => r.Kind == RuleKind.App &&
            r.ExeNames.Any(e => string.Equals(e, exe, StringComparison.OrdinalIgnoreCase)));
        if (index >= 0)
        {
            rules[index] = rules[index] with { Group = group };
        }
        else
        {
            var baseId = new string(Path.GetFileNameWithoutExtension(exe).ToLowerInvariant()
                .Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
            if (baseId.Length == 0) baseId = "app";
            var id = baseId;
            for (var n = 2; rules.Any(r => r.Id == id); n++) id = $"{baseId}-{n}";
            rules.Insert(0, new Rule
            {
                Id = id, Name = string.IsNullOrWhiteSpace(displayName) ? Path.GetFileNameWithoutExtension(exe) : displayName.Trim(), Kind = RuleKind.App, Group = group,
                ExeNames = new() { exe },
            });
        }
        return config with { Rules = rules };
    }
}
