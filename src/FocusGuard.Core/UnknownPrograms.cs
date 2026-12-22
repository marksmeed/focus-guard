using System.Text.RegularExpressions;

namespace FocusGuard.Core;

/// <summary>Everything FocusGuard is told about a program it doesn't know, when a parent has said yes to sending.</summary>
/// <param name="Folder">The kind of folder it is in, e.g. "Program Files", never the folder itself.</param>
public sealed record UnknownProgram(string Name, string Company, string Version, string Folder, string Sha256);

/// <summary>
/// Decides which unknown programs may be sent, and what about them. Nothing here says whose PC it is. Programs that no
/// company signed, and any whose details name a person or the PC, are never sent.
/// </summary>
public static class UnknownPrograms
{
    /// <summary>After a parent says yes, they have this long to read the list and change their mind.</summary>
    public static readonly TimeSpan Wait = TimeSpan.FromDays(1);
    /// <summary>A few at a time, picked at random over the following hours, so what one PC has doesn't arrive together.</summary>
    public const int MostAtOnce = 5;
    public const int MaxText = 120;

    /// <param name="people">The names of the Windows accounts, their folders and the PC.</param>
    public static UnknownProgram? From(string path, string? displayName, string? publisher, string? version, string? sha256, SystemFolders folders, IEnumerable<string> people)
    {
        if (Signers.Organisation(publisher) is not { Length: > 1 } company || sha256 is not { Length: 64 }) return null;
        var exe = path.Replace('/', '\\').Split('\\').Last();
        var name = OneLine(string.IsNullOrWhiteSpace(displayName) ? exe : displayName);
        var program = new UnknownProgram(name, OneLine(company), VersionOnly(version), FolderKind(path, folders), sha256.ToLowerInvariant());
        // The file's own name isn't sent, but one with a person's name in it is most likely their own project.
        return IsPersonal(program.Name, people) || IsPersonal(program.Company, people) || IsPersonal(exe, people) || name.IndexOfAny(new[] { '\\', '/' }) >= 0
            ? null : program;
    }

    /// <summary>True for text with an email address in it, or the name of a person or the PC.</summary>
    public static bool IsPersonal(string text, IEnumerable<string> people) =>
        text.Contains('@') || people.Select(p => p.Trim()).Where(p => p.Length > 1)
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
    public static string Key(UnknownProgram program) => $"{program.Name}|{program.Company}".ToLowerInvariant();

    /// <summary>The next few to send, picked at random.</summary>
    public static List<UnknownProgram> Next(IEnumerable<FoundItem> items, IReadOnlySet<string> sent, Random random) =>
        items.Where(i => i is { Send: not null, LeftOut: false, Known: false }).Select(i => i.Send!).DistinctBy(Key).Where(p => !sent.Contains(Key(p)))
            .OrderBy(_ => random.Next()).Take(MostAtOnce).ToList();

    private static string OneLine(string s)
    {
        s = Regex.Replace(s, @"[\s\p{C}]+", " ").Trim();
        return s.Length > MaxText ? s[..MaxText].TrimEnd() : s;
    }

    /// <summary>Only the numbers: a version can have any text after them, such as who built it.</summary>
    private static string VersionOnly(string? version) => Regex.Match(version ?? "", @"^\s*(\d{1,9}(?:[.,]\s?\d{1,9}){0,3})") is { Success: true } m
        ? m.Groups[1].Value.Replace(',', '.').Replace(" ", "") : "";
}
