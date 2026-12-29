using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace FocusGuard.Core;

/// <summary>
/// The Windows edition and version, and the antivirus, in words. For working out what went wrong on a PC: it is shown in
/// About and goes in reports and Setup's "Copy details". Setup is built with this file too, so it keeps to what .NET Framework 4.8 has.
/// </summary>
public static class PcFacts
{
    /// <summary>Where Windows keeps what <see cref="Windows"/> reads, under HKEY_LOCAL_MACHINE.</summary>
    public const string WindowsKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";

    /// <summary>The first build of Windows 11. Its registry still says "Windows 10" in ProductName.</summary>
    private const int FirstWindows11 = 22000;

    /// <summary>For example "Windows 11 Pro 24H2 (build 26100.4652)".</summary>
    /// <param name="value">Reads a value of <see cref="WindowsKey"/>.</param>
    public static string Windows(Func<string, object?> value)
    {
        var build = Text(value("CurrentBuildNumber")) ?? Text(value("CurrentBuild"));
        var product = Text(value("ProductName"));
        string name;
        if (product?.IndexOf("Server", StringComparison.OrdinalIgnoreCase) >= 0) name = product;
        else if (!int.TryParse(build, NumberStyles.None, CultureInfo.InvariantCulture, out var number)) name = product ?? "Windows";
        else name = $"Windows {(number >= FirstWindows11 ? "11" : "10")} {Edition(Text(value("EditionID")))}".TrimEnd();
        // ReleaseId stopped at 2009, so it only counts where there is nothing newer.
        if ((Text(value("DisplayVersion")) ?? Text(value("ReleaseId"))) is { } version) name += " " + version;
        if (build is null) return name;
        return $"{name} (build {build}{(value("UBR") is int update ? "." + update.ToString(CultureInfo.InvariantCulture) : "")})";
    }

    /// <summary>The edition as Windows' Settings names it. One that isn't known keeps Windows' own word for it.</summary>
    private static string? Edition(string? id) => id switch
    {
        "Core" => "Home",
        "CoreN" => "Home N",
        "CoreSingleLanguage" => "Home Single Language",
        "CoreCountrySpecific" => "Home China",
        "Professional" => "Pro",
        "ProfessionalN" => "Pro N",
        "ProfessionalWorkstation" => "Pro for Workstations",
        "ProfessionalEducation" => "Pro Education",
        "EnterpriseS" => "Enterprise LTSC",
        _ => id,
    };

    /// <summary>For example "ESET Security (on), Microsoft Defender Antivirus (off)".</summary>
    /// <param name="listed">Each by the name it gives Windows, with what Windows says about it (null when it doesn't say). Null when Windows gave no list.</param>
    /// <param name="known">The antivirus FocusGuard found itself, for when Windows has no list.</param>
    public static string Antivirus(IReadOnlyList<(string Name, string? State)>? listed, IReadOnlyList<string>? known = null)
    {
        if (listed is { Count: > 0 })
            return string.Join(", ", listed.Select(a => a.State is null ? a.Name : $"{a.Name} ({a.State})").Distinct());
        if (known is { Count: > 0 }) return string.Join(", ", known);
        return listed is null ? "not known (Windows gave no list)" : "none listed by Windows";
    }

    /// <summary>What "Copy details" in About puts on the clipboard.</summary>
    public static string Copy(string version, string windows, string antivirus) => $"FocusCollie {version}\r\n{windows}\r\nAntivirus: {antivirus}";

    private static string? Text(object? value) => value is string s && s.Trim().Length > 0 ? s.Trim() : null;
}
