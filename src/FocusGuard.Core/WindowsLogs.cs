using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace FocusGuard.Core;

public enum StoppedBy { Defender, Firewall, AppRule }

/// <summary>Something in Windows' own logs that stopped FocusGuard.</summary>
public sealed record LogFinding(DateTimeOffset At, StoppedBy By);

/// <summary>
/// Reads Windows' logs for why FocusGuard was refused something. Only looked at when that happens. Other makers' antivirus
/// programs keep their own logs, which FocusGuard can't read.
/// </summary>
public static class WindowsLogs
{
    /// <summary>Defender and app rules note each time they stop something, so what is refused now is only a moment ago in the log.</summary>
    private static readonly TimeSpan JustNow = TimeSpan.FromMinutes(5);
    /// <summary>The firewall only notes that a rule was added, which can be a while before anyone hears of it.</summary>
    private static readonly TimeSpan RuleAdded = TimeSpan.FromDays(7);

    /// <summary>The logs and the numbers of the events in them. Newer Windows 11 numbers the firewall's differently.</summary>
    public static readonly (StoppedBy By, string Log, TimeSpan Since, int[] Events)[] Places =
    {
        // An attack surface reduction rule, and controlled folder access:
        // https://learn.microsoft.com/defender-endpoint/attack-surface-reduction-windows-events
        (StoppedBy.Defender, "Microsoft-Windows-Windows Defender/Operational", JustNow, new[] { 1121, 1123 }),
        (StoppedBy.Firewall, "Microsoft-Windows-Windows Firewall With Advanced Security/Firewall", RuleAdded, new[] { 2004, 2071, 2097 }),
        (StoppedBy.AppRule, "Microsoft-Windows-AppLocker/EXE and DLL", JustNow, new[] { 8004 }),
    };

    /// <summary>The query for one of them.</summary>
    public static string Query(int[] events, TimeSpan since) =>
        $"*[System[({string.Join(" or ", events.Select(e => $"EventID={e}"))}) and TimeCreated[timediff(@SystemTime) <= {(long)since.TotalMilliseconds}]]]";

    /// <summary>What an event says, or null when it isn't about FocusGuard being stopped.</summary>
    public static LogFinding? Read(string xml)
    {
        XElement root;
        try { root = XElement.Parse(xml); }
        catch (XmlException) { return null; }
        var system = root.Elements().FirstOrDefault(e => e.Name.LocalName == "System");
        string? InSystem(string name) => system?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value;
        var time = system?.Elements().FirstOrDefault(e => e.Name.LocalName == "TimeCreated")?.Attribute("SystemTime")?.Value;
        if (!int.TryParse(InSystem("EventID"), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ||
            !DateTimeOffset.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)) return null;
        // Named either by an attribute (<Data Name="x">) or by the element itself.
        string? Value(string name) => root.Descendants().FirstOrDefault(e => (e.Attribute("Name")?.Value ?? e.Name.LocalName) == name)?.Value;
        return id switch
        {
            1121 or 1123 when IsOurs(Value("Process Name")) => new LogFinding(at, StoppedBy.Defender),
            // Action 2 is block and direction 2 is out. A rule that is off does nothing.
            2004 or 2071 or 2097 when Value("Action") == "2" && Value("Direction") == "2" && Value("Active") != "0" && IsOurs(Value("ApplicationPath")) => new LogFinding(at, StoppedBy.Firewall),
            8004 when IsOurs(Value("FullFilePath")) || IsOurs(Value("FilePath")) => new LogFinding(at, StoppedBy.AppRule),
            _ => null,
        };
    }

    private static bool IsOurs(string? path) =>
        path?.Split('\\')[^1] is { } file && file.StartsWith("FocusGuard.", StringComparison.OrdinalIgnoreCase) && file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    public static string Describe(LogFinding finding, DateTimeOffset now)
    {
        var when = LateNews.When(finding.At, now);
        return finding.By switch
        {
            StoppedBy.Defender => $"Windows' log says that Microsoft Defender stopped it ({when}).",
            StoppedBy.Firewall => $"A Windows firewall rule that blocks FocusCollie was added ({when}).",
            _ => $"Windows' log says that an app rule stopped FocusCollie ({when}).",
        };
    }
}
