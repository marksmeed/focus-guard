using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class UtilitiesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 11, 0, 0, TimeSpan.Zero); // a Tuesday, outside the starter times
    private const string WinRar = @"C:\Program Files\WinRAR\WinRAR.exe";
    private const string WinRarSigner = "CN=win.rar GmbH, O=win.rar GmbH, L=Berlin, C=DE";
    private const string SevenZip = @"C:\Program Files\7-Zip\7zFM.exe";
    private static readonly ToolEntry SevenZipEntry = AppCategories.BuiltIn.Tools.Single(t => t.Name == "7-Zip");

    [Theory]
    [InlineData(Group.Always, Group.Always, false, true)]
    [InlineData(Group.Always, Group.Blocked, false, false)]
    [InlineData(Group.Always, Group.Blocked, true, true)]
    [InlineData(Group.Blocked, Group.Always, false, false)]
    [InlineData(Group.Blocked, Group.Always, true, false)]
    [InlineData(Group.Scheduled, Group.Always, false, false)] // Outside its times.
    public void APartGoesByItsAppsRuleFirst(Group app, Group unlisted, bool startedByIt, bool allowed)
    {
        var rule = new Rule { Id = "reader", Name = "Reader", Group = app, ExeNames = new() { "reader.exe" }, WithHelpers = true };
        var engine = new RuleEngine(new LimiterConfig { Enabled = true, DefaultGroup = unlisted, Rules = new() { rule } }, new LimiterState());
        var answer = engine.EvaluatePart(rule, new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero), RuleEngine.UnlistedAppId(@"C:\Reader\part.exe"), () => startedByIt);
        Assert.Equal(allowed, answer.Decision.Allowed);
    }

    private static LimiterConfig Fresh() => DefaultConfig.AddKnownFolders(AppGroups.Ensure(DefaultConfig.Create())) with { Enabled = true };

    private static LimiterConfig Sorted(LimiterConfig config, params AppToSort[] apps) => AppCategories.AutoSort(config, apps, AppCategories.BuiltIn).Config;

    private static Decision Decide(LimiterConfig config, AppInfo app, params Override[] overrides) =>
        new RuleEngine(config, new LimiterState { Overrides = overrides.ToList() }).EvaluateApp(app, Now);

    [Theory]
    [InlineData(WinRar, WinRarSigner, true)]
    [InlineData(@"C:\Program Files\Adobe\Acrobat DC\Acrobat\Acrobat.exe", "CN=Adobe Inc., O=Adobe Inc., C=US", true)]
    [InlineData(WinRar, WinRarSigner, false)] // No longer on the list: tied to the maker of the file.
    public void AToolBlockedAndThenAllowedIsTiedToItsMakersAgain(string path, string signer, bool listed)
    {
        var list = listed ? AppCategories.BuiltIn : AppCategories.BuiltIn with { Tools = new() };
        var start = Sorted(Fresh(), new AppToSort(path, "Tool", Publisher: signer));
        var before = start.Rules.Single(r => r.WithHelpers);
        LimiterConfig Put(LimiterConfig c, Group group) => ProgramGuide.Accept(c, new[] { new FoundChoice(path, group) }, _ => null, _ => signer, list);
        var blocked = Put(start, Group.Blocked);
        Assert.False(Decide(blocked, new AppInfo(path, null)).Allowed);
        foreach (var allowed in new[] { Put(blocked, Group.Always), ProgramGuide.Accept(blocked, new[] { new FoundChoice(path, Group.Scheduled, AppGroups.UtilitiesId) }, _ => null, _ => signer, list) })
        {
            Assert.Equal(before.SignedBy, allowed.Rules.Single(r => r.Id == before.Id).SignedBy);
            Assert.True(Decide(allowed, new AppInfo(path, signer)).Allowed);
            Assert.False(Decide(allowed, new AppInfo(path, null)).Allowed);
        }
    }

    private static AppGroup Utilities(LimiterConfig config) => config.Groups.Single(g => g.Id == AppGroups.UtilitiesId);

    [Fact]
    public void UtilitiesIsAddedOnceAndAlwaysAllowed()
    {
        var config = Fresh();
        Assert.True(Utilities(config).AlwaysAllowed);
        Assert.Equal(new[] { "games", "videos", "social", "utilities" }, config.Groups.Select(g => g.Id));
        Assert.All(config.Groups.Take(3), g => Assert.False(g.AlwaysAllowed));
        Assert.Same(config, DefaultConfig.AddKnownFolders(config));

        var deleted = AppGroups.Delete(config, AppGroups.UtilitiesId);
        Assert.DoesNotContain(DefaultConfig.AddKnownFolders(AppGroups.Ensure(deleted)).Groups, g => g.Id == AppGroups.UtilitiesId);
    }

    [Fact]
    public void AParentsOwnUtilitiesGroupIsLeftAsItIs()
    {
        var config = AppGroups.Save(AppGroups.Ensure(new LimiterConfig()), new AppGroup { Name = "utilities", Schedule = AppGroups.StarterSchedule() }).Config;
        var next = AppGroups.AddUtilities(config);
        Assert.Equal(config.Groups, next.Groups);
        Assert.False(Utilities(next).AlwaysAllowed);
    }

    [Fact]
    public void GoogleDriveMovesInUnlessTheParentMovedIt()
    {
        Assert.Equal(AppGroups.UtilitiesId, Fresh().Rules.Single(r => r.Id == "google-drive").GroupId);

        var chosen = AppGroups.Ensure(DefaultConfig.Create());
        chosen = RuleEditor.SetAppGroup(chosen, @"C:\Program Files\Google\Drive File Stream\1.0\GoogleDriveFS.exe", Group.Blocked);
        Assert.Equal(Group.Blocked, DefaultConfig.AddKnownFolders(chosen).Rules.Single(r => r.Id == "google-drive").Group);
    }

    [Fact]
    public void AnAppInUtilitiesIsAllowedAtAnyTimeAndInHomeworkMode()
    {
        var config = Sorted(Fresh(), new AppToSort(WinRar, "WinRAR archiver", Publisher: WinRarSigner));
        var app = new AppInfo(WinRar, WinRarSigner);
        Assert.True(Decide(config, app).Allowed);
        Assert.True(Decide(config, app, new Override { Kind = OverrideKind.HomeworkMode, Until = Now.AddHours(1) }).Allowed);
    }

    [Fact]
    public void TheDailyLimitDoesNotCountWhileAGroupIsAlwaysAllowed()
    {
        var config = Sorted(Fresh(), new AppToSort(WinRar, "WinRAR", Publisher: WinRarSigner));
        config = AppGroups.Save(config, Utilities(config) with { DailyLimitMinutes = 30 }).Config;
        var state = new LimiterState { Usage = new() { Day = "2026-12-22", Seconds = new() { [AppGroups.UtilitiesId] = 7200 } } };
        var engine = new RuleEngine(config, state);
        var app = new AppInfo(WinRar, WinRarSigner);
        Assert.True(engine.EvaluateApp(app, Now).Allowed);
        Assert.Null(engine.GroupUsingTime(engine.MatchApp(app), Now));
    }

    [Fact]
    public void TurningAlwaysAllowedOffUsesTheTimes()
    {
        var config = Sorted(Fresh(), new AppToSort(WinRar, "WinRAR", Publisher: WinRarSigner));
        config = AppGroups.Save(config, Utilities(config) with { AlwaysAllowed = false }).Config;
        Assert.False(Decide(config, new AppInfo(WinRar, WinRarSigner)).Allowed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("CN=Someone, O=Someone Else Ltd, C=GB")]
    [InlineData("CN=win.rar GmbH fan, O=Fans of win.rar GmbH, C=DE")]
    public void AProgramThatOnlyHasAToolsNameIsNotSorted(string? signer)
    {
        var config = Fresh();
        Assert.Same(config, Sorted(config, new AppToSort(WinRar, "WinRAR", Publisher: signer, Sha256: new string('A', 64))));
        // Nor does it get in through a rule made for the real one in the same folder.
        config = Sorted(config, new AppToSort(WinRar, "WinRAR", Publisher: WinRarSigner));
        Assert.False(Decide(config, new AppInfo(WinRar, signer)).Allowed);
    }

    [Fact]
    public void SortingTheSameToolAgainChangesNothing()
    {
        var apps = new[] { new AppToSort(WinRar, "WinRAR", Publisher: WinRarSigner), new AppToSort(SevenZip, "7-Zip", Sha256: SevenZipEntry.Sha256[0]) };
        var config = Sorted(Fresh(), apps);
        Assert.Same(config, Sorted(config, apps));
    }

    [Fact]
    public void AnUnsignedToolIsKnownByItsOwnFileOnly()
    {
        var config = Sorted(Fresh(), new AppToSort(SevenZip, "7-Zip File Manager", Sha256: SevenZipEntry.Sha256[0].ToUpperInvariant()));
        Assert.True(Decide(config, new AppInfo(SevenZip, null, SevenZipEntry.Sha256[0])).Allowed);
        Assert.False(Decide(config, new AppInfo(SevenZip, null, new string('0', 64))).Allowed);
        Assert.False(Decide(config, new AppInfo(SevenZip)).Allowed);

        // After an update to another version on the list, the old rule makes way.
        config = config with { Rules = config.Rules.Select(r => r.ExeNames.Contains("7zFM.exe") ? r with { AllowInHomework = false } : r).ToList() };
        config = Sorted(config, new AppToSort(SevenZip, "7-Zip File Manager", Sha256: SevenZipEntry.Sha256[1]));
        Assert.False(config.Rules.Single(r => r.ExeNames.Contains("7zFM.exe")).AllowInHomework); // The parent's choice stays.
        Assert.Equal(SevenZipEntry.Sha256[1], config.Rules.Single(r => r.ExeNames.Contains("7zFM.exe")).Sha256);
    }

    [Fact]
    public void AParentsChoiceForAToolStays()
    {
        var config = RuleEditor.SetAppGroup(Fresh(), SevenZip, Group.Blocked, "7-Zip");
        Assert.Same(config, Sorted(config, new AppToSort(SevenZip, "7-Zip", Sha256: SevenZipEntry.Sha256[0])));
    }

    [Fact]
    public void MovingAToolMovesItsHelpers()
    {
        var config = Sorted(Fresh(), new AppToSort(WinRar, "WinRAR", Publisher: WinRarSigner));
        var count = config.Rules.Count;
        config = RuleEditor.SetAppGroup(config, @"C:\Program Files\WinRAR\UnRAR.exe", Group.Blocked);
        config = RuleEditor.SetAppGroup(config, WinRar, Group.Scheduled, groupId: "games");
        Assert.Equal(count, config.Rules.Count);
        Assert.Equal("games", new RuleEngine(config, new LimiterState()).MatchApp(new AppInfo(@"C:\Program Files\WinRAR\UnRAR.exe", WinRarSigner))?.GroupId);
    }

    [Fact]
    public void BlockingAToolBlocksAChangedCopyToo()
    {
        var config = Sorted(Fresh(), new AppToSort(WinRar, "WinRAR", Publisher: WinRarSigner)) with { DefaultGroup = Group.Always };
        config = RuleEditor.SetAppGroup(config, WinRar, Group.Blocked);
        Assert.False(Decide(config, new AppInfo(WinRar)).Allowed);
    }

    [Fact]
    public void SetTimesWithoutAGroupTakesAToolOutOfUtilities()
    {
        var config = Sorted(Fresh(), new AppToSort(WinRar, "WinRAR", Publisher: WinRarSigner));
        config = RuleEditor.SetAppGroup(config, WinRar, Group.Scheduled);
        Assert.Equal("games", config.Rules.Single(r => r.Name == "WinRAR").GroupId);
        Assert.False(Decide(config, new AppInfo(WinRar)).Allowed);

        config = SiteRules.Set(config, "example.com", Group.Scheduled, AppGroups.UtilitiesId);
        config = SiteRules.Set(config, "example.com", Group.Scheduled, null);
        Assert.Equal("games", new RuleEngine(config, new LimiterState()).MatchSite("example.com")?.GroupId);
    }

    [Fact]
    public void ToolsAreNotSortedIntoAGroupWithTimes()
    {
        var config = Fresh();
        config = AppGroups.Save(config, Utilities(config) with { AlwaysAllowed = false }).Config;
        Assert.Same(config, Sorted(config, new AppToSort(WinRar, "WinRAR", Publisher: WinRarSigner)));
    }

    [Fact]
    public void DeletingAnAlwaysAllowedGroupLeavesItsAppsAllowed()
    {
        var config = Sorted(Fresh(), new AppToSort(WinRar, "WinRAR", Publisher: WinRarSigner));
        config = AppGroups.Delete(config, AppGroups.UtilitiesId);
        Assert.True(Decide(config, new AppInfo(WinRar, WinRarSigner)).Allowed);
    }

    [Fact]
    public void SetTimesWithoutAGroupNeverMeansAlwaysAllowed()
    {
        var config = Fresh();
        config = config with { Groups = config.Groups.OrderBy(g => g.Id != AppGroups.UtilitiesId).ToList() };
        config = RuleEditor.SetAppGroup(config, @"C:\Games\fun.exe", Group.Scheduled);
        Assert.Equal("games", config.Rules[0].GroupId);

        config = config with { Groups = new() { Utilities(config) }, Rules = new() { new Rule { Id = "old", Group = Group.Scheduled, GroupId = "gone", ExeNames = new() { "old.exe" } } } };
        Assert.Equal(Group.Blocked, AppGroups.Ensure(config).Rules.Single().Group);
        Assert.Throws<ArgumentException>(() => RuleEditor.SetAppGroup(config, @"C:\Games\fun.exe", Group.Scheduled));
    }

    [Fact]
    public void AMovedProgramCannotUseAnAlwaysAllowedGroup()
    {
        var config = Fresh() with { Rules = new() { new Rule { Id = "tool", Group = Group.Scheduled, GroupId = AppGroups.UtilitiesId, ExeNames = new() { "tool.exe" } } } };
        var engine = new RuleEngine(config, new LimiterState());
        Assert.Null(RunningFiles.RuleFor(new RunningFiles.Judgement(new AppInfo(@"C:\x\tool.exe"), false, true), engine));
        Assert.NotNull(RunningFiles.RuleFor(new RunningFiles.Judgement(new AppInfo(@"C:\x\tool.exe"), false, false), engine));
    }

    [Fact]
    public void TheToolListIsSound()
    {
        Assert.All(AppCategories.BuiltIn.Tools, t =>
        {
            Assert.Equal(AppGroups.UtilitiesId, t.Group);
            Assert.NotEmpty(t.ExeNames);
            Assert.True(t.SignedBy.Count > 0 || t.Sha256.Count > 0, t.Name);
            Assert.All(t.SignedBy, s => Assert.StartsWith("O=", s));
            Assert.All(t.Sha256, h => Assert.Matches("^[0-9a-f]{64}$", h));
            // Browsers have rules of their own, and one here would be open in homework mode.
            Assert.DoesNotContain(t.ExeNames, e => Browsers.IsControlled(e) || Browsers.IsUncontrolled(e));
        });
    }

    [Fact]
    public void PhonesAreToldWhichGroupsAreAlwaysAllowed()
    {
        var config = Fresh();
        var status = new StatusInfo { Groups = config.Groups, Rules = config.Rules.Select(r => new RuleSummary(r.Id, r.Name, r.Kind, r.Group, r.GroupId)).ToList() };
        Assert.True(status.IsAlways(Group.Scheduled, AppGroups.UtilitiesId));
        Assert.False(status.IsAlways(Group.Scheduled, "games"));
        var json = System.Text.Json.JsonSerializer.Serialize(PhoneSnapshots.Apps(status));
        Assert.DoesNotContain("google-drive", json); // Nothing to ask for: it is always open.
        Assert.Contains("minecraft", json);
    }
}
