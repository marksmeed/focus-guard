namespace FocusGuard.Core;

/// <summary>A program that was running, or starts with Windows, when the PC was checked.</summary>
public sealed record FoundProgram(string Path, string? DisplayName = null, string? Publisher = null);

/// <summary>
/// The check made when a parent first blocks apps that are on no list. Programs already running that FocusGuard doesn't
/// know stay open, marked "not checked yet", until a parent sorts them or the updated lists say what they are. Programs
/// that turn up later follow the parent's setting for apps on no list.
/// </summary>
public static class RunningScan
{
    public const int MaxPrograms = 300;

    /// <summary>Tools that run whatever they are given, so leaving one open would leave anything open.</summary>
    private static readonly HashSet<string> RunsAnything = new(StringComparer.OrdinalIgnoreCase)
    {
        "pwsh", "powershell", "cmd", "python", "pythonw", "py", "pyw", "java", "javaw", "autohotkey", "autohotkey32", "autohotkey64", "windowsterminal", "openconsole", "wt",
    };

    /// <summary>True while apps on no list are being closed.</summary>
    public static bool ClosesUnlisted(LimiterConfig config) => config.Enabled && config.DefaultGroup != Group.Always;

    /// <summary>True when this change starts closing apps on no list on a PC that hasn't been checked yet.</summary>
    public static bool IsDue(LimiterConfig before, LimiterConfig after) => !after.ProgramsChecked && !ClosesUnlisted(before) && ClosesUnlisted(after);

    /// <summary>
    /// True for a program the check may leave open. Browsers and known games, video and social apps aren't unknown, and
    /// the Windows tools that FocusGuard doesn't leave open, like others that run scripts, can run anything.
    /// </summary>
    public static bool MayLeaveOpen(string path, string? displayName, SystemFolders folders, CategoryList categories)
    {
        path = path.Replace('/', '\\');
        var exe = path.Split('\\').Last();
        return exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && AppFolders.Of(path).Length > 0
            && !path.StartsWith(folders.Windows.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)
            && !RunsAnything.Contains(Path.GetFileNameWithoutExtension(exe)) && !Browsers.IsControlled(exe) && !Browsers.IsUncontrolled(exe) && !PcHelpers.IsWebView(path)
            && AppCategories.Suggest(categories, new AppToSort(path, displayName ?? "")) is null;
    }

    /// <summary>Leaves these programs open until they are sorted. Any that a rule covers already keep that rule.</summary>
    public static (LimiterConfig Config, List<string> Names) LeaveOpen(LimiterConfig config, IEnumerable<FoundProgram> found)
    {
        var rules = config.Rules.ToList();
        var names = new List<string>();
        foreach (var program in found.DistinctBy(p => p.Path, StringComparer.OrdinalIgnoreCase))
        {
            if (names.Count >= MaxPrograms) break;
            if (new RuleEngine(config with { Rules = rules }, new LimiterState()).MatchApp(new AppInfo(program.Path, program.Publisher)) is not null) continue;
            var exe = program.Path.Replace('/', '\\').Split('\\').Last();
            var name = string.IsNullOrWhiteSpace(program.DisplayName) ? Path.GetFileNameWithoutExtension(exe) : program.DisplayName.Trim();
            // At the end, so every rule a parent made still wins.
            rules.Add(new Rule
            {
                Id = RuleEditor.NewId(rules, Path.GetFileNameWithoutExtension(exe)), Name = name, Kind = RuleKind.App, Group = Group.Always, Unchecked = true,
                ExeNames = new() { exe }, Folders = new() { AppFolders.Of(program.Path) },
                SignedBy = Signers.Organisation(program.Publisher) is { } company ? new() { "O=" + company } : new(),
            });
            names.Add(name);
        }
        return (config with { Rules = rules, ProgramsChecked = true }, names);
    }

    /// <summary>The rule that leaves this program open until it is checked, if there is one.</summary>
    public static Rule? RuleFor(LimiterConfig config, string path)
    {
        var exe = new AppInfo(path).ExeName;
        return config.Rules.FirstOrDefault(r => r.Unchecked && r.ExeNames.Contains(exe, StringComparer.OrdinalIgnoreCase) && AppFolders.Matches(r, path));
    }

    /// <summary>Takes away the marks on programs that the lists now say are left open anyway. The same instance when there are none.</summary>
    public static LimiterConfig Settle(LimiterConfig config, IEnumerable<string> leftOpenAnyway)
    {
        var done = leftOpenAnyway.Select(p => RuleFor(config, p)?.Id).OfType<string>().ToHashSet();
        return done.Count == 0 ? config : config with { Rules = config.Rules.Where(r => !done.Contains(r.Id)).ToList() };
    }

    /// <summary>The program in a command that starts with Windows, e.g. "C:\App\app.exe" from "\"C:\App\app.exe\" /background".</summary>
    public static string? ProgramIn(string? command)
    {
        command = command?.Trim() ?? "";
        if (command.StartsWith('"'))
        {
            var end = command.IndexOf('"', 1);
            command = end > 1 ? command[1..end] : "";
        }
        else
        {
            var end = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            command = end > 0 ? command[..(end + 4)] : "";
        }
        return command.Length > 3 && command[1] == ':' && command.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? command.Replace('/', '\\') : null;
    }
}
