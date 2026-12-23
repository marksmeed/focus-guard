using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace FocusGuard.Core;

/// <summary>What to do about one app that starts with the PC.</summary>
public enum StartupStep
{
    /// <summary>It is already as it should be.</summary>
    Leave,
    /// <summary>Turn it off, the way Task Manager's Startup page does, remembering how it was.</summary>
    Stop,
    /// <summary>Turn it back on for now, for a parent using the PC, but remember that it is one to stop.</summary>
    Lend,
    /// <summary>Put it back as it was and forget it.</summary>
    PutBack,
    /// <summary>Someone has since chosen for themselves, so keep their choice and just forget it.</summary>
    Forget,
}

/// <summary>The program a start-up entry opens.</summary>
/// <param name="Starts">For an updater that opens the real app ("Update.exe --processStart Discord.exe"): that app's file name.</param>
public sealed record StartupCommand(string Program, string? Starts = null);

/// <summary>An app in a Store package that can start with the PC.</summary>
public sealed record StorePackageStartup(string TaskId, string Program);

/// <summary>The program a Task Scheduler task opens for the person using the PC.</summary>
/// <param name="User">The account it runs for, as a SID or a name. Null when it is for whoever is signed in.</param>
public sealed record ScheduledProgram(string? User, string Command, string Arguments)
{
    /// <summary>
    /// Reads a task. Null for one that runs out of sight, as Windows or with a saved password: FocusGuard doesn't close
    /// those, so it doesn't stop them either. Null too for one that does several things, or something else than open a program.
    /// </summary>
    public static ScheduledProgram? Read(XDocument task)
    {
        static string? Text(XElement? parent, string name) =>
            parent?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() is { Length: > 0 } text ? text : null;
        XElement? Part(string name) => task.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == name);

        var actions = Part("Actions")?.Elements().ToList();
        if (actions is not [{ Name.LocalName: "Exec" } exec] || Text(exec, "Command") is not { } command) return null;
        var principals = Part("Principals")?.Elements().ToList();
        if (principals is not [var principal]) return null;
        var user = Text(principal, "UserId");
        if (Text(principal, "GroupId") is null && (user is null || Text(principal, "LogonType") is not "InteractiveToken")) return null;
        return new ScheduledProgram(user, command, Text(exec, "Arguments") ?? "");
    }
}

/// <summary>What FocusGuard notes about an entry it turned off.</summary>
/// <param name="Before">How Windows had it.</param>
/// <param name="ShownName">The name to show a parent.</param>
/// <param name="Program">The program it opens. Null in notes made before 0.7.9, until it is next looked at.</param>
public sealed record StartupNote(byte[] Before, string ShownName, string? Program)
{
    /// <summary>"hex;name|C:\path". A path can't hold a "|", so the last one is where it starts.</summary>
    public string Write() => $"{Convert.ToHexString(Before)};{ShownName}{(Program is null ? "" : "|" + Program)}";

    public static StartupNote? Read(string text)
    {
        var cut = text.IndexOf(';');
        if (cut < 0) return null;
        byte[] before;
        try { before = Convert.FromHexString(text[..cut]); }
        catch (FormatException) { before = Array.Empty<byte>(); }
        var rest = text[(cut + 1)..];
        var bar = rest.LastIndexOf('|');
        return bar < 0 ? new StartupNote(before, rest, null) : new StartupNote(before, rest[..bar], rest[(bar + 1)..]);
    }
}

/// <summary>Decides which apps may start with the PC. The Windows parts are in the service's StartupItems.</summary>
public static class StartupApps
{
    /// <summary>
    /// True for an app the rules don't always allow: blocked, only at set times, or on no list while those are blocked.
    /// Free time and unlocks don't count, because they will have ended by the next time the PC starts.
    /// </summary>
    public static bool ShouldStop(RuleEngine engine, AppInfo app)
    {
        var rule = engine.MatchApp(app);
        return !engine.IsAlways(rule) && engine.GroupForPath(rule, app.FullPath) != Group.Always;
    }

    /// <param name="stop">The app shouldn't start with the PC.</param>
    /// <param name="parentHere">The entry is shared by every account, and only a parent is using the PC.</param>
    /// <param name="noted">FocusGuard turned it off at some point and hasn't put it back.</param>
    /// <param name="off">Windows has it turned off now.</param>
    /// <param name="ours">It is FocusGuard's own "off", not one chosen in Task Manager or Settings.</param>
    public static StartupStep Decide(bool stop, bool parentHere, bool noted, bool off, bool ours)
    {
        var turnedOffByUs = noted && off && ours;
        if (!stop) return turnedOffByUs ? StartupStep.PutBack : noted ? StartupStep.Forget : StartupStep.Leave;
        if (parentHere) return turnedOffByUs ? StartupStep.Lend : StartupStep.Leave;
        return off ? StartupStep.Leave : StartupStep.Stop;
    }

    /// <summary>
    /// True when the Apps page should say this app won't start with the PC. One the parent has just allowed doesn't say it,
    /// even in the moment before it is put back.
    /// </summary>
    /// <param name="programs">The programs FocusGuard has kept from starting with the PC.</param>
    public static bool IsStopped(SeenApp app, IReadOnlyCollection<string> programs)
    {
        if (app.Group == Group.Always || app.GroupAlways) return false;
        // A Store app often has a small program of its own for starting with the PC, and its folder changes with every version.
        var package = PackageOf(app.Path);
        return programs.Any(p => string.Equals(p, app.Path, StringComparison.OrdinalIgnoreCase) ||
            (package is not null && string.Equals(package, PackageOf(p), StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The package family of a program in the Store apps folder, or null.</summary>
    private static string? PackageOf(string path) =>
        InStoreFolder.Match(path) is { Success: true } m ? $"{m.Groups[1].Value}_{m.Groups[2].Value}" : null;

    private static readonly Regex InStoreFolder = new(@"^[A-Z]:\\Program Files\\WindowsApps\\([^\\_]+)_[^\\]*_([^\\_]+)\\", RegexOptions.IgnoreCase);

    private static readonly Regex ProcessStart = new(@"--processStart(?:AndWait)?[ =]+""?([^""\\/:]+?\.exe)", RegexOptions.IgnoreCase);

    /// <summary>
    /// The program in a start-up command line, or null when it isn't a program file on this PC. Without quotes, a path
    /// with spaces is read the way Windows does: the shortest part that is a file.
    /// </summary>
    public static StartupCommand? Read(string? command, Func<string, bool> exists)
    {
        var text = (command ?? "").Trim();
        string? program = null;
        var rest = "";
        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            if (end < 0) return null;
            program = WithExe(text[1..end], exists);
            rest = text[(end + 1)..];
        }
        else
        {
            for (var end = text.IndexOf(' '); program is null; end = text.IndexOf(' ', end + 1))
            {
                program = WithExe(end < 0 ? text : text[..end], exists);
                rest = end < 0 ? "" : text[end..];
                if (end < 0) break;
            }
        }
        if (program is null) return null;
        var starts = program.EndsWith(@"\Update.exe", StringComparison.OrdinalIgnoreCase) && ProcessStart.Match(rest) is { Success: true } m
            ? m.Groups[1].Value : null;
        return new StartupCommand(program, starts);
    }

    /// <summary>Only whole paths on a drive: looking for a file on another computer would sign in to it as this PC.</summary>
    private static string? WithExe(string path, Func<string, bool> exists)
    {
        path = path.Trim().Replace('/', '\\');
        if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\') return null;
        if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return exists(path) ? path : null;
        return exists(path + ".exe") ? path + ".exe" : null;
    }

    /// <summary>True for a Store package family name, "Name_PublisherId". It comes from the child's settings and goes into a file search.</summary>
    public static bool IsPackageFamily(string name) => Regex.IsMatch(name, @"^[A-Za-z0-9.-]+_[A-Za-z0-9]+\z");

    /// <summary>The start-up tasks in a Store package's AppxManifest.xml, with the program each one opens.</summary>
    public static List<StorePackageStartup> InManifest(XDocument manifest, string folder)
    {
        var found = new List<StorePackageStartup>();
        foreach (var task in manifest.Descendants().Where(e => e.Name.LocalName == "StartupTask"))
        {
            var id = task.Attribute("TaskId")?.Value;
            var exe = task.Ancestors().Select(a => a.Attribute("Executable")?.Value).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
            if (string.IsNullOrWhiteSpace(id) || exe is null) continue;
            found.Add(new StorePackageStartup(id, folder.TrimEnd('\\') + "\\" + exe.Replace('/', '\\')));
        }
        return found;
    }

    /// <summary>"Steam", "Steam and Discord", or "Steam, Discord, Epic Games Launcher and 2 more".</summary>
    public static string Names(IReadOnlyCollection<string> names, int most = 3)
    {
        var list = names.Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (list.Count <= 1) return list.FirstOrDefault() ?? "";
        return list.Count <= most ? $"{string.Join(", ", list.Take(list.Count - 1))} and {list[^1]}"
            : $"{string.Join(", ", list.Take(most))} and {list.Count - most} more";
    }
}
