using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace FocusGuard.Core;

/// <summary>
/// The list FocusGuard gives to Windows' own app rules (AppLocker), so that Windows refuses to start an app FocusGuard has
/// just closed, until that app is allowed again. The list always says "everything may run", and then names single files
/// that may not, for the limited accounts only. This class builds that list and refuses to build an unsafe one.
/// </summary>
public static class AppRules
{
    /// <summary>The name FocusGuard's list has in Windows, apart from anyone else's.</summary>
    public const string GroupName = "FocusGuard";

    /// <summary>The most files one list names. More than a family PC needs, and small enough to stay quick.</summary>
    public const int MostApps = 300;

    /// <summary>The most accounts one list names.</summary>
    public const int MostAccounts = 20;

    private const string Everyone = "S-1-1-0";

    /// <summary>Programs many apps share, updaters and uninstallers. Never refused where programs are installed for everyone.</summary>
    private static readonly HashSet<string> SharedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "msedgewebview2.exe", "dotnet.exe", "java.exe", "javaw.exe", "python.exe", "pythonw.exe", "node.exe",
        "GoogleUpdate.exe", "GoogleCrashHandler.exe", "GoogleCrashHandler64.exe", "MicrosoftEdgeUpdate.exe", "updater.exe", "update.exe",
        "setup.exe", "uninstall.exe", "unins000.exe", "unins001.exe", "msiexec.exe",
    };

    /// <summary>
    /// True when the setting should be turned on for this PC without a parent doing it: nobody has chosen yet. That is
    /// a new install, and a PC that had an earlier version. A parent's off is never changed.
    /// </summary>
    public static bool TurnsOnByItself(LimiterConfig config) => config.StopAppsOpening is null;

    /// <summary>True for the account of a person on this PC or at their work or school, the only kind a list may name.</summary>
    public static bool IsPersonSid(string? sid) =>
        sid is not null && (sid.StartsWith("S-1-5-21-", StringComparison.Ordinal) || sid.StartsWith("S-1-12-1-", StringComparison.Ordinal)) &&
        sid.Length <= 100 && sid.All(c => char.IsAsciiDigit(c) || c is 'S' or '-') && !sid.EndsWith('-');

    /// <summary>Folders that apps and games from the Store run from, on any drive.</summary>
    private static readonly string[] StoreFolders = { @"\WindowsApps\", @"\XboxGames\", @"\ModifiableWindowsApps\" };

    /// <summary>
    /// True when a file must never be put on the list: anything in the Windows folder or FocusGuard's own, shared programs,
    /// and anything that isn't a whole path to one program file.
    /// </summary>
    public static bool NeverRefuse(string path, SystemFolders folders)
    {
        if (!IsWholePath(path)) return true;
        // Windows judges an app from the Store by another kind of rule, which FocusGuard doesn't write. Its file would be on
        // the list without being refused, so it stays off. It is closed as before.
        if (StoreFolders.Any(f => path.Contains(f, StringComparison.OrdinalIgnoreCase))) return true;
        if (IsUnder(path, folders.Windows) || IsUnder(path, folders.InstallDir)) return true;
        if (IsUnder(path, folders.ProgramData.TrimEnd('\\') + @"\Microsoft\Windows Defender") ||
            IsUnder(path, folders.ProgramFiles.TrimEnd('\\') + @"\Windows Defender") ||
            IsUnder(path, folders.ProgramFiles.TrimEnd('\\') + @"\Windows Defender Advanced Threat Protection")) return true;
        // A name alone proves nothing: anyone can give a file one of these names.
        return SharedNames.Contains(path[(path.LastIndexOf('\\') + 1)..]) && (IsUnder(path, folders.ProgramFiles) || IsUnder(path, folders.ProgramFilesX86));
    }

    /// <summary>A drive letter, folders and a file name ending .exe, with nothing Windows' rules would read as "any".</summary>
    internal static bool IsWholePath(string path) =>
        path.Length is > 6 and < 400 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\' &&
        path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && path.IndexOfAny(new[] { '*', '?', '%', '<', '>', '"', '|', '/' }) < 0 &&
        !path.Contains(@"\\", StringComparison.Ordinal) && !path.Contains(@"\..\", StringComparison.Ordinal) && !path.Contains(@"\.\", StringComparison.Ordinal) &&
        path.IndexOf(':', 2) < 0 && path.All(c => !char.IsControl(c));

    private static bool IsUnder(string path, string folder) =>
        folder.Length > 0 && path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when <paramref name="wanted"/> refuses nothing that <paramref name="written"/> doesn't already refuse, so
    /// putting it in place only lets programs go. Anything unreadable counts as not shorter.
    /// </summary>
    public static bool OnlyShorter(string written, string wanted)
    {
        try
        {
            var before = Denies(written);
            return Denies(wanted).All(before.Contains);
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or InvalidOperationException) { return false; }
    }

    private static HashSet<(string Path, string Sid)> Denies(string rules)
    {
        var found = new HashSet<(string, string)>();
        foreach (var rule in XElement.Parse(rules).Elements())
        {
            if (!string.Equals((string?)rule.Attribute("Action"), "Deny", StringComparison.OrdinalIgnoreCase)) continue;
            var paths = rule.Descendants("FilePathCondition").Select(c => (string?)c.Attribute("Path")).ToList();
            if (rule.Name.LocalName != "FilePathRule" || paths.Count != 1 || paths[0] is null) throw new InvalidOperationException("Not a list of ours");
            found.Add((paths[0]!.ToUpperInvariant(), ((string?)rule.Attribute("UserOrGroupSid") ?? "").ToUpperInvariant()));
        }
        return found;
    }

    /// <summary>
    /// The list as Windows wants it, or null with the reason when it can't be built safely. With nothing to refuse there is
    /// no list at all (null, no reason): FocusGuard then takes its list away.
    /// </summary>
    public static string? Build(IEnumerable<string> refusedPaths, IEnumerable<string> limitedSids, Func<string, bool> never, out string? problem)
    {
        problem = null;
        var paths = refusedPaths.Where(p => !never(p)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        var sids = limitedSids.Where(IsPersonSid).Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToList();
        if (paths.Count == 0 || sids.Count == 0) return null;
        if (paths.Count > MostApps) paths = paths.Take(MostApps).ToList();
        if (sids.Count > MostAccounts) { problem = "Too many accounts"; return null; }

        var rules = new XElement("RuleCollection", new XAttribute("Type", "Exe"), new XAttribute("EnforcementMode", "Enabled"),
            PathRule("Everything may run", Everyone, "Allow", "*"));
        foreach (var sid in sids)
            foreach (var path in paths)
                rules.Add(PathRule("Not now", sid, "Deny", path));
        var xml = rules.ToString(SaveOptions.DisableFormatting);
        problem = Problem(xml, sids, never);
        return problem is null ? xml : null;
    }

    private static XElement PathRule(string name, string sid, string action, string path) =>
        new("FilePathRule", new XAttribute("Id", IdFor(sid, action, path)), new XAttribute("Name", name), new XAttribute("Description", ""),
            new XAttribute("UserOrGroupSid", sid), new XAttribute("Action", action),
            new XElement("Conditions", new XElement("FilePathCondition", new XAttribute("Path", path))));

    /// <summary>The same rule always has the same id, so a list that hasn't changed reads back exactly as it was written.</summary>
    private static string IdFor(string sid, string action, string path)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{sid}|{action}|{path.ToUpperInvariant()}"));
        return new Guid(hash.AsSpan(0, 16)).ToString();
    }

    /// <summary>
    /// What is wrong with a list, or null when it is safe to give to Windows: it must say "everything may run" for everyone
    /// exactly once, and otherwise only refuse single files, none of them on the never list, for limited accounts.
    /// </summary>
    public static string? Problem(string xml, IReadOnlyCollection<string> limitedSids, Func<string, bool> never)
    {
        XElement rules;
        try { rules = XElement.Parse(xml); }
        catch (Exception ex) { return "Not readable: " + ex.Message; }
        if (rules.Name.LocalName != "RuleCollection" || (string?)rules.Attribute("Type") != "Exe") return "Not a list for programs";
        if ((string?)rules.Attribute("EnforcementMode") != "Enabled") return "Not switched on";
        var all = rules.Elements().ToList();
        if (all.Any(r => r.Name.LocalName != "FilePathRule")) return "A rule that isn't by place";
        if (all.Count > 1 + MostApps * MostAccounts) return "Too long";
        var allows = 0;
        foreach (var rule in all)
        {
            var sid = (string?)rule.Attribute("UserOrGroupSid");
            var action = (string?)rule.Attribute("Action");
            var conditions = rule.Elements("Conditions").Elements().ToList();
            if (rule.Elements("Exceptions").Any() || conditions.Count != 1 || conditions[0].Name.LocalName != "FilePathCondition") return "A rule with more than one place";
            var path = (string?)conditions[0].Attribute("Path") ?? "";
            if (action == "Allow")
            {
                if (sid != Everyone || path != "*") return "An allow that isn't for everything";
                allows++;
            }
            else if (action == "Deny")
            {
                if (sid is null || !IsPersonSid(sid) || !limitedSids.Contains(sid)) return "Refuses for an account that isn't limited";
                if (!IsWholePath(path) || never(path)) return "Refuses something that must always run";
            }
            else return "A rule that neither allows nor refuses";
        }
        return allows == 1 ? null : "No line that lets everything else run";
    }
}

/// <summary>One program Windows is asked not to start, and the rule that says so.</summary>
public sealed record RefusedApp(string Path, string RuleId, string Name);

/// <summary>
/// The programs Windows is asked not to start: each was closed because its rule didn't allow it, and stays here until
/// the rule allows it again. Holds at most <see cref="AppRules.MostApps"/>; the newest pushes out the oldest.
/// </summary>
public sealed class RefusedApps
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (RefusedApp App, long Order)> _apps = new(StringComparer.OrdinalIgnoreCase);
    private long _version, _order;

    /// <summary>Goes up whenever the list changes, so the part that talks to Windows knows without comparing.</summary>
    public long Version { get { lock (_gate) return _version; } }

    public int Count { get { lock (_gate) return _apps.Count; } }

    /// <summary>Oldest first.</summary>
    public List<RefusedApp> All { get { lock (_gate) return _apps.Values.OrderBy(a => a.Order).Select(a => a.App).ToList(); } }

    public RefusedApp? Find(string path) { lock (_gate) return _apps.TryGetValue(path, out var known) ? known.App : null; }

    /// <summary>Notes a program that was just closed because its rule doesn't allow it now.</summary>
    public void Refuse(string path, string ruleId, string name)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(ruleId) || RuleEngine.IsUnlisted(ruleId)) return;
        lock (_gate)
        {
            if (_apps.TryGetValue(path, out var known))
            {
                if (known.App.RuleId == ruleId) return;
                _apps[path] = (new RefusedApp(path, ruleId, name), known.Order);
                _version++;
                return;
            }
            while (_apps.Count >= AppRules.MostApps) _apps.Remove(_apps.MinBy(a => a.Value.Order).Key);
            _apps[path] = (new RefusedApp(path, ruleId, name), ++_order);
            _version++;
        }
    }

    /// <summary>Takes off every program whose rule allows it now, or has gone. True if any came off.</summary>
    public bool Review(Func<string, bool> stillRefused)
    {
        lock (_gate)
        {
            var answers = new Dictionary<string, bool>();
            var free = _apps.Values.Select(a => a.App).Where(a => !(answers.TryGetValue(a.RuleId, out var known) ? known : answers[a.RuleId] = stillRefused(a.RuleId))).ToList();
            foreach (var app in free) _apps.Remove(app.Path);
            if (free.Count > 0) _version++;
            return free.Count > 0;
        }
    }

    /// <summary>Takes off every program whose file is no longer there. True if any came off.</summary>
    public bool DropGone(Func<string, bool> exists)
    {
        var paths = All.Select(a => a.Path).ToList();
        var gone = paths.Where(p => !exists(p)).ToList(); // Outside the lock: looking at files can be slow.
        if (gone.Count == 0) return false;
        lock (_gate)
        {
            var dropped = gone.Count(p => _apps.Remove(p));
            if (dropped > 0) _version++;
            return dropped > 0;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            if (_apps.Count == 0) return;
            _apps.Clear();
            _version++;
        }
    }

    public string ToJson() => JsonSerializer.Serialize(All);

    /// <summary>Reads a saved list. Anything unreadable gives an empty list: the programs are then closed and noted again.</summary>
    public void Load(string? json)
    {
        List<RefusedApp>? saved = null;
        try { if (!string.IsNullOrWhiteSpace(json)) saved = JsonSerializer.Deserialize<List<RefusedApp>>(json); }
        catch (JsonException) { }
        foreach (var app in saved ?? new()) if (app is { Path: not null, RuleId: not null, Name: not null }) Refuse(app.Path, app.RuleId, app.Name);
    }
}

/// <summary>
/// Counts programs that started although Windows had been asked to refuse them. One program seen again and again is
/// one start; two different ones mean Windows isn't following the list.
/// </summary>
public sealed class StartedAnyway
{
    public const int Enough = 2;
    private readonly HashSet<(int Id, long Started)> _seen = new();

    /// <summary>True once enough different programs have started.</summary>
    public bool Note(int processId, DateTime startedUtc)
    {
        lock (_seen)
        {
            _seen.Add((processId, startedUtc.Ticks));
            return _seen.Count >= Enough;
        }
    }

    public void Reset() { lock (_seen) _seen.Clear(); }
}
