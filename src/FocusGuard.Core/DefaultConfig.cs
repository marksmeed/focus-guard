namespace FocusGuard.Core;

/// <summary>The starting config written on first run. Parents edit it from the phone app later.</summary>
public static class DefaultConfig
{
    // Chrome installs for everyone in Program Files, or for one person in their AppData folder (which they can
    // write to, so there it is the Google signature that counts).
    private static List<string> ChromeFolders() => new()
    {
        @"%ProgramFiles%\Google\Chrome\Application\", @"%ProgramFiles(x86)%\Google\Chrome\Application\",
        @"\AppData\Local\Google\Chrome\Application\",
    };
    private static List<string> ChromeSigner() => new() { "O=Google LLC" };
    private static List<string> OfficeFolders() => new()
    {
        @"%ProgramFiles%\Microsoft Office\", @"%ProgramFiles(x86)%\Microsoft Office\", @"%ProgramFiles%\WindowsApps\Microsoft.Office.",
    };
    // Minecraft: Java Edition from the Microsoft Store runs its own Java from inside its package folder.
    private const string MinecraftJavaStore = @"\Microsoft.4297127D64EC6_";

    private static List<string> OfficeSigner() => new() { "O=Microsoft Corporation" };

    /// <summary>
    /// Settings made before rules had folders and signers: the starter Chrome and Office rules get them, so a
    /// program that only has the same name, or sits in a folder with the same name, doesn't count as Chrome or Word.
    /// </summary>
    public static LimiterConfig AddKnownFolders(LimiterConfig config)
    {
        var changed = false;
        var rules = config.Rules.Select(r =>
        {
            if (r.Id == "minecraft" && r.Kind == RuleKind.App && r.PathContains.Count > 0 && !r.PathContains.Contains(MinecraftJavaStore))
            {
                changed = true;
                return r with { PathContains = r.PathContains.Append(MinecraftJavaStore).ToList() };
            }
            if (r.Kind != RuleKind.App || r.SignedBy.Count > 0 || r.PathContains.Count > 0 || r.Publishers.Count > 0) return r;
            Rule? updated = r.Id switch
            {
                "chrome" when r.ExeNames.All(e => e.Equals("chrome.exe", StringComparison.OrdinalIgnoreCase)) =>
                    r with { Folders = ChromeFolders(), SignedBy = ChromeSigner() },
                "office" => r with { Folders = OfficeFolders(), SignedBy = OfficeSigner() },
                _ => null,
            };
            if (updated is null) return r;
            changed = true;
            return updated;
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
                ExeNames = new() { "chrome.exe" }, Folders = ChromeFolders(), SignedBy = ChromeSigner(),
            },
            new()
            {
                Id = "office", Name = "Microsoft Office", Group = Group.Always,
                ExeNames = new() { "WINWORD.EXE", "EXCEL.EXE", "POWERPNT.EXE", "ONENOTE.EXE" }, Folders = OfficeFolders(), SignedBy = OfficeSigner(),
            },
            new()
            {
                Id = "minecraft", Name = "Minecraft", Group = Group.Scheduled,
                ExeNames = new() { "Minecraft.Windows.exe", "MinecraftLauncher.exe" },
                PathContains = new() { @"\.minecraft\", @"\Minecraft Launcher\", MinecraftJavaStore },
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
