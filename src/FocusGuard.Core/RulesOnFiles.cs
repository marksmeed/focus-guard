using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace FocusGuard.Core;

/// <summary>A program file on this PC: where it is, and the fingerprint Windows' rules know it by (hex digits), when it could be worked out.</summary>
public sealed record ProgramFile(string Path, string? Fingerprint = null);

/// <summary>
/// Reads one of Windows' app rules and says whether it refuses any of a set of program files. What counts is what the
/// rule covers, not what it is called.
/// </summary>
public static class RulesOnFiles
{
    /// <summary>
    /// True when the rule is one that refuses, for anyone, and it covers at least one of the files: by where the file is,
    /// or by its fingerprint. A file one of the rule's exceptions covers isn't counted. A rule that can't be read covers nothing.
    /// </summary>
    public static bool Refuses(string? ruleXml, IReadOnlyList<ProgramFile> files, SystemFolders folders) => Judges(ruleXml, "Deny", files, folders);

    /// <summary>True when the rule is one that allows, for anyone, and it covers at least one of the files.</summary>
    public static bool Allows(string? ruleXml, IReadOnlyList<ProgramFile> files, SystemFolders folders) => Judges(ruleXml, "Allow", files, folders);

    /// <summary>
    /// Once a kind of file has any rules, Windows only starts what a rule allows. True when these are all the rules of one
    /// kind and some of the files are allowed by none of them (for people who aren't running as administrators). Rules that go by who made a program aren't judged here, so
    /// with one of those among them the answer is no: better silent than wrong.
    /// </summary>
    public static bool LeavesOut(IReadOnlyList<string> rulesOfOneKind, IReadOnlyList<ProgramFile> files, SystemFolders folders)
    {
        if (rulesOfOneKind.Count == 0 || files.Count == 0) return false;
        if (rulesOfOneKind.Any(r => r.Contains("FilePublisherRule", StringComparison.OrdinalIgnoreCase))) return false;
        // What only administrators are allowed doesn't count: a program a person starts the ordinary way isn't run as one.
        var forPeople = rulesOfOneKind.Where(r => !ForAdministratorsOnly(r)).ToList();
        return files.Any(file => !forPeople.Any(rule => Allows(rule, new[] { file }, folders)));
    }

    private static bool ForAdministratorsOnly(string ruleXml)
    {
        try { return string.Equals((string?)XElement.Parse(ruleXml).Attribute("UserOrGroupSid"), "S-1-5-32-544", StringComparison.OrdinalIgnoreCase); }
        catch (System.Xml.XmlException) { return false; }
    }

    private static bool Judges(string? ruleXml, string action, IReadOnlyList<ProgramFile> files, SystemFolders folders)
    {
        if (string.IsNullOrWhiteSpace(ruleXml) || ruleXml.Length > 200_000 || files.Count == 0) return false;
        XElement rule;
        try { rule = XElement.Parse(ruleXml); }
        catch (System.Xml.XmlException) { return false; }
        if (!string.Equals((string?)rule.Attribute("Action"), action, StringComparison.OrdinalIgnoreCase)) return false;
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
                        // Only the fingerprint itself counts: the name and length beside it are whatever the rule's writer put.
                        if (file.Fingerprint is { Length: > 0 } own && (string?)hash.Attribute("Data") is { } data &&
                            string.Equals(data.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? data[2..] : data, own, StringComparison.OrdinalIgnoreCase)) return true;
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
            if (Matches(candidate, file)) return true;
            // A folder named without a star at its end covers what is in it.
            if (!candidate.Contains('*') && !candidate.Contains('?') && file.StartsWith(candidate.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>* stands for any run of characters and ? for one. Takes the same short time however the pattern is written.</summary>
    private static bool Matches(string pattern, string text)
    {
        int p = 0, t = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(text[t]))) { p++; t++; }
            else if (p < pattern.Length && pattern[p] == '*') { star = p++; mark = t; }
            else if (star >= 0) { p = star + 1; t = ++mark; }
            else return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }

    /// <summary>False for a rule that can't be judged at all: not readable as a rule, or far too long.</summary>
    public static bool CanBeRead(string? ruleXml)
    {
        if (string.IsNullOrWhiteSpace(ruleXml) || ruleXml.Length > 200_000) return false;
        try { XElement.Parse(ruleXml); return true; }
        catch (System.Xml.XmlException) { return false; }
    }
}
