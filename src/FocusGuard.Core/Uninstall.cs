using System.Text.RegularExpressions;

namespace FocusGuard.Core;

/// <summary>An app on Windows' own list of installed apps, with what removes it.</summary>
/// <param name="Name">As Windows shows it.</param>
/// <param name="Folders">Where its programs are. Empty when it doesn't say, or only names a folder that others share.</param>
/// <param name="File">Its uninstaller. Empty for a Store app, which Windows removes itself.</param>
/// <param name="Package">The full name of a Store app's package.</param>
/// <param name="Key">Its registry key, so it can be seen that it has gone.</param>
public sealed record InstalledProgram(string Name, string? Publisher, IReadOnlyList<string> Folders, string File, string Arguments, string? Package = null, string? Key = null)
{
    /// <summary>On the list of one account only, which that person can write without being an administrator.</summary>
    public bool OneAccount => Key?.StartsWith("User|", StringComparison.Ordinal) == true;
    /// <summary>A game launcher, such as Steam, that is asked to remove one of its games. It is no uninstaller, so it keeps to its own rules.</summary>
    public bool ByLauncher => Arguments.Contains("://", StringComparison.Ordinal);
}

/// <summary>One app a parent can uninstall, with the advice about it.</summary>
/// <param name="App">Its main program on the apps list.</param>
/// <param name="Why">Whether the family needs it.</param>
/// <param name="Listed">It belongs on "Not needed?". The others can only be uninstalled from their own menu.</param>
/// <param name="NotNeeded">FocusGuard's checked list says that it can probably go. Otherwise it depends on the family.</param>
/// <param name="After">What removing it does, from the same list.</param>
public sealed record UninstallOffer(InstalledProgram Program, SeenApp App, string Name, string What, string Why, bool Listed, bool NotNeeded, bool Game, string? After);

/// <summary>
/// Works out which apps a parent can uninstall and what to say about them. Nothing here removes anything: a parent presses
/// Uninstall, and the app's own uninstaller does the rest. Never offered for what the PC needs, antivirus or FocusGuard.
/// </summary>
public static class Uninstall
{
    public static readonly TimeSpan Unused = TimeSpan.FromDays(21);

    /// <summary>Programs that run whatever they are given, so one in an app's uninstall command says nothing about what would happen.</summary>
    private static readonly string[] RunsOthers = { "cmd", "powershell", "pwsh", "wscript", "cscript", "mshta", "rundll32", "regsvr32", "explorer", "conhost", "msiexec" };

    private static readonly Regex Product = new(@"\{[0-9A-Fa-f]{8}(-[0-9A-Fa-f]{4}){3}-[0-9A-Fa-f]{12}\}", RegexOptions.CultureInvariant);
    private static readonly Regex PackageName = new(@"^[A-Za-z0-9.\-]{3,50}_[0-9]+(\.[0-9]+){1,3}_[a-z0-9]{3,8}_[A-Za-z0-9.\-]{0,30}_[a-z0-9]{13}\z", RegexOptions.CultureInvariant);

    /// <summary>A Store package's full name, and nothing that could mean something else in a command.</summary>
    public static bool IsPackage(string? name) => name is not null && PackageName.IsMatch(name);

    /// <summary>What to run to uninstall an app, from its entry in the registry. Null when that can't be told for certain.</summary>
    /// <param name="key">The name of its key, which is a product code when Windows Installer installed it.</param>
    public static (string File, string Arguments)? Command(string? uninstall, bool windowsInstaller, string key, string system, Func<string, bool> exists)
    {
        var text = (uninstall ?? "").Trim();
        if (windowsInstaller || Regex.IsMatch(text, @"^(""?[^""]*\\)?msiexec(\.exe)?""?\s", RegexOptions.IgnoreCase))
        {
            // The command often opens a choice of repair and change (/I), so it is always /X, for this product only.
            var code = Product.Match(key) is { Success: true } inKey ? inKey : Product.Match(text);
            return code.Success ? (system.TrimEnd('\\') + @"\msiexec.exe", "/X" + code.Value) : null;
        }
        if (Split(text, exists) is not var (file, arguments)) return null;
        var path = file.Replace('/', '\\');
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || !Regex.IsMatch(path, @"^[A-Za-z]:\\") || path.Contains(@"\..\", StringComparison.Ordinal)) return null;
        if (RunsOthers.Contains(path.Split('\\').Last()[..^4], StringComparer.OrdinalIgnoreCase)) return null;
        return exists(path) ? (path, arguments) : null;
    }

    /// <summary>Splits the program from what it is given. Many leave out the quotes around a path with spaces in it.</summary>
    private static (string File, string Arguments)? Split(string text, Func<string, bool> exists)
    {
        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            return end > 5 && text[1..end].EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? (text[1..end], text[(end + 1)..].Trim()) : null;
        }
        for (var i = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase); i > 0; i = text.IndexOf(".exe", i + 4, StringComparison.OrdinalIgnoreCase))
            if ((i + 4 == text.Length || text[i + 4] == ' ') && exists(text[..(i + 4)])) return (text[..(i + 4)], text[(i + 4)..].Trim());
        return null;
    }

    /// <summary>The folder when it can only be one app's own: not a drive, nor one that many apps share.</summary>
    /// <param name="shared">Program Files, the Windows folder, the people's own folders and the like.</param>
    public static string? OwnFolder(string? folder, IEnumerable<string> shared)
    {
        var path = (folder ?? "").Trim().Trim('"').Replace('/', '\\').TrimEnd('\\');
        if (!Regex.IsMatch(path, @"^[A-Za-z]:\\[^\\]") || path.Contains(@"\..", StringComparison.Ordinal)) return null;
        return shared.Any(s => Below(s.TrimEnd('\\'), path) || path.Equals(s.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) ||
               path.Split('\\').Last().ToLowerInvariant() is "common files" or "programs" or "temp" ? null : path;
    }

    private static bool Below(string path, string folder) => path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>The installed app a program belongs to. Null when it can't be told, or two could be meant.</summary>
    public static InstalledProgram? Of(string path, IReadOnlyList<InstalledProgram> installed)
    {
        path = path.Replace('/', '\\');
        const string store = @"\WindowsApps\";
        if (path.IndexOf(store, StringComparison.OrdinalIgnoreCase) is >= 0 and var at)
        {
            var package = path[(at + store.Length)..].Split('\\')[0];
            return installed.FirstOrDefault(p => package.Equals(p.Package, StringComparison.OrdinalIgnoreCase));
        }
        var closest = installed.SelectMany(p => p.Folders.Where(f => Below(path, f)).Select(f => (Program: p, f.Length)))
            .GroupBy(x => x.Length).OrderByDescending(g => g.Key).FirstOrDefault()?.Select(x => x.Program).Distinct().ToList();
        return closest is { Count: 1 } ? closest[0] : null;
    }

    /// <summary>The advice for an app that is known by the name and maker Windows lists it under, as its programs may never have been seen.</summary>
    private static GuideEntry? AdviceFor(InstalledProgram program, IEnumerable<GuideEntry> advice) => program.OneAccount || program.Publisher is not { Length: > 1 } publisher ? null :
        advice.FirstOrDefault(e => e.Need is not null &&
            e.Installed.Any(n => program.Name.StartsWith(n, StringComparison.OrdinalIgnoreCase) && (program.Name.Length == n.Length || !char.IsLetterOrDigit(program.Name[n.Length]))) &&
            e.Companies.Any(c => FirstWord(c).Equals(FirstWord(publisher), StringComparison.OrdinalIgnoreCase)));

    private static string FirstWord(string text) => new(text.Trim().TakeWhile(char.IsLetterOrDigit).ToArray());

    /// <param name="found">What FocusGuard knows about each program.</param>
    /// <param name="advice">The entries of its list that go by the name Windows shows.</param>
    /// <param name="others">There are accounts on this PC that FocusGuard doesn't watch, so only some use is known.</param>
    public static List<UninstallOffer> Offers(IReadOnlyList<InstalledProgram> installed, IReadOnlyList<SeenApp> apps, IEnumerable<FoundItem> found, IReadOnlyList<GuideEntry> advice, bool others, DateTimeOffset now)
    {
        var items = found.DistinctBy(i => i.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(i => i.Path, StringComparer.OrdinalIgnoreCase);
        var parts = apps.Select(a => a.Path).Concat(items.Keys).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(p => (Path: p, Program: Of(p, installed))).Where(x => x.Program is not null).ToLookup(x => x.Program!, x => x.Path);
        var seen = apps.DistinctBy(a => a.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(a => a.Path, StringComparer.OrdinalIgnoreCase);
        var offers = new List<UninstallOffer>();
        foreach (var program in installed)
        {
            var paths = parts[program].ToList();
            var known = paths.Where(items.ContainsKey).Select(p => items[p]).ToList();
            var named = AdviceFor(program, advice);
            // One program can be a small part of a bigger app, so what is said about it only counts for the whole of a Store app.
            var item = program.Package is null ? null : known.FirstOrDefault(i => i.Need is not null);
            var (need, reason) = (named?.Need ?? item?.Need, named?.Why ?? item?.Why);
            if (need is null && paths.Count == 0) continue;
            // What the PC needs, and antivirus, is never offered. Only the programs that the advice itself is about don't count.
            if (known.Any(i => !(need is not null && i.Need is not null && i.Why == reason) && (i.AlwaysOpen || i is { Known: true, Advice: Advice.LeaveOpen, GroupId: null }))) continue;

            // The one most like the app's own name stands for it.
            var mine = paths.Where(seen.ContainsKey).Select(p => seen[p]).ToList();
            var app = mine.OrderByDescending(a => a.Path.Equals(item?.Path, StringComparison.OrdinalIgnoreCase)).ThenByDescending(a => program.Name.StartsWith(a.DisplayName, StringComparison.CurrentCultureIgnoreCase))
                .ThenByDescending(a => a.Installed).ThenByDescending(a => a.Starts).ThenBy(a => a.Path, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            item ??= app is not null && items.TryGetValue(app.Path, out var about) && (about.Need is null || need is not null) ? about : null;
            app ??= new SeenApp { Path = item?.Path ?? program.File, ExeName = (item?.Path ?? program.File).Split('\\').Last(), DisplayName = program.Name, Group = Group.Always, KeptOpen = true };

            var game = known.Any(i => i.GroupId == "games") || mine.Any(a => a.GroupId == "games");
            var unused = NotOpened(mine, others, now);
            var why = reason;
            if (need != GuideEntry.NotNeeded && unused is not null) why = why is null ? unused : $"{why} {unused}";
            if (game) why = $"{why} Uninstalling it may delete saved games.".Trim();
            offers.Add(new(program, app, named?.Name ?? (item is { Need: not null } ? item.Name : program.Package is null ? program.Name : app.DisplayName), named?.What ?? item?.What ?? "", why ?? "",
                Listed: need is not null || (unused is not null && item is { Known: true } && item.What != ProgramGuide.NotFoundOutText),
                NotNeeded: need == GuideEntry.NotNeeded, game, named?.After ?? (program.Package is null ? null : item?.After)));
        }
        return offers.OrderByDescending(o => o.NotNeeded).ThenBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Says that nothing of an app was opened for three weeks. Null when something was, or FocusGuard hasn't known it that long.</summary>
    private static string? NotOpened(IReadOnlyList<SeenApp> apps, bool others, DateTimeOffset now)
    {
        if (apps.Count == 0 || apps.Any(a => a.ListedAt is not { } listed || now - listed < Unused)) return null;
        var where = others ? "on your child’s account " : "";
        var last = apps.Where(a => a.Starts > 0).Select(a => a.LastSeen).DefaultIfEmpty(DateTimeOffset.MinValue).Max();
        if (last == DateTimeOffset.MinValue) return $"Not opened {where}since FocusCollie first saw it, on {apps.Min(a => a.ListedAt)!.Value.ToLocalTime():d MMMM}.";
        return now - last < Unused ? null : $"Not opened {where}for {(int)((now - last).TotalDays / 7)} weeks.";
    }

    /// <summary>What a parent reads before an app is removed.</summary>
    public static List<string> Before(UninstallOffer offer)
    {
        var lines = new List<string>();
        if (offer.After is { } after) lines.Add(after);
        if (!offer.Game && offer.After is null) lines.Add("What it has saved for itself, such as its settings, may be deleted.");
        lines.Add(offer.Program.Package is not null ? "Windows removes it from this account, with what the app has saved on this PC."
            : offer.Program.ByLauncher ? "Its game launcher will open and ask you to confirm. If the launcher is blocked just now, allow it first."
            : "Its own uninstaller will open. Follow its steps, and FocusCollie will check that it has gone.");
        return lines;
    }
}

/// <summary>
/// While a parent uninstalls an app, its uninstaller may run though it is on no list: blocking would close it halfway. Only
/// the uninstaller itself and what it starts, for as long as they run, and never longer than <see cref="Longest"/>.
/// </summary>
public sealed class UninstallWatch
{
    public static readonly TimeSpan Longest = TimeSpan.FromMinutes(15);
    /// <summary>How long its file may run before the Parent panel has said which process it is.</summary>
    private static readonly TimeSpan ToStart = TimeSpan.FromMinutes(2);
    /// <summary>Between one part ending and the next being seen.</summary>
    private static readonly TimeSpan Between = TimeSpan.FromSeconds(15);

    private readonly object _gate = new();
    private readonly Dictionary<int, DateTime> _parts = new();
    private string? _id, _file;
    /// <summary>The process that the Parent panel started.</summary>
    private int? _main;
    private DateTimeOffset _from, _lastRunning;
    /// <summary>When it began by Windows' own clock, which programs' start times go by and which can be wrong.</summary>
    private DateTime _clock;

    /// <summary>The name of the app being removed.</summary>
    public string? Name { get; private set; }

    /// <summary>Whether any program could be covered, so that nothing is looked up when no app is being removed.</summary>
    public bool On { get { lock (_gate) return _file is not null; } }

    /// <param name="file">The uninstaller. Null when Windows itself removes the app.</param>
    /// <param name="now">For how long it may take.</param>
    /// <param name="clock">What Windows' clock says.</param>
    /// <returns>What the Parent panel must give to say more about it.</returns>
    public string Begin(string name, string? file, DateTimeOffset now, DateTime clock)
    {
        lock (_gate)
        {
            _parts.Clear();
            (_id, _file, _main, Name) = (Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)), file, null, name);
            (_from, _clock, _lastRunning) = (now, clock, now);
            return _id;
        }
    }

    public bool Is(string? id) { lock (_gate) return id is { Length: > 0 } && id == _id; }

    /// <summary>The app has gone. Its uninstaller may still be showing its last page, so that runs on for as long as it would.</summary>
    public void Finish() { lock (_gate) (_id, Name) = (null, null); }

    /// <summary>It never started.</summary>
    public void End() { lock (_gate) { (_id, _file, Name) = (null, null, null); _parts.Clear(); } }

    /// <summary>
    /// The Parent panel has started it, perhaps long after asking, when Windows' own question was left open. From here only
    /// this process and what it starts count. Some end within a second, after starting a copy of themselves that does the work.
    /// </summary>
    public void NoteStarted(int processId, DateTime started, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_file is null || _main is not null || started < _clock.AddSeconds(-5)) return;
            _parts.Clear();
            _parts[processId] = started;
            (_main, _from, _lastRunning) = (processId, now, now);
        }
    }

    /// <summary>Whether a running program is part of the uninstall.</summary>
    /// <param name="onNoList">No rule is about it. One the uninstaller starts that has a rule, such as a browser, keeps to it.</param>
    /// <param name="startOf">When a running program started. Null for one that isn't running.</param>
    public bool Covers(int processId, string path, bool onNoList, DateTime? started, Func<int?> parent, Func<int, DateTime?> startOf, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_file is null || started is not { } start) return false;
            if (now - _from > Longest || now < _from.AddMinutes(-1)) { _file = null; return false; }
            if (_main is null)
            {
                if (now - _from > ToStart) return false; // The panel may still say that it has started.
            }
            else if (now - _lastRunning > Between)
            {
                // Windows Installer is part of Windows, so nobody asks about it. What it starts can come long after.
                if (!_parts.Any(p => startOf(p.Key) == p.Value)) { _file = null; return false; }
                _lastRunning = now;
            }
            if (start < _clock.AddSeconds(-5)) return false;
            var exe = path.Replace('/', '\\').Split('\\').Last();
            if (Browsers.IsControlled(exe) || Browsers.IsUncontrolled(exe)) return false;
            var isPart = _parts.TryGetValue(processId, out var known) && known == start;
            var itsFile = path.Equals(_file, StringComparison.OrdinalIgnoreCase) || (isPart && processId == _main);
            if (!itsFile && !onNoList) return false;
            if (!isPart && !(itsFile && _main is null) && !StartedByPart()) return false;
            _parts[processId] = start;
            _lastRunning = now;
            return true;

            bool StartedByPart()
            {
                if (parent() is not { } id || !_parts.TryGetValue(id, out var parentStart) || parentStart > start) return false;
                return startOf(id) is not { } running || running == parentStart; // Another program can have its number by now.
            }
        }
    }
}
