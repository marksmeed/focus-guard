using System.Text.RegularExpressions;

namespace FocusGuard.Core;

/// <summary>
/// Antivirus and other security software is never closed, whatever the rules or modes say.
/// Microsoft Defender is covered by <see cref="Essentials"/>. For the rest there are two ways to be sure: the program is
/// signed by a known security company, or it is signed by the same company as, and installed with, a program that Windows
/// itself is running as protected antivirus. Windows only does that for antivirus makers Microsoft has checked, so unlike
/// the list of antivirus products in Windows Security, an administrator can't add a game to it.
/// </summary>
public static class SecuritySoftware
{
    private static readonly string[] Companies =
    {
        "Avast Software s.r.o.", "AVG Technologies USA, LLC", "AVG Technologies USA, Inc.", "Gen Digital Inc.", "NortonLifeLock Inc.",
        "Symantec Corporation", "McAfee, LLC", "McAfee, Inc.", "Musarubra US LLC", "Kaspersky Lab JSC", "AO Kaspersky Lab", "Kaspersky Lab",
        "Bitdefender SRL", "ESET, spol. s r.o.", "Malwarebytes Inc.", "Malwarebytes Corporation", "Sophos Ltd", "Sophos Limited",
        "Trend Micro, Inc.", "Avira Operations GmbH & Co. KG", "Avira Operations GmbH", "F-Secure Corporation", "WithSecure Oyj",
        "Panda Security S.L.", "Webroot Inc.", "BullGuard Ltd", "G DATA Software AG", "G DATA CyberDefense AG", "Emsisoft Ltd",
        "Check Point Software Technologies Ltd.", "K7 Computing Pvt Ltd", "Quick Heal Technologies Limited",
    };

    /// <summary>Extras from the same companies that are web browsers or VPNs. The rules decide about those, as for any other.</summary>
    private static readonly Regex OrdinaryApps = new(
        @"Browser\s*(\.exe)?\s*(\||$)|(Secure|Private|Safe) Browser|SafeZone|Safepay|VPN|\b(Neo|Opera|Chromium)\b|(^|\|)\s*(chrome|browser|launcher)\.exe\s*(\||$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <param name="protectedPrograms">Paths of the programs Windows is running as protected antivirus now.</param>
    public static bool IsSecuritySoftware(string fullPath, SystemFolders folders, Func<string, ProgramFacts> facts, Func<IReadOnlyCollection<string>> protectedPrograms)
    {
        var path = (fullPath ?? "").Replace('/', '\\');
        if (TopFolder(path, folders) is null) return false;
        var (publisher, details, isBrowser) = facts(path);
        if (publisher is null || isBrowser || Signers.Organisation(publisher) is not { Length: > 0 } company) return false;
        var file = path[(path.LastIndexOf('\\') + 1)..];
        if (OrdinaryApps.IsMatch($"{file} | {details}")) return false;
        if (Companies.Any(c => Signers.IsBy(publisher, c))) return true;

        // Microsoft makes far more than antivirus, and Defender has its own rule.
        if (Signers.IsBy(publisher, "Microsoft Corporation")) return false;
        return protectedPrograms().Any(p =>
        {
            var other = p.Replace('/', '\\');
            return TopFolder(other, folders) is { } top && !top.EndsWith(@"\Common Files\", StringComparison.OrdinalIgnoreCase) &&
                   path.StartsWith(top, StringComparison.OrdinalIgnoreCase) &&
                   Signers.IsBy(facts(other).Publisher, company);
        });
    }

    /// <summary>The first folder below Program Files or ProgramData, ending in a backslash. Null when it isn't in one.</summary>
    private static string? TopFolder(string path, SystemFolders folders)
    {
        foreach (var root in new[] { folders.ProgramFiles, folders.ProgramFilesX86, folders.ProgramData })
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            var start = root.TrimEnd('\\') + "\\";
            if (!path.StartsWith(start, StringComparison.OrdinalIgnoreCase)) continue;
            var end = path.IndexOf('\\', start.Length);
            return end < 0 ? null : path[..(end + 1)];
        }
        return null;
    }
}
