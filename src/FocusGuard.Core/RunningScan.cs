namespace FocusGuard.Core;

/// <summary>A program that was running, or starts with Windows, when the PC was checked.</summary>
/// <param name="Sha256">The file's fingerprint, needed when no company signed it.</param>
public sealed record FoundProgram(string Path, string? DisplayName = null, string? Publisher = null, string? Sha256 = null);

/// <summary>
/// The check made when a parent first blocks apps that are on no list. Programs already running that FocusGuard doesn't
/// know stay open, marked "not checked yet", until a parent sorts them or the updated lists say what they are. Programs
/// that turn up later follow the parent's setting for apps on no list.
/// </summary>
public static class RunningScan
{
    public const int MaxPrograms = 300;

    /// <summary>True while apps on no list are being closed.</summary>
    public static bool ClosesUnlisted(LimiterConfig config) => config.Enabled && config.UnlistedGroup != Group.Always;

    /// <summary>True when this change starts closing apps on no list on a PC that hasn't been checked yet.</summary>
    public static bool IsDue(LimiterConfig before, LimiterConfig after) => !after.ProgramsChecked && !ClosesUnlisted(before) && ClosesUnlisted(after);

    /// <summary>
    /// True for a program the check may leave open. Browsers, games, video and social apps aren't unknown. Windows' own tools,
    /// and the programs in <see cref="KnownPrograms.AskFirst"/>, can run or show anything, so a parent chooses.
    /// </summary>
    /// <param name="storeCategory">What the Microsoft Store says it is: "" when the Store doesn't know it, null when that hasn't been asked yet.</param>
    public static bool MayLeaveOpen(string path, string? displayName, ProgramFacts facts, SystemFolders folders, CategoryList categories, string? storeCategory)
    {
        path = path.Replace('/', '\\');
        var exe = path.Split('\\').Last();
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || AppFolders.Of(path).Length == 0) return false;
        if (path.StartsWith(folders.Windows.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return false;
        if (facts.HasBrowserEngine is not false || PcHelpers.IsWebView(path)) return false;
        if (categories.GamePaths.Any(p => path.Contains(p, StringComparison.OrdinalIgnoreCase))) return false;
        if (AppCategories.StorePackage(path) is not null && storeCategory is null) return false;

        // A renamed program still gives its first name in its details.
        var names = facts.Details.Split('|').Select(d => d.Trim()).Where(d => d.Length > 0).Append(displayName?.Trim() ?? "").Append(exe).Where(d => d.Length > 0).ToList();
        foreach (var name in names)
        {
            var file = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? name[..^4] + ".exe" : name + ".exe";
            if (Browsers.IsControlled(file) || Browsers.IsUncontrolled(file)) return false;
            if (AppCategories.Suggest(categories, new AppToSort(path[..^exe.Length] + file, name, storeCategory)) is not null) return false;
            if (KnownPrograms.Current.AskFirst.Names.Contains(Stem(file), StringComparer.OrdinalIgnoreCase)) return false;
        }
        var all = string.Join(" | ", names.Append(UserFolder.Replace(path, "\\")));
        return !KnownPrograms.Current.AskFirst.Words.Any(w => all.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A person's own folder is taken out first, as their name says nothing about the program.</summary>
    private static readonly System.Text.RegularExpressions.Regex UserFolder =
        new(@"^[a-z]:\\Users\\[^\\]+\\", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>"python" from "python3.12.exe".</summary>
    internal static string Stem(string exe)
    {
        var name = exe[..^4];
        var stem = name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9', '.', '-', '_');
        return stem.Length > 0 ? stem : name;
    }

    /// <summary>Leaves these programs open until they are sorted. Any that a rule covers already keep that rule.</summary>
    public static (LimiterConfig Config, List<string> Names) LeaveOpen(LimiterConfig config, IEnumerable<FoundProgram> found)
    {
        var rules = config.Rules.ToList();
        var names = new List<string>();
        foreach (var program in found.DistinctBy(p => p.Path, StringComparer.OrdinalIgnoreCase))
        {
            if (names.Count >= MaxPrograms) break;
            if (new RuleEngine(config with { Rules = rules }, new LimiterState()).MatchApp(new AppInfo(program.Path, program.Publisher, program.Sha256)) is not null) continue;
            var company = Signers.Organisation(program.Publisher);
            if (company is null && program.Sha256 is null) continue; // Nothing to know it by.
            // An earlier mark for a file that has changed since.
            if (RuleFor(config with { Rules = rules }, program.Path) is { } old) rules.Remove(old);
            var exe = program.Path.Replace('/', '\\').Split('\\').Last();
            var name = string.IsNullOrWhiteSpace(program.DisplayName) ? Path.GetFileNameWithoutExtension(exe) : program.DisplayName.Trim();
            // At the end, so every rule a parent made still wins.
            rules.Add(new Rule
            {
                Id = RuleEditor.NewId(rules, Path.GetFileNameWithoutExtension(exe)), Name = name, Kind = RuleKind.App, Group = Group.Always, Unchecked = true,
                ExeNames = new() { exe }, Folders = new() { AppFolders.Of(program.Path) },
                SignedBy = company is not null ? new() { "O=" + company } : new(), Sha256 = company is null ? program.Sha256 : null,
            });
            names.Add(name);
        }
        return (config with { Rules = rules, ProgramsChecked = true }, names);
    }

    /// <summary>What to tell a parent who asked for the check.</summary>
    /// <param name="found">How many programs it has just left open.</param>
    /// <param name="waiting">How many are waiting to be sorted now, those included.</param>
    /// <param name="childSignedIn">False when only the programs that start with the PC could be checked.</param>
    public static string Answer(int found, int waiting, bool childSignedIn)
    {
        static string Need(int n) => n == 1 ? "1 program that needs sorting. It stays open until you choose." : $"{n} programs that need sorting. They stay open until you choose.";
        var answer = found > 0 ? $"Found {Need(found)}"
            : waiting > 0 ? $"Nothing new. {(waiting == 1 ? "1 program from before still needs" : $"{waiting} programs from before still need")} sorting."
            : childSignedIn ? "Nothing new. Every program that is running is already sorted."
            : "Nothing new.";
        return childSignedIn ? answer : answer + " Your child isn't signed in, so sign in to their account and check again.";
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
