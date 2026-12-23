using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace FocusGuard.Core;

/// <summary>Everything FocusGuard is told about a program it doesn't know, when a parent has said yes to sending.</summary>
/// <param name="Folder">The kind of folder it is in, e.g. "Program Files", never the folder itself.</param>
public sealed record UnknownProgram(string Name, string Company, string Version, string Folder, string Sha256);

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

    /// <param name="people">The names of the Windows accounts, their folders and the PC.</param>
    public static UnknownProgram? From(string path, string? displayName, string? publisher, string? version, string? sha256, SystemFolders folders, IEnumerable<string> people)
    {
        if (Signers.Organisation(publisher) is not { Length: > 1 } company || sha256 is not { Length: 64 }) return null;
        var exe = path.Replace('/', '\\').Split('\\').Last();
        var name = NameOf(path, displayName);
        var program = new UnknownProgram(name, OneLine(company), VersionOnly(version), FolderKind(path, folders), sha256.ToLowerInvariant());
        // The file's own name isn't sent, but one with a person's name in it is most likely their own project.
        return IsPersonal(program.Name, people) || IsPersonal(program.Company, people) || IsPersonal(exe, people) || name.IndexOfAny(new[] { '\\', '/' }) >= 0
            ? null : program;
    }

    /// <summary>True for text with an email address in it, or the name of a person or the PC, or one word of it such as a surname.</summary>
    public static bool IsPersonal(string text, IEnumerable<string> people) =>
        text.Contains('@') || people.Select(p => p.Trim()).SelectMany(p => Regex.Split(p, @"[^\p{L}\p{N}]+").Where(w => w.Length > 2).Append(p)).Where(p => p.Length > 1).Distinct()
            .Any(p => Regex.IsMatch(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(p)}(?![\p{{L}}\p{{N}}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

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

    /// <summary>What a program is remembered by once it has been sent, so each goes once from a PC.</summary>
    public static string Key(UnknownProgram program) => Key(program.Name, program.Company);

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
        items.Where(i => i is { Send: not null, LeftOut: false, Known: false, ListedAt: { } listed } && (soon || now - listed >= Wait)).OrderByDescending(i => i.WouldClose).ThenBy(_ => random.Next()).Select(i => i.Send!).DistinctBy(Key).Where(p => !sent.Contains(Key(p)))
            .FirstOrDefault();

    private static string OneLine(string s)
    {
        s = Regex.Replace(s, @"[\s\p{C}]+", " ").Trim();
        return s.Length > MaxText ? s[..MaxText].TrimEnd() : s;
    }

    /// <summary>Only the numbers: a version can have any text after them, such as who built it.</summary>
    private static string VersionOnly(string? version) => Regex.Match(version ?? "", @"^\s*(\d{1,9}(?:[.,]\s?\d{1,9}){0,3})") is { Success: true } m
        ? m.Groups[1].Value.Replace(',', '.').Replace(" ", "") : "";
}
