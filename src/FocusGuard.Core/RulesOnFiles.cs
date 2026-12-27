using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace FocusGuard.Core;

/// <summary>A program file on this PC: where it is and how long it is.</summary>
public sealed record ProgramFile(string Path, long Length);

/// <summary>
/// Reads one of Windows' app rules and says whether it refuses any of a set of program files. What counts is what the
/// rule covers, not what it is called.
/// </summary>
public static class RulesOnFiles
{
    /// <summary>
    /// True when the rule is one that refuses, for anyone, and it covers at least one of the files: by where the file is,
    /// or by a fingerprint taken from a file of that name and length. A file one of the rule's exceptions covers isn't counted.
    /// A rule that can't be read covers nothing.
    /// </summary>
    public static bool Refuses(string? ruleXml, IReadOnlyList<ProgramFile> files, SystemFolders folders)
    {
        if (string.IsNullOrWhiteSpace(ruleXml) || ruleXml.Length > 200_000 || files.Count == 0) return false;
        XElement rule;
        try { rule = XElement.Parse(ruleXml); }
        catch (System.Xml.XmlException) { return false; }
        if (!string.Equals((string?)rule.Attribute("Action"), "Deny", StringComparison.OrdinalIgnoreCase)) return false;
        var conditions = rule.Elements().FirstOrDefault(e => e.Name.LocalName == "Conditions");
        var exceptions = rule.Elements().FirstOrDefault(e => e.Name.LocalName == "Exceptions");
        if (conditions is null) return false;
        return files.Any(file => Covers(conditions, file, folders) && !(exceptions is not null && Covers(exceptions, file, folders)));
    }

    private static bool Covers(XElement conditions, ProgramFile file, SystemFolders folders)
    {
        foreach (var condition in conditions.Elements())
            switch (condition.Name.LocalName)
            {
                case "FilePathCondition":
                    if (PathCovers((string?)condition.Attribute("Path"), file.Path, folders)) return true;
                    break;
                case "FileHashCondition":
                    foreach (var hash in condition.Elements().Where(e => e.Name.LocalName == "FileHash"))
                        if (string.Equals((string?)hash.Attribute("SourceFileName"), FileName(file.Path), StringComparison.OrdinalIgnoreCase) &&
                            long.TryParse((string?)hash.Attribute("SourceFileLength"), out var length) && length == file.Length) return true;
                    break;
            }
        return false;
    }

    /// <summary>Whether a path as Windows' rules write it, with their own names for folders and * and ?, covers a file.</summary>
    internal static bool PathCovers(string? pattern, string file, SystemFolders folders)
    {
        if (string.IsNullOrWhiteSpace(pattern) || pattern.Length > 1000) return false;
        pattern = pattern.Trim();
        var drive = folders.Windows.Length >= 2 ? folders.Windows[..2] : "C:";
        var windows = folders.Windows.TrimEnd('\\');
        var starts = new (string Name, string[] Folders)[]
        {
            ("%PROGRAMFILES%", new[] { folders.ProgramFiles.TrimEnd('\\'), folders.ProgramFilesX86.TrimEnd('\\') }),
            ("%OSDRIVE%", new[] { drive }),
            ("%WINDIR%", new[] { windows }),
            ("%SYSTEM32%", new[] { windows + @"\System32", windows + @"\SysWOW64" }),
            // Discs and sticks: no program of an installed app is there.
            ("%REMOVABLE%", Array.Empty<string>()),
            ("%HOT%", Array.Empty<string>()),
        };
        var candidates = new List<string>();
        var named = starts.FirstOrDefault(s => pattern.StartsWith(s.Name, StringComparison.OrdinalIgnoreCase));
        if (named.Name is null) candidates.Add(pattern);
        else candidates.AddRange(named.Folders.Select(f => f + pattern[named.Name.Length..]));
        foreach (var candidate in candidates)
        {
            var regex = "^" + Regex.Escape(candidate).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
            try { if (Regex.IsMatch(file, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200))) return true; }
            catch (RegexMatchTimeoutException) { /* Counts as not covering. */ }
            // A folder named without a star at its end covers what is in it.
            if (!candidate.Contains('*') && !candidate.Contains('?') && file.StartsWith(candidate.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static string FileName(string path) => path[(path.LastIndexOf('\\') + 1)..];
}
