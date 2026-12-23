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
        config = AppGroups.AddUtilities(AddStarterApps(changed ? config with { Rules = rules } : config));
        return config.AiHelpersStarted ? config : config with { AiHelpersStarted = true };
    }

    /// <summary>
    /// Apps most children need for school, always allowed from the start. OneDrive is never closed anyway (see
    /// <see cref="Essentials"/>), and Snipping Tool is in known-programs.json. A parent can move any of these.
    /// </summary>
    private static readonly Rule[] StarterApps =
    {
        new()
        {
            Id = "google-drive", Name = "Google Drive", Group = Group.Always,
            ExeNames = new() { "GoogleDriveFS.exe", "crashpad_handler.exe" }, Folders = new() { @"%ProgramFiles%\Google\Drive File Stream\" }, SignedBy = new() { "O=Google LLC" },
        },
        new()
        {
            Id = "teams", Name = "Microsoft Teams", Group = Group.Always,
            ExeNames = new() { "ms-teams.exe", "ms-teamsupdate.exe", "msteams_autostarter.exe", "Teams.exe" },
            Folders = new() { @"%ProgramFiles%\WindowsApps\MSTeams_", @"\AppData\Local\Microsoft\Teams\current\" }, SignedBy = new() { "O=Microsoft Corporation" },
        },
        new()
        {
            Id = "zoom", Name = "Zoom", Group = Group.Always,
            // Zoom.exe also runs the meeting itself; the rest share the screen, play sound, update Zoom and so on.
            ExeNames = new()
            {
                "Zoom.exe", "Zoom_launcher.exe", "ZoomHybridConf.exe", "CptHost.exe", "CptControl.exe", "CptInstall.exe", "CptService.exe",
                "aomhost64.exe", "airhost.exe", "zWebview2Agent.exe", "zcfagent.exe", "CefAgent.exe", "zTscoder.exe", "ZoomDocConverter.exe",
                "ZoomOutlookIMPlugin.exe", "ZoomOutlookMAPI.exe", "ZoomOutlookMAPI64.exe", "zUpdater.exe", "Installer.exe", "zCrashReport.exe", "zCrashReport64.exe",
            },
            Folders = new() { @"\AppData\Roaming\Zoom\bin\", @"\AppData\Roaming\Zoom\uninstall\", @"%ProgramFiles%\Zoom\bin\", @"%ProgramFiles(x86)%\Zoom\bin\" },
            SignedBy = new() { "O=\"Zoom Communications, Inc.\"", "O=\"Zoom Video Communications, Inc.\"" },
        },
    };

    /// <summary>True for a starter app's own rule, which covers the app with its helpers and updater, so they move together.</summary>
    public static bool IsStarterApp(Rule rule) => StarterSigners(rule) is not null;

    /// <summary>The companies that sign a starter app, or null for any other rule.</summary>
    public static List<string>? StarterSigners(Rule rule) => StarterApps.FirstOrDefault(s => s.Id == rule.Id && s.ExeNames.SequenceEqual(rule.ExeNames))?.SignedBy.ToList();

    /// <summary>Adds the starter apps once. They go last, and not at all where a rule already names the app, so what a parent chose stays.</summary>
    public static LimiterConfig AddStarterApps(LimiterConfig config)
    {
        if (config.AppsStarted) return config;
        var named = config.Rules.Where(r => r.Kind == RuleKind.App).SelectMany(r => r.ExeNames).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ids = config.Rules.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = StarterApps.Where(r => !ids.Contains(r.Id) && !named.Contains(r.ExeNames[0]));
        return config with { AppsStarted = true, Rules = config.Rules.Concat(added).ToList() };
    }

    private static readonly List<DayOfWeek> Weekdays = new()
    {
        DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday,
    };

    private static readonly List<DayOfWeek> Weekend = new() { DayOfWeek.Saturday, DayOfWeek.Sunday };

    public static LimiterConfig Create() => AddStarterApps(new()
    {
        Enabled = false,
        OtherBrowsersBlocked = true,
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
    });
}
