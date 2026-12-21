namespace FocusGuard.Core;

/// <summary>The starting config written on first run. Parents edit it from the phone app later.</summary>
public static class DefaultConfig
{
    private const string ChromeFolder = @"\Google\Chrome\Application\";
    private const string OfficeFolder = @"\Microsoft Office\";
    private const string OfficeStoreFolder = @"\WindowsApps\Microsoft.Office.";

    /// <summary>
    /// Settings made before rules had folders: the starter Chrome and Office rules get their folders, so a program
    /// that only has the same file name doesn't count as Chrome or Word. Other rules are left as they are.
    /// </summary>
    public static LimiterConfig AddKnownFolders(LimiterConfig config)
    {
        var changed = false;
        var rules = config.Rules.Select(r =>
        {
            if (r.Kind != RuleKind.App || r.Folders.Count > 0 || r.PathContains.Count > 0 || r.Publishers.Count > 0) return r;
            List<string>? folders = r.Id switch
            {
                "chrome" when r.ExeNames.All(e => e.Equals("chrome.exe", StringComparison.OrdinalIgnoreCase)) => new() { ChromeFolder },
                "office" => new() { OfficeFolder, OfficeStoreFolder },
                _ => null,
            };
            if (folders is null) return r;
            changed = true;
            return r with { Folders = folders };
        }).ToList();
        return changed ? config with { Rules = rules } : config;
    }

    private static readonly List<DayOfWeek> Weekdays = new()
    {
        DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday,
    };

    private static readonly List<DayOfWeek> Weekend = new() { DayOfWeek.Saturday, DayOfWeek.Sunday };

    public static LimiterConfig Create() => new()
    {
        Enabled = false,
        DefaultGroup = Group.Blocked,
        Rules = new List<Rule>
        {
            new()
            {
                Id = "chrome", Name = "Google Chrome", Group = Group.Always,
                ExeNames = new() { "chrome.exe" }, Folders = new() { ChromeFolder },
            },
            new()
            {
                Id = "office", Name = "Microsoft Office", Group = Group.Always,
                ExeNames = new() { "WINWORD.EXE", "EXCEL.EXE", "POWERPNT.EXE", "ONENOTE.EXE" }, Folders = new() { OfficeFolder, OfficeStoreFolder },
            },
            new()
            {
                Id = "minecraft", Name = "Minecraft", Group = Group.Scheduled,
                ExeNames = new() { "Minecraft.Windows.exe", "MinecraftLauncher.exe" },
                PathContains = new() { @"\.minecraft\", @"\Minecraft Launcher\" },
                Schedule = new()
                {
                    new() { Days = Weekdays, Start = new TimeOnly(18, 0), End = new TimeOnly(19, 30) },
                    new() { Days = Weekend, Start = new TimeOnly(10, 0), End = new TimeOnly(20, 0) },
                },
            },
            new()
            {
                Id = "steam", Name = "Steam games", Group = Group.Blocked,
                ExeNames = new() { "steam.exe" },
                PathContains = new() { @"\Steam\steamapps\" },
                Publishers = new() { "Valve" },
            },
        },
    };
}
