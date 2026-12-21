using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class RuleEngineTests
{
    // Monday 21 Dec 2026 in UTC. Tests use UTC as the local zone so times read naturally.
    private static readonly DateTimeOffset Monday = new(2026, 12, 21, 0, 0, 0, TimeSpan.Zero);
    private static DateTimeOffset At(int dayOffset, int hour, int minute = 0) => Monday.AddDays(dayOffset).AddHours(hour).AddMinutes(minute);

    private static readonly List<DayOfWeek> Weekdays = new()
    {
        DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday,
    };

    private static LimiterConfig Config(Group defaultGroup = Group.Blocked) => new()
    {
        DefaultGroup = defaultGroup,
        Rules = new()
        {
            new() { Id = "word", Name = "Word", Group = Group.Always, ExeNames = new() { "WINWORD.EXE" } },
            new()
            {
                Id = "minecraft", Name = "Minecraft", Group = Group.Scheduled,
                ExeNames = new() { "Minecraft.Windows.exe" },
                Schedule = new() { new() { Days = Weekdays, Start = new(18, 0), End = new(19, 30) } },
            },
            new()
            {
                Id = "steam", Name = "Steam", Group = Group.Blocked,
                PathContains = new() { @"\Steam\steamapps\" }, Publishers = new() { "Valve" },
            },
            new() { Id = "bitesize", Name = "Bitesize", Kind = RuleKind.Site, Group = Group.Always, Domains = new() { "bbc.co.uk" } },
            new()
            {
                Id = "youtube", Name = "YouTube", Kind = RuleKind.Site, Group = Group.Scheduled, Domains = new() { "youtube.com" },
                Schedule = new() { new() { Days = Weekdays, Start = new(18, 0), End = new(19, 30) } },
            },
            new() { Id = "ytmusic", Name = "YouTube Music", Kind = RuleKind.Site, Group = Group.Always, Domains = new() { "music.youtube.com" } },
        },
    };

    private static RuleEngine Engine(LimiterConfig? config = null, params Override[] overrides) =>
        new(config ?? Config(), new LimiterState { Overrides = overrides.ToList() }, TimeZoneInfo.Utc);

    private static readonly AppInfo Word = new(@"C:\Program Files\Microsoft Office\root\Office16\WINWORD.EXE");
    private static readonly AppInfo Minecraft = new(@"C:\Program Files\WindowsApps\Microsoft.MinecraftUWP\Minecraft.Windows.exe");
    private static readonly AppInfo SteamGame = new(@"D:\Games\Steam\steamapps\common\Portal 2\portal2.exe");
    private static readonly AppInfo Unknown = new(@"C:\Users\kid\Downloads\somegame.exe");

    [Fact]
    public void AlwaysAllowedAppIsAllowedAtAnyTime()
    {
        Assert.True(Engine().EvaluateApp(Word, At(0, 3)).Allowed);
    }

    [Fact]
    public void ScheduledAppIsAllowedOnlyInsideItsWindow()
    {
        var engine = Engine();
        Assert.False(engine.EvaluateApp(Minecraft, At(0, 17, 59)).Allowed);
        Assert.True(engine.EvaluateApp(Minecraft, At(0, 18, 0)).Allowed);
        Assert.True(engine.EvaluateApp(Minecraft, At(0, 19, 29)).Allowed);
        Assert.False(engine.EvaluateApp(Minecraft, At(0, 19, 30)).Allowed);
        Assert.False(engine.EvaluateApp(Minecraft, At(5, 18, 30)).Allowed); // Saturday
    }

    [Fact]
    public void BlockedScheduledAppSaysWhenItIsNextAllowed()
    {
        var decision = Engine().EvaluateApp(Minecraft, At(4, 20)); // Friday evening
        Assert.False(decision.Allowed);
        Assert.Equal(At(7, 18), decision.NextAllowedAt); // the following Monday 18:00
    }

    [Fact]
    public void BlockedAppMatchesOnPathAndOnPublisher()
    {
        var engine = Engine();
        Assert.Equal("steam", engine.MatchApp(SteamGame)?.Id);
        Assert.Equal("steam", engine.MatchApp(new AppInfo(@"C:\Elsewhere\game.exe", "CN=Valve Corp., O=Valve Corp.")!)?.Id);
        Assert.False(engine.EvaluateApp(SteamGame, At(0, 18, 30)).Allowed);
    }

    [Fact]
    public void ExeNameMatchIgnoresCase()
    {
        Assert.Equal("word", Engine().MatchApp(new AppInfo(@"C:\x\winword.exe"))?.Id);
    }

    [Fact]
    public void UnlistedAppsFollowTheDefaultGroup()
    {
        Assert.False(Engine().EvaluateApp(Unknown, At(0, 12)).Allowed);
        Assert.True(Engine(Config(Group.Always)).EvaluateApp(Unknown, At(0, 12)).Allowed);
    }

    [Fact]
    public void FreeTimeAllowsEverythingUntilItEnds()
    {
        var engine = Engine(null, new Override { Kind = OverrideKind.FreeTime, Until = At(0, 13) });
        Assert.True(engine.EvaluateApp(SteamGame, At(0, 12)).Allowed);
        Assert.True(engine.EvaluateApp(Unknown, At(0, 12)).Allowed);
        Assert.False(engine.EvaluateApp(SteamGame, At(0, 13)).Allowed);
    }

    [Fact]
    public void HomeworkModeBlocksScheduledAppsInsideTheirWindow()
    {
        var engine = Engine(null, new Override { Kind = OverrideKind.HomeworkMode, Until = At(0, 20) });
        Assert.False(engine.EvaluateApp(Minecraft, At(0, 18, 30)).Allowed);
        Assert.True(engine.EvaluateApp(Word, At(0, 18, 30)).Allowed);
    }

    [Fact]
    public void LatestModeWinsWhenFreeTimeAndHomeworkOverlap()
    {
        var engine = Engine(null,
            new Override { Kind = OverrideKind.HomeworkMode, Until = At(0, 20) },
            new Override { Kind = OverrideKind.FreeTime, Until = At(0, 19) });
        Assert.True(engine.EvaluateApp(SteamGame, At(0, 18)).Allowed);
        Assert.False(engine.EvaluateApp(SteamGame, At(0, 19, 30)).Allowed);
    }

    [Fact]
    public void UnlockingOneItemAllowsOnlyThatItem()
    {
        var engine = Engine(null, new Override { Kind = OverrideKind.UnlockItem, RuleId = "steam", Until = At(0, 13) });
        Assert.True(engine.EvaluateApp(SteamGame, At(0, 12)).Allowed);
        Assert.False(engine.EvaluateApp(Minecraft, At(0, 12)).Allowed);
        Assert.False(engine.EvaluateApp(Unknown, At(0, 12)).Allowed);
    }

    [Fact]
    public void UnlockingOneItemWinsOverHomeworkMode()
    {
        var engine = Engine(null,
            new Override { Kind = OverrideKind.HomeworkMode, Until = At(0, 20) },
            new Override { Kind = OverrideKind.UnlockItem, RuleId = "steam", Until = At(0, 13) });
        Assert.True(engine.EvaluateApp(SteamGame, At(0, 12)).Allowed);
    }

    [Fact]
    public void UnlistedItemsCanBeUnlockedTogether()
    {
        var engine = Engine(null, new Override { Kind = OverrideKind.UnlockItem, RuleId = RuleEngine.UnlistedRuleId, Until = At(0, 13) });
        Assert.True(engine.EvaluateApp(Unknown, At(0, 12)).Allowed);
    }

    [Fact]
    public void OvernightWindowCrossesMidnight()
    {
        var config = Config() with
        {
            Rules = new()
            {
                new()
                {
                    Id = "late", Group = Group.Scheduled, ExeNames = new() { "late.exe" },
                    Schedule = new() { new() { Days = new() { DayOfWeek.Friday }, Start = new(22, 0), End = new(1, 0) } },
                },
            },
        };
        var engine = Engine(config);
        var late = new AppInfo(@"C:\late.exe");
        Assert.True(engine.EvaluateApp(late, At(4, 23)).Allowed);   // Friday 23:00
        Assert.True(engine.EvaluateApp(late, At(5, 0, 30)).Allowed); // Saturday 00:30
        Assert.False(engine.EvaluateApp(late, At(5, 1)).Allowed);    // Saturday 01:00
        Assert.False(engine.EvaluateApp(late, At(5, 23)).Allowed);   // Saturday 23:00
    }

    [Theory]
    [InlineData("www.bbc.co.uk", "bitesize")]
    [InlineData("https://www.bbc.co.uk/bitesize?x=1", "bitesize")]
    [InlineData("m.youtube.com", "youtube")]
    [InlineData("music.youtube.com", "ytmusic")]
    [InlineData("notyoutube.com", null)]
    [InlineData("YOUTUBE.COM.", "youtube")]
    public void SitesMatchDomainsAndSubdomains(string host, string? expected)
    {
        Assert.Equal(expected, Engine().MatchSite(host)?.Id);
    }

    [Fact]
    public void ScheduledSiteFollowsItsWindow()
    {
        var engine = Engine();
        Assert.False(engine.EvaluateSite("youtube.com", At(0, 16)).Allowed);
        Assert.True(engine.EvaluateSite("youtube.com", At(0, 18, 15)).Allowed);
        Assert.False(engine.EvaluateSite("example.com", At(0, 18, 15)).Allowed);
    }

    [Fact]
    public void WarnsWhenAScheduleWindowIsAboutToEnd()
    {
        var engine = Engine();
        var rule = engine.MatchApp(Minecraft);
        Assert.Equal(At(0, 19, 30), engine.AllowedUntil(rule, At(0, 19, 26), TimeSpan.FromMinutes(5)));
        Assert.Null(engine.AllowedUntil(rule, At(0, 19, 0), TimeSpan.FromMinutes(5)));   // more than 5 minutes left
        Assert.Null(engine.AllowedUntil(rule, At(0, 20, 0), TimeSpan.FromMinutes(5)));   // already blocked
    }

    [Fact]
    public void WarnsWhenExtraTimeIsAboutToEnd()
    {
        var engine = Engine(null, new Override { Kind = OverrideKind.FreeTime, Until = At(0, 12, 3) });
        Assert.Equal(At(0, 12, 3), engine.AllowedUntil(engine.MatchApp(SteamGame), At(0, 12), TimeSpan.FromMinutes(5)));
        Assert.Null(engine.AllowedUntil(engine.MatchApp(Word), At(0, 12), TimeSpan.FromMinutes(5))); // always allowed anyway
    }

    [Fact]
    public void NoWarningWhenExtraTimeEndsInsideTheAllowedWindow()
    {
        var engine = Engine(null, new Override { Kind = OverrideKind.UnlockItem, RuleId = "minecraft", Until = At(0, 18, 2) });
        Assert.Null(engine.AllowedUntil(engine.MatchApp(Minecraft), At(0, 18, 0), TimeSpan.FromMinutes(5)));
    }
}
