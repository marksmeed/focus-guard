using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FocusGuard.Core;

/// <summary>
/// The report a parent can send to FocusGuard when it closes something the PC needs. It is plain text, so the parent
/// can read exactly what will be sent. It lists programs that were closed while on no list (or that the parent has since
/// always allowed), and leaves out websites, games and other apps the parent has blocked or timed, requests, and the
/// names of people and Windows accounts.
/// </summary>
public static class AppReport
{
    public const int MaxApps = 200;
    public const int MaxNote = 1000;

    private static readonly Regex AppData = new(@"^[a-z]:\\Users\\[^\\]+(?=\\AppData\\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>One closed program, with how often and when it was last closed.</summary>
    public sealed record ClosedApp(SeenApp App, int Times, DateTimeOffset Last, bool Refused = false);

    /// <summary>What the history says about a program that Windows or the program itself didn't let FocusGuard close.</summary>
    public const string CouldNotClose = "FocusCollie tried to close it, but it is protected, so it stayed open";

    /// <summary>True for <see cref="CouldNotClose"/>, also as versions before the new name wrote it in the history.</summary>
    public static bool IsCouldNotClose(string? detail) =>
        detail is CouldNotClose or "FocusGuard tried to close it, but it is protected, so it stayed open";

    /// <summary>The "Check this" alert sent to the parent's phone when FocusGuard keeps being stopped from closing a blocked app.</summary>
    /// <param name="why">What may have stopped it.</param>
    /// <param name="error">Windows' number for why it refused.</param>
    public static string CannotCloseAlert(string why, int error) => $"{CannotClose} {why} (Windows error {error})";

    private const string CannotClose = "FocusCollie tried to close it but was stopped, so it stayed open.";

    // Versions before the new name wrote this, and their alerts are still in the history after an update.
    private const string OldCannotClose = "FocusGuard tried to close it but was stopped, so it stayed open.";

    public static bool IsCannotClose(string body) =>
        body.StartsWith(CannotClose, StringComparison.Ordinal) || body.StartsWith(OldCannotClose, StringComparison.Ordinal);

    /// <summary>The same for several apps, as one alert.</summary>
    /// <param name="body">What was said about the last of them, for why.</param>
    public static (string Title, string Body) CannotCloseSeveral(IReadOnlyList<string> names, string pcName, string body)
    {
        var said = names.Take(names.Count > 4 ? 3 : 4).Select(n => n.Length <= 16 ? n : n[..15] + "…").ToList();
        var list = names.Count > said.Count ? $"{string.Join(", ", said)} and {names.Count - said.Count} more" : $"{string.Join(", ", said.SkipLast(1))} and {said[^1]}";
        var why = body[(body.StartsWith(OldCannotClose, StringComparison.Ordinal) ? OldCannotClose : CannotClose).Length..].Split(" (Windows error ")[0].Trim();
        return ($"{names.Count} apps stayed open on {pcName}", $"FocusCollie was stopped from closing {list}. {why}");
    }

    /// <summary>The closed programs that belong in a report, most often closed first.</summary>
    public static List<ClosedApp> Closed(IEnumerable<SeenApp> apps, IEnumerable<ActivityEntry> activity)
    {
        // The history has names only: the rule's name, or the file name for an app on no list.
        var closed = activity.Where(e => e.Kind == ActivityType.Blocked)
            .GroupBy(e => e.ItemName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (Times: g.Count(), Last: g.Max(e => e.At), Refused: g.All(e => IsCouldNotClose(e.Detail))), StringComparer.OrdinalIgnoreCase);
        return apps
            .Where(a => a.Starts > 0 && (a.RuleId is null || a.Group == Group.Always || a.GroupAlways))
            .Select(a => closed.TryGetValue(Path.GetFileNameWithoutExtension(a.ExeName), out var c) ? new ClosedApp(a, c.Times, c.Last, c.Refused) : null)
            .OfType<ClosedApp>()
            .OrderByDescending(c => c.Times).ThenBy(c => c.App.Path, StringComparer.OrdinalIgnoreCase)
            .Take(MaxApps).ToList();
    }

    /// <param name="publisherOf">The signer's certificate subject for a program, or null when it isn't validly signed.</param>
    /// <param name="isLeftAlone">True for a program this version no longer closes.</param>
    /// <param name="waiting">Programs left open until a parent sorts them (see <see cref="RunningScan"/>).</param>
    /// <param name="people">The names of the Windows accounts on this PC and their folders, which are taken out.</param>
    public static string Build(string version, string windows, string antivirus, LimiterConfig config, IReadOnlyList<ClosedApp> closed, DateTimeOffset now,
        Func<string, string?> publisherOf, Func<string, bool> isLeftAlone, SystemFolders folders, IEnumerable<string> people,
        IReadOnlyList<SeenApp>? waiting = null)
    {
        var text = new StringBuilder();
        text.AppendLine($"FocusCollie {version}, {windows}");
        text.AppendLine($"Antivirus: {antivirus}");
        text.AppendLine($"Report made {Date(now)}");
        text.AppendLine($"Blocking is {(config.Enabled ? "on" : "off")}. Apps on no list are {(config.UnlistedGroup == Group.Always ? "allowed" : "blocked")}{(config.Learning is null ? "" : " while FocusCollie learns about this PC")}.");
        text.AppendLine();
        if (waiting is { Count: > 0 })
        {
            text.AppendLine($"Programs left open until they are sorted: {waiting.Count}");
            foreach (var app in waiting.Take(MaxApps)) Describe(app);
            text.AppendLine();
        }
        text.AppendLine(closed.Count == 0 ? "No programs on no list were closed in the last 30 days." : $"Programs closed in the last 30 days: {closed.Count}");
        foreach (var (app, times, last, refused) in closed)
        {
            var state = isLeftAlone(app.Path) ? "left open by this version" : app.Unchecked ? "left open until it is sorted" : app.RuleId is not null ? "always allowed by a parent" : config.Rules.FirstOrDefault(r => r.Id == app.PartOf) is { } main ? $"goes with {OneLine(main.Name)}" : PcHelpers.IsWebView(app.Path) ? "depends on the program using it" : "on no list";
            Describe(app);
            text.AppendLine($"  {(refused ? "Tried to close (it stayed open)" : "Closed")} {times} time{(times == 1 ? "" : "s")}, last on {Date(last)}. Now: {state}.");
        }
        return HidePeople(text.ToString(), people);

        void Describe(SeenApp app)
        {
            text.AppendLine();
            text.AppendLine(string.Equals(app.DisplayName, Path.GetFileNameWithoutExtension(app.ExeName), StringComparison.OrdinalIgnoreCase)
                ? app.ExeName : $"{app.ExeName} ({OneLine(app.DisplayName)})");
            text.AppendLine($"  {WhereItIs(app.Path, folders)}");
            text.AppendLine($"  Signed by: {Signer(publisherOf(app.Path))}");
        }
    }

    /// <summary>
    /// The path when it is in a folder that programs are installed in. Any other folder was named by a person, so only
    /// the file name is given.
    /// </summary>
    public static string WhereItIs(string path, SystemFolders folders)
    {
        path = path.Replace('/', '\\');
        if (AppData.IsMatch(path)) return AppData.Replace(path, @"C:\Users\(user)");
        return new[] { folders.Windows, folders.ProgramFiles, folders.ProgramFilesX86, folders.ProgramData }
            .Any(f => !string.IsNullOrWhiteSpace(f) && path.StartsWith(f.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
            ? path : @"(another folder)\" + path.Split('\\').Last();
    }

    /// <summary>Takes these names out wherever they are whole words.</summary>
    public static string HidePeople(string text, IEnumerable<string> people)
    {
        foreach (var name in people.Where(p => p.Trim().Length > 1).Select(p => p.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(p => p.Length))
            text = Regex.Replace(text, $@"(?<!\w){Regex.Escape(name)}(?!\w)", "(user)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return text;
    }

    /// <summary>The company in a certificate subject, e.g. "NVIDIA Corporation".</summary>
    private static string Signer(string? subject) =>
        subject is null ? "nobody, or not valid" : Signers.Organisation(subject) ?? "someone with no company name";

    private static string OneLine(string s) => Regex.Replace(s, @"\s+", " ").Trim();

    private static string Date(DateTimeOffset at) => at.ToString("d MMMM yyyy HH:mm", CultureInfo.InvariantCulture);
}
