using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace FocusGuard.Core;

/// <summary>Everything FocusGuard is told about a program it doesn't know, when a parent has said yes to sending.</summary>
/// <param name="Folder">The kind of folder it is in, e.g. "Program Files", never the folder itself.</param>
/// <param name="Product">The product its file says it belongs to. Empty when that says nothing new, as with the next three.</param>
/// <param name="Original">The name its maker gave the file.</param>
/// <param name="Folders">Up to four folder names below Program Files or ProgramData, e.g. "HP / Telemetry".</param>
/// <param name="Opener">The program that opens it, when a company on FocusGuard's list signed that one.</param>
public sealed record UnknownProgram(string Name, string Company, string Version, string Folder, string Sha256,
    string Product = "", string Original = "", string Folders = "", string Opener = "")
{
    /// <summary>Whether there is more to go by than versions before 0.9.2 sent.</summary>
    [JsonIgnore] public bool HasMore => (Product + Original + Folders + Opener).Length > 0;
}

/// <summary>What else a program's file says, and the name of the one that opens it (see <see cref="UnknownPrograms.OpenerName"/>).</summary>
public sealed record MoreFacts(string? Product = null, string? Original = null, string? Opener = null);

/// <summary>Where the name of a program FocusGuard doesn't know has got to.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum NameStage
{
    /// <summary>Nothing to say: it is known, or a parent has sorted it.</summary>
    None,
    /// <summary>Never sent: no company signed it, or its details may say whose PC it is.</summary>
    Private,
    /// <summary>It could be sent, but the parent hasn't said yes to sending.</summary>
    Off,
    /// <summary>The parent took it off the list.</summary>
    LeftOut,
    /// <summary>To be sent, not before <see cref="NameStatus.Due"/>.</summary>
    Due,
    /// <summary>Sent, and nothing on FocusGuard's list says what it is yet.</summary>
    Waiting,
    Answered,
    /// <summary>Looked up, but nobody could find out what it does. The parent can choose.</summary>
    NotFound,
}

public sealed record NameStatus(NameStage Stage, DateTimeOffset? Due = null)
{
    /// <summary>Whether a parent can leave it to be looked up.</summary>
    [JsonIgnore] public bool CanWait => Stage is NameStage.Due or NameStage.Waiting;
}

/// <summary>
/// Decides which unknown programs may be sent, and what about them. Nothing here says whose PC it is. Programs that no
/// company signed, and any whose details name a person or the PC, are never sent.
/// </summary>
public static class UnknownPrograms
{
    /// <summary>After a parent says yes, they have this long to change their mind or take names off the list.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(5);
    /// <summary>How long each name waits for a parent who said yes before version 0.8.0, when that was a day.</summary>
    public static readonly TimeSpan Wait = TimeSpan.FromDays(1);
    public const int MaxText = 120;
    private const int MaxFolders = 200;

    /// <param name="people">The names of the Windows accounts, their folders and the PC.</param>
    public static UnknownProgram? From(string path, string? displayName, string? publisher, string? version, string? sha256, SystemFolders folders, IEnumerable<string> people, MoreFacts? more = null)
    {
        if (Signers.Organisation(publisher) is not { Length: > 1 } company || sha256 is not { Length: 64 }) return null;
        var exe = path.Replace('/', '\\').Split('\\').Last();
        var name = NameOf(path, displayName);
        var program = new UnknownProgram(name, OneLine(company), VersionOnly(version), FolderKind(path, folders), sha256.ToLowerInvariant());
        // A fact that may name a person is left out by itself.
        string Fact(string? s) => OneLine(s ?? "") is { Length: > 1 } t && t.IndexOfAny(new[] { '\\', '/' }) < 0 && !IsPersonal(t, people) ? t : "";
        var product = Fact(more?.Product);
        program = program with
        {
            Product = string.Equals(product, name, StringComparison.OrdinalIgnoreCase) ? "" : product,
            Original = Fact(more?.Original), Folders = FolderNames(path, folders, people, company, name, product, Fact(more?.Original)), Opener = Fact(more?.Opener),
        };
        // The file's name on this PC isn't sent, but one with a person's name in it is most likely their own project.
        return IsPersonal(program.Name, people) || IsPersonal(program.Company, people) || IsPersonal(exe, people) || name.IndexOfAny(new[] { '\\', '/' }) >= 0
            ? null : program;
    }

    /// <summary>True for text with an email address in it, or the name of a person or the PC, or one word of it such as a surname.</summary>
    public static bool IsPersonal(string text, IEnumerable<string> people) =>
        text.Contains('@') || PartsOf(people).Any(p => Regex.IsMatch(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(p)}(?![\p{{L}}\p{{N}}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

    /// <summary>The same for a website's name, where words aren't kept apart: also true for "samsmithphotos.com".</summary>
    public static bool HasNameIn(string site, IReadOnlyCollection<string> people) =>
        IsPersonal(site, people) || PartsOf(people).Any(p => p.Length > 3 && site.Replace("-", "").Contains(p.Replace(" ", ""), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The names, and each longer word of them. Windows calls most PCs "DESKTOP-" or "LAPTOP-" and a code, and those two words
    /// say nothing about anyone.
    /// </summary>
    private static IEnumerable<string> PartsOf(IEnumerable<string> people) => people.Select(p => p.Trim())
        .SelectMany(p => Regex.Split(p, @"[^\p{L}\p{N}]+").Where(w => w.Length > 2 && !w.Equals("desktop", StringComparison.OrdinalIgnoreCase) && !w.Equals("laptop", StringComparison.OrdinalIgnoreCase)).Append(p))
        .Where(p => p.Length > 1).Distinct();

    public static string FolderKind(string path, SystemFolders folders)
    {
        path = path.Replace('/', '\\');
        bool In(string root) => !string.IsNullOrWhiteSpace(root) && path.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        if (path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)) return "Microsoft Store";
        if (In(folders.ProgramFiles) || In(folders.ProgramFilesX86)) return "Program Files";
        if (In(folders.Windows)) return "Windows";
        if (In(folders.ProgramData)) return "ProgramData";
        return Regex.IsMatch(path, @"^[a-z]:\\Users\\[^\\]+\\AppData\\", RegexOptions.IgnoreCase) ? "AppData" : "Another folder";
    }

    /// <summary>
    /// The folders below Program Files or ProgramData that it is in, without version numbers and codes. Empty for any other
    /// place, when one of them may name a person, and when the first isn't named after <paramref name="maker"/>, as somebody
    /// may have typed it. A folder typed below the maker's own can't be told apart, but few programs that a company signed are in one.
    /// </summary>
    /// <param name="maker">The company, product and names the program gives itself.</param>
    internal static string FolderNames(string path, SystemFolders folders, IEnumerable<string> people, params string[] maker)
    {
        if (FolderKind(path, folders) is not ("Program Files" or "ProgramData")) return "";
        path = path.Replace('/', '\\');
        var root = new[] { folders.ProgramFiles, folders.ProgramFilesX86, folders.ProgramData }.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.TrimEnd('\\') + "\\")
            .First(r => path.StartsWith(r, StringComparison.OrdinalIgnoreCase));
        var all = path[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries)[..^1];
        if (all.Length > 0 && all[0].Equals("Common Files", StringComparison.OrdinalIgnoreCase)) all = all[1..];
        var parts = PartsOf(people).Where(p => p.Length > 3).ToList();
        if (all.Length == 0 || !IsNamedAfter(all[0], maker) || all.Any(n => IsPersonal(n, people) || parts.Any(p => n.Contains(p, StringComparison.OrdinalIgnoreCase)))) return "";
        // A long number can be a customer's or a PC's own. A year is a version, as in "Adobe Photoshop 2026".
        var names = all.Select(n => Versions.Replace(n, " ")).TakeWhile(n => !Regex.IsMatch(n, @"(?!(?<!\d)20\d\d(?!\d))\d{4}"))
            .Select(n => OneLine(Regex.Replace(Codes.Replace(n, " "), @"[({\[]\s*[)}\]]", " ")).Trim(' ', '_', '-', '.')).Where(n => n.Length > 1).Take(4).ToList();
        while (string.Join(" / ", names).Length > MaxFolders) names.RemoveAt(names.Count - 1);
        return string.Join(" / ", names);
    }

    /// <summary>True when every word of a folder's name is one the program uses for itself, or a program's name starts with it.</summary>
    private static bool IsNamedAfter(string folder, string[] maker)
    {
        static List<string> Words(string s) => Regex.Split(s, @"[^\p{L}\p{N}]+").Where(w => w.Length > 0).ToList();
        var (words, theirs) = (Words(Versions.Replace(folder, " ")), maker.SelectMany(Words).ToHashSet(StringComparer.OrdinalIgnoreCase));
        var whole = string.Concat(words);
        return whole.Length > 1 && (words.All(theirs.Contains) || (whole.Length > 3 && maker.Any(m => string.Concat(Words(m)).StartsWith(whole, StringComparison.OrdinalIgnoreCase))));
    }

    private static readonly Regex Versions = new(@"[\s_.-]*(?:(?<![a-z])v(?:er(?:sion)?)?)?[\s_.-]*\d{1,9}(?:\.\d{1,9})+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>GUIDs and other codes, which could be one PC's own.</summary>
    private static readonly Regex Codes = new(
        @"[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}|(?<![a-z0-9])(?=[a-z]*\d)[0-9a-z]{16,}(?![a-z0-9])|(?<![a-z0-9])(?=[a-f]*\d)[0-9a-f]{8,}(?![a-z0-9])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// The name of the program that opens another, when it may be told: signed by a company on FocusGuard's list, and not a
    /// part of Windows, a browser, or a game, video or social app. A Store app counts only once the Store has said what it is.
    /// Null otherwise.
    /// </summary>
    public static string? OpenerName(ProgramToExplain opener, string? ownName, CategoryList categories, SystemFolders folders)
    {
        if (string.IsNullOrWhiteSpace(ownName) || opener.Facts.Publisher is not { } publisher || !KnownPrograms.Current.KnowsCompany(publisher)) return null;
        var exe = opener.Path.Replace('/', '\\').Split('\\').Last();
        if (FolderKind(opener.Path, folders) == "Windows" || Browsers.IsControlled(exe) || Browsers.IsUncontrolled(exe) || opener.Facts.HasBrowserEngine is true) return null;
        if (FolderKind(opener.Path, folders) == "Microsoft Store" && string.IsNullOrEmpty(opener.StoreCategory)) return null;
        return ProgramGuide.Explain(opener, categories, folders).Advice == Advice.SetTimes ? null : ownName;
    }

    /// <summary>What its file and folder say about a program nobody could explain, for the parent on this PC. Null when that is nothing.</summary>
    public static string? Clues(UnknownProgram? program)
    {
        if (program is not { HasMore: true }) return null;
        var clues = new List<string>();
        if (program.Product.Length > 0) clues.Add($"Its file says it’s part of {program.Product}.");
        else if (program.Folders.Length == 0 && program.Original.Length > 0) clues.Add($"Its maker named the file {program.Original}.");
        if (program.Folders.Length > 0) clues.Add($"It’s in the folder {program.Folders.Replace(" / ", ", ")}.");
        if (program.Opener.Length > 0) clues.Add($"{program.Opener} opens it.");
        return string.Join(" ", clues);
    }

    /// <summary>What a program is remembered by once it has been sent, so each goes once from a PC.</summary>
    public static string Key(UnknownProgram program) => Key(program.Name, program.Company);

    /// <summary>What it is remembered by once everything a newer version sends has gone too, so one nobody could explain is sent once more.</summary>
    public static string MoreKey(UnknownProgram program) => Key(program) + "|more";

    /// <summary>What to remember after sending it.</summary>
    public static IEnumerable<string> KeysOf(UnknownProgram program) => program.HasMore ? new[] { Key(program), MoreKey(program) } : new[] { Key(program) };

    /// <summary>The same for a program that is known by now, so there is nothing to send. Null when no company signed it.</summary>
    public static string? KeyOf(string path, string? displayName, string? publisher) =>
        Signers.Organisation(publisher) is { } company ? Key(NameOf(path, displayName), OneLine(company)) : null;

    private static string Key(string name, string company) => $"{name}|{company}".ToLowerInvariant();

    private static string NameOf(string path, string? displayName) =>
        OneLine(string.IsNullOrWhiteSpace(displayName) ? path.Replace('/', '\\').Split('\\').Last() : displayName);

    /// <summary>Where a program's name has got to, worked out on this PC from what it has sent and the list it downloads.</summary>
    /// <param name="sending">Whether the parent said yes to sending, and <paramref name="from"/> when it may start.</param>
    public static NameStatus StageOf(FoundItem item, bool? sending, DateTimeOffset? from, bool soon)
    {
        if (item.Answered) return new(item.What == ProgramGuide.NotFoundOutText ? NameStage.NotFound : NameStage.Answered);
        if (item.Known || item.Decided || item.AlwaysOpen || item.StillLooking || item.Missing) return new(NameStage.None);
        if (item.Send is null) return new(NameStage.Private);
        if (item.Sent) return new(NameStage.Waiting);
        if (item.LeftOut) return new(NameStage.LeftOut);
        if (sending != true) return new(NameStage.Off);
        var listed = item.ListedAt + (soon ? TimeSpan.Zero : Wait);
        return new(NameStage.Due, listed > from || from is null ? listed : from);
    }

    /// <summary>
    /// How many names still wait a day because the parent said yes before 0.8.0. They were promised that day, so it only
    /// ends when they press "Send them now".
    /// </summary>
    public static int WaitingADay(IEnumerable<FoundItem> items, bool? sending, DateTimeOffset? from, bool soon, DateTimeOffset now) =>
        sending != true || soon ? 0 : items.Count(i => StageOf(i, sending, from, soon) is { Stage: NameStage.Due, Due: { } due } && due > now);

    /// <summary>
    /// The next one to send: first those that are closed until they are sorted, and otherwise at random. One at a time, so
    /// what is sent doesn't say that they came from the same PC. The times in the hosting's own log could, which the privacy page says.
    /// </summary>
    public static UnknownProgram? Next(IEnumerable<FoundItem> items, IReadOnlySet<string> sent, Random random, DateTimeOffset now, bool soon) =>
        items.Where(i => i is { Send: not null, LeftOut: false, ListedAt: { } listed } && (!i.Known || i.Again) && (soon || now - listed >= Wait)).OrderByDescending(i => i.WouldClose).ThenBy(_ => random.Next())
            .Where(i => !sent.Contains(i.Again ? MoreKey(i.Send!) : Key(i.Send!))).Select(i => i.Send!).FirstOrDefault();

    private static string OneLine(string s)
    {
        s = Regex.Replace(s, @"[\s\p{C}]+", " ").Trim();
        return s.Length > MaxText ? s[..MaxText].TrimEnd() : s;
    }

    /// <summary>Only the numbers: a version can have any text after them, such as who built it.</summary>
    private static string VersionOnly(string? version) => Regex.Match(version ?? "", @"^\s*(\d{1,9}(?:[.,]\s?\d{1,9}){0,3})") is { Success: true } m
        ? m.Groups[1].Value.Replace(',', '.').Replace(" ", "") : "";
}
