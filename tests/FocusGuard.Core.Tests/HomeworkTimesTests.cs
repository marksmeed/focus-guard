using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

/// <summary>Homework mode at set times, and choosing what works in it.</summary>
public class HomeworkTimesTests
{
    private static readonly DayOfWeek[] Weekdays = { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };

    // Monday 21 December 2026.
    private static DateTimeOffset At(int hour, int minute = 0, int day = 21) => new(2026, 12, day, hour, minute, 0, TimeSpan.Zero);

    private static ScheduleWindow Window(int start, int end, params DayOfWeek[] days) =>
        new() { Days = (days.Length == 0 ? Weekdays : days).ToList(), Start = new(start, 0), End = new(end, 0) };

    private static readonly Rule Game = new() { Id = "game", Name = "Game", Group = Group.Scheduled, GroupId = "games", ExeNames = { "game.exe" } };
    private static readonly Rule Video = new() { Id = "video", Name = "Video", Group = Group.Scheduled, GroupId = "videos", ExeNames = { "video.exe" } };
    private static readonly Rule Word = new() { Id = "word", Name = "Word", Group = Group.Always, ExeNames = { "word.exe" } };
    private static readonly Rule Scratch = new() { Id = "scratch", Name = "Scratch", Group = Group.Blocked, ExeNames = { "scratch.exe" } };

    /// <summary>Homework 16:00 to 18:00 and games 16:00 to 19:00 on weekdays. Videos 17:00 to 20:00, and for homework too.</summary>
    private static LimiterConfig Config(HomeworkTimes? times = null) => new()
    {
        Enabled = true,
        Homework = times ?? new HomeworkTimes { On = true, Schedule = { Window(16, 18) } },
        Rules = { Game, Video, Word, Scratch },
        Groups =
        {
            new AppGroup { Id = "games", Name = "Games", Schedule = { Window(16, 19) } },
            new AppGroup { Id = "videos", Name = "Videos", Schedule = { Window(17, 20) }, AllowInHomework = true },
        },
    };

    private static RuleEngine Engine(LimiterConfig config, params Override[] overrides) => new(config, new LimiterState { Overrides = overrides.ToList() }, TimeZoneInfo.Utc);

    private static Override Started(OverrideKind kind, DateTimeOffset until) => new() { Kind = kind, Until = until };

    [Fact]
    public void HomeworkModeStartsAndEndsByItself()
    {
        var engine = Engine(Config());
        Assert.Null(engine.ActiveMode(At(15, 59)));
        var mode = engine.ActiveMode(At(16))!;
        Assert.Equal((OverrideKind.HomeworkMode, At(18), RuleEngine.FromTimes), (mode.Kind, mode.Until, mode.Source));
        Assert.Null(engine.ActiveMode(At(18)));
        Assert.Null(engine.ActiveMode(At(17, 0, 26))); // Saturday
        Assert.Equal(At(16, 0, 28), engine.HomeworkStartsAt(At(18, 0, 25)));

        Assert.False(engine.Evaluate(Game, At(17)).Allowed);
        Assert.True(engine.Evaluate(Game, At(18)).Allowed);
        Assert.True(engine.Evaluate(Word, At(17)).Allowed);
        Assert.True(engine.Evaluate(Video, At(16)).Allowed);
    }

    [Fact]
    public void NothingRunsWhileTheTimesOrBlockingAreOff()
    {
        Assert.Null(Engine(Config(new HomeworkTimes { Schedule = { Window(16, 18) } })).ActiveMode(At(17)));
        Assert.Null(Engine(Config() with { Enabled = false }).ActiveMode(At(17)));
        Assert.Null(Engine(Config() with { Homework = null }).HomeworkStartsAt(At(12)));
    }

    [Fact]
    public void WhatAParentStartsByHandStillCounts()
    {
        // Free time wins, and homework mode comes back when it ends.
        var free = Engine(Config(), Started(OverrideKind.FreeTime, At(17)));
        Assert.Equal(OverrideKind.FreeTime, free.ActiveMode(At(16, 30))!.Kind);
        Assert.Equal(OverrideKind.HomeworkMode, free.ActiveMode(At(17))!.Kind);
        // Started by hand, it lasts as long as the longer of the two.
        Assert.Equal(At(18), Engine(Config(), Started(OverrideKind.HomeworkMode, At(17))).ActiveMode(At(16, 30))!.Until);
        Assert.Equal(At(19), Engine(Config(), Started(OverrideKind.HomeworkMode, At(19))).ActiveMode(At(16, 30))!.Until);
        // One app a parent unlocked works.
        Assert.True(Engine(Config(), new Override { Kind = OverrideKind.UnlockItem, RuleId = "game", Until = At(17) }).Evaluate(Game, At(16, 30)).Allowed);
    }

    [Fact]
    public void EndedEarlyItStaysOffUntilThatTimeIsOver()
    {
        var engine = new RuleEngine(Config(), new LimiterState { HomeworkEndedUntil = At(18) }, TimeZoneInfo.Utc);
        Assert.Null(engine.ActiveMode(At(17)));
        Assert.True(engine.Evaluate(Game, At(17)).Allowed);
        Assert.NotNull(engine.ActiveMode(At(16, 0, 22)));
    }

    [Fact]
    public void TimesThatMeetCountAsOne()
    {
        var late = Engine(Config(new HomeworkTimes { On = true, Schedule = { Window(22, 0, DayOfWeek.Monday), Window(0, 2, DayOfWeek.Tuesday) } }));
        Assert.Equal(At(2, 0, 22), late.ActiveMode(At(23))!.Until);
        // All week long still gives an answer.
        var always = Engine(Config(new HomeworkTimes { On = true, Schedule = { Window(0, 0, Enum.GetValues<DayOfWeek>()) } }));
        Assert.True(always.ActiveMode(At(12))!.Until >= At(12, 0, 28));
        Assert.Null(always.Evaluate(Game, At(12)).NextAllowedAt);
    }

    [Fact]
    public void TheNextAllowedTimeLooksPastHomework()
    {
        var engine = Engine(Config());
        Assert.Equal(At(18), engine.Evaluate(Game, At(12)).NextAllowedAt);
        Assert.Equal(At(18), engine.Evaluate(Game, At(17)).NextAllowedAt);
        Assert.Equal(At(16), engine.Evaluate(Video, At(12)).NextAllowedAt); // For homework, an hour before its own times.
        Assert.Null(engine.Evaluate(Scratch, At(17)).NextAllowedAt); // Blocked after homework as well.
    }

    [Fact]
    public void ThereIsAWarningBeforeHomeworkStartsAndBeforeItEnds()
    {
        var engine = Engine(Config(new HomeworkTimes { On = true, Schedule = { Window(17, 18) } }) with { Rules = new() { Scratch with { AllowInHomework = true } } });
        Assert.Equal(At(17), engine.AllowedUntil(Game, At(16, 56), TimeSpan.FromMinutes(5)));
        Assert.Null(engine.AllowedUntil(Word, At(16, 56), TimeSpan.FromMinutes(5)));
        Assert.Equal(At(18), engine.AllowedUntil(Scratch with { AllowInHomework = true }, At(17, 57), TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void TheLimitIsBackWhenHomeworkEnds()
    {
        var config = Config();
        config = config with { Groups = config.Groups.Select(g => g with { DailyLimitMinutes = 60 }).ToList() };
        var engine = new RuleEngine(config, new LimiterState { Usage = new GroupUsage { Day = "2026-12-21", Seconds = { ["videos"] = 3600 } } }, TimeZoneInfo.Utc);
        Assert.True(engine.Evaluate(Video, At(17)).Allowed);
        var after = engine.Evaluate(Video, At(18));
        Assert.False(after.Allowed);
        Assert.Equal(At(16, 0, 22), after.NextAllowedAt);
    }

    [Fact]
    public void SomethingCanBeAllowedForHomeworkOnly()
    {
        var config = HomeworkRules.SetRule(Config(), "scratch", true);
        var scratch = config.Rules.Single(r => r.Id == "scratch");
        Assert.True(Engine(config).Evaluate(scratch, At(17)).Allowed);
        Assert.False(Engine(config).Evaluate(scratch, At(18)).Allowed);
        Assert.Equal(Group.Blocked, scratch.Group);
    }

    [Fact]
    public void SomethingAlwaysAllowedCanBeTakenOutAndPutBack()
    {
        var config = HomeworkRules.SetRule(Config(), "word", false);
        var word = config.Rules.Single(r => r.Id == "word");
        var closed = Engine(config).Evaluate(word, At(17));
        Assert.False(closed.Allowed);
        Assert.Equal(At(18), closed.NextAllowedAt);
        Assert.True(Engine(config).Evaluate(word, At(18)).Allowed);
        // Back to going by its group, rather than a choice of its own.
        Assert.Null(HomeworkRules.SetRule(config, "word", true).Rules.Single(r => r.Id == "word").AllowInHomework);
    }

    [Fact]
    public void OneAppCanDifferFromItsGroup()
    {
        var config = HomeworkRules.SetRule(HomeworkRules.SetRule(Config(), "game", true), "video", false);
        Assert.True(Engine(config).Evaluate(config.Rules.Single(r => r.Id == "game"), At(17)).Allowed);
        Assert.False(Engine(config).Evaluate(config.Rules.Single(r => r.Id == "video"), At(17)).Allowed);
    }

    [Fact]
    public void AnAppOnNoListGetsARuleOfItsOwn()
    {
        const string path = @"C:\Program Files\GeoGebra\geogebra.exe";
        var config = HomeworkRules.SetApp(Config(), path, null, true, "GeoGebra");
        var rule = Engine(config).MatchApp(new AppInfo(path))!;
        Assert.Equal(("GeoGebra", Group.Blocked, true), (rule.Name, rule.Group, rule.AllowInHomework));
        // Choosing for it on the Apps page starts afresh.
        var moved = RuleEditor.SetAppGroup(config, path, Group.Scheduled, null, "games");
        Assert.Null(Engine(moved).MatchApp(new AppInfo(path))!.AllowInHomework);
        // The same choice again changes nothing.
        Assert.True(Engine(RuleEditor.SetAppGroup(config, path, Group.Blocked)).MatchApp(new AppInfo(path))!.AllowInHomework);
    }

    [Fact]
    public void OneProgramCanBeAddedFromABroaderRule()
    {
        var steam = new Rule { Id = "steam", Name = "Steam games", Group = Group.Scheduled, GroupId = "games", PathContains = { @"\steamapps\" } };
        var config = Config() with { Rules = new() { steam } };
        const string path = @"D:\Steam\steamapps\common\Kerbal\ksp.exe";
        config = HomeworkRules.SetApp(config, path, steam, true, "Kerbal Space Program");
        var engine = Engine(config);
        Assert.True(engine.EvaluateApp(new AppInfo(path), At(17)).Allowed);
        Assert.Equal("games", engine.MatchApp(new AppInfo(path))!.GroupId);
        Assert.False(engine.EvaluateApp(new AppInfo(@"D:\Steam\steamapps\common\Other\other.exe"), At(17)).Allowed);
    }

    [Fact]
    public void WebsitesAndReadyMadeGroups()
    {
        var config = Config() with { WebsitesOn = true };
        config = HomeworkRules.SetSite(config, "example-notes.co.uk", true);
        Assert.True(Engine(config).EvaluateSite("www.example-notes.co.uk", At(17)).Allowed);
        Assert.False(Engine(config).EvaluateSite("www.example-notes.co.uk", At(18)).Allowed);

        var school = SchoolSites.Current.Sites.First(s => Engine(config).ListGroupOf(s) == SiteListGroups.School);
        Assert.True(Engine(config).EvaluateSite(school, At(17)).Allowed);
        var without = HomeworkRules.SetSite(config, "group:school", false);
        Assert.False(Engine(without).EvaluateSite(school, At(17)).Allowed);
        Assert.True(Engine(without).EvaluateSite(school, At(18)).Allowed);

        Assert.Throws<ArgumentException>(() => HomeworkRules.SetSite(config, "group:gambling", true));
        Assert.Throws<ArgumentException>(() => HomeworkRules.SetSite(config, "not a website", true));
    }

    [Fact]
    public void TimesAreCheckedAndSaved()
    {
        Assert.Throws<ArgumentException>(() => HomeworkTimes.Save(Config(), new HomeworkTimes { On = true }));
        Assert.Throws<ArgumentException>(() => HomeworkTimes.Save(Config(), new HomeworkTimes { Schedule = { new ScheduleWindow() } }));
        var saved = Ipc.Deserialize<LimiterConfig>(Ipc.Serialize(HomeworkTimes.Save(Config(), HomeworkTimes.Starter with { On = true })))!;
        Assert.Equal(At(18), Engine(saved).ActiveMode(At(17))!.Until);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ABrowserThatIsBlockedStaysBlockedOutsideHomework(bool allow)
    {
        const string firefox = @"C:\Program Files\Mozilla Firefox\firefox.exe";
        var config = HomeworkRules.SetApp(Config() with { DefaultGroup = Group.Always, WebsitesOn = true, OtherBrowsersBlocked = true }, firefox, null, allow);
        Assert.False(Engine(config).EvaluateApp(new AppInfo(firefox), At(20)).Allowed);
        Assert.Equal(allow, Engine(HomeworkTimes.Save(config, HomeworkTimes.Starter with { On = true })).EvaluateApp(new AppInfo(firefox), At(17)).Allowed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnAppSetWhileLearningIsStillWaitingToBeSortedAfterwards(bool allow)
    {
        const string path = @"C:\Things\thing.exe";
        var file = new AppInfo(path, Sha256: new string('A', 64));
        var learning = Learning.Start(Config(), At(9));
        var config = HomeworkRules.SetApp(learning, path, null, allow, "Thing", file);
        var rule = config.Rules.Single(r => r.Name == "Thing");
        Assert.True(rule.Unchecked);
        Assert.Equal(allow, HomeworkRules.Works(config, rule));
        Assert.Equal(learning.ProgramsChecked, config.ProgramsChecked); // The check of the running programs is still due.
        Assert.True(Learning.End(config).Rules.Single(r => r.Id == rule.Id).Unchecked);

        // With nothing to know it by, it goes by the setting for apps on no list once learning ends.
        var plain = HomeworkRules.SetApp(learning, path, null, allow, "Thing", new AppInfo(path));
        Assert.Equal(Group.Blocked, plain.Rules.Single(r => r.Name == "Thing").Group);
    }

    [Fact]
    public void AnEndingFarAheadIsIgnored()
    {
        var config = HomeworkTimes.Save(Config(), HomeworkTimes.Starter with { On = true });
        Assert.Null(new RuleEngine(config, new LimiterState { HomeworkEndedUntil = At(18) }, TimeZoneInfo.Utc).ActiveMode(At(17)));
        Assert.NotNull(new RuleEngine(config, new LimiterState { HomeworkEndedUntil = At(18).AddYears(1) }, TimeZoneInfo.Utc).ActiveMode(At(17)));
    }

    [Fact]
    public void ThePageListsWhatWorksOnce()
    {
        SeenApp App(string name, Group group, bool works, string? ruleId = null, string? groupId = null, string? ruleName = null) => new()
        {
            Path = $@"C:\{name}\{name}.exe", ExeName = name + ".exe", DisplayName = name, Group = group, GroupId = groupId, RuleId = ruleId ?? name, RuleName = ruleName ?? name, InHomework = works,
        };
        var status = new StatusInfo
        {
            Groups = Config().Groups,
            SeenApps =
            {
                App("Excel", Group.Always, true, "office", ruleName: "Microsoft Office"), App("PowerPoint", Group.Always, true, "office", ruleName: "Microsoft Office"),
                App("VLC", Group.Scheduled, true, groupId: "videos"), App("Minecraft", Group.Scheduled, false, groupId: "games"), App("Scratch", Group.Blocked, true),
            },
            Sites = { new SiteSummary { Site = "example-notes.co.uk", Name = "example-notes.co.uk", RuleId = "web-desmos", InHomework = true } },
            SiteLists = SiteListGroups.Summarise(Config(), null),
        };
        var items = HomeworkItem.From(status);
        Assert.Equal(new[] { "example-notes.co.uk", "Microsoft Office", "School and homework", "Scratch", "Videos" }, items.Where(i => i.Works).Select(i => i.Name).Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal("Blocked at other times", items.Single(i => i.Name == "Scratch").Usual);
        Assert.Contains(items, i => i is { Name: "Minecraft", Works: false, Kind: HomeworkKind.App });
        Assert.DoesNotContain(items, i => i.Name is "VLC" or "Gambling");
        Assert.Equal("office", items.Single(i => i.Name == "Microsoft Office").Set(false).RuleId);
    }
}
