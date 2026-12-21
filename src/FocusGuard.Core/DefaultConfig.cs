namespace FocusGuard.Core;

/// <summary>The starting config written on first run. Parents edit it from the phone app later.</summary>
public static class DefaultConfig
{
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
                ExeNames = new() { "chrome.exe" },
            },
            new()
            {
                Id = "office", Name = "Microsoft Office", Group = Group.Always,
                ExeNames = new() { "WINWORD.EXE", "EXCEL.EXE", "POWERPNT.EXE", "ONENOTE.EXE" },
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
