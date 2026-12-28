using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class OwnChangesTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
    private const string Roblox = @"C:\Games\Roblox\RobloxPlayerBeta.exe";
    private static readonly AppToSort App = new(Roblox, "Roblox");

    private static LimiterConfig Fresh() => AppGroups.Ensure(new LimiterConfig());
    private static ActivityEntry Entry(string name, DateTimeOffset at, ActivityType kind = ActivityType.Changed) => new(at, kind, name);
    private static Rule? RuleOf(LimiterConfig config) => new RuleEngine(config, new LimiterState()).MatchApp(new AppInfo(Roblox));

    [Fact]
    public void Undoing_a_sort_takes_the_app_off_the_list_and_it_is_not_sorted_again()
    {
        var (config, sorted) = AppCategories.AutoSort(Fresh(), new[] { App }, AppCategories.BuiltIn);
        var (undone, rule) = OwnChanges.Undo(config, sorted.Single().RuleId);
        Assert.Equal("Roblox", rule.Name);
        Assert.Null(RuleOf(undone));
        Assert.Empty(AppCategories.AutoSort(undone, new[] { App }, AppCategories.BuiltIn).Sorted);
        // The same name in another folder is a different app.
        Assert.Single(AppCategories.AutoSort(undone, new[] { new AppToSort(@"D:\Other\RobloxPlayerBeta.exe", "Roblox") }, AppCategories.BuiltIn).Sorted);
    }

    [Fact]
    public void An_app_that_was_waiting_to_be_checked_goes_back_to_waiting()
    {
        var waiting = new Rule { Id = "roblox", Name = "Roblox", Group = Group.Always, Unchecked = true, ExeNames = new() { "RobloxPlayerBeta.exe" }, Folders = new() { @"C:\Games\Roblox\" } };
        var start = Fresh();
        var (config, sorted) = AppCategories.AutoSort(start with { Rules = start.Rules.Append(waiting).ToList() }, new[] { App }, AppCategories.BuiltIn);
        Assert.False(RuleOf(config)!.Unchecked);
        config = System.Text.Json.JsonSerializer.Deserialize<LimiterConfig>(Store.ToJson(config), Store.JsonOptions)!; // Remembered over a restart.
        var (undone, _) = OwnChanges.Undo(config, sorted.Single().RuleId);
        Assert.True(RuleOf(undone)!.Unchecked);
        Assert.Empty(AppCategories.AutoSort(undone, new[] { App }, AppCategories.BuiltIn).Sorted);
    }

    [Fact]
    public void What_a_parent_has_chosen_since_cannot_be_undone()
    {
        var (config, sorted) = AppCategories.AutoSort(Fresh(), new[] { App }, AppCategories.BuiltIn);
        var moved = RuleEditor.SetAppGroup(config, Roblox, Group.Blocked);
        Assert.Throws<ArgumentException>(() => OwnChanges.Undo(moved, sorted.Single().RuleId));
        Assert.Throws<ArgumentException>(() => OwnChanges.Undo(config, "missing"));
        Assert.Throws<ArgumentException>(() => OwnChanges.Undo(config, null));
        var site = new Rule { Id = "site", Kind = RuleKind.Site, AutoSorted = true };
        Assert.Throws<ArgumentException>(() => OwnChanges.Undo(config with { Rules = new() { site } }, "site"));
    }

    [Fact]
    public void Only_the_newest_entry_for_a_rule_offers_undo()
    {
        var (config, sorted) = AppCategories.AutoSort(Fresh(), new[] { App }, AppCategories.BuiltIn);
        var entry = Entry("Roblox", Noon, ActivityType.Sorted) with { RuleId = sorted.Single().RuleId };
        var marked = OwnChanges.MarkUndoable(new[] { entry, entry with { At = Noon.AddDays(-1) }, entry with { RuleId = null } }, config);
        Assert.Equal(new[] { true, false, false }, marked.Select(e => e.CanUndo));
    }

    [Fact]
    public void Entries_from_before_are_still_read()
    {
        var old = System.Text.Json.JsonSerializer.Deserialize<ActivityEntry>("""{"at":"2026-12-20T10:00:00+00:00","kind":"Sorted","itemName":"Steam","detail":"Put in Games automatically","site":false}""", new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        Assert.True(OwnChanges.IsOne(old));
        Assert.Null(old.RuleId);
        Assert.Equal("Steam: put in Games automatically", OwnChanges.InShort(old));
    }

    [Fact]
    public void Only_what_nobody_has_looked_at_counts()
    {
        var entries = new[] { Entry("a", Noon), Entry("b", Noon.AddHours(1)), Entry("c", Noon.AddHours(2), ActivityType.Blocked) };
        Assert.Equal(new[] { "b", "a" }, OwnChanges.Unseen(entries, null).Select(e => e.ItemName));
        Assert.Equal("b", Assert.Single(OwnChanges.Unseen(entries, Noon)).ItemName);
        Assert.Empty(OwnChanges.Unseen(entries, Noon.AddHours(1)));
    }

    [Theory]
    [InlineData(12, false, 1)]
    [InlineData(12, true, 0)]  // Told today already.
    [InlineData(8, false, 0)]  // Too early.
    [InlineData(20, false, 0)] // Too late.
    public void Phones_are_told_in_the_daytime_once_a_day(int hour, bool toldToday, int expected)
    {
        var now = new DateTimeOffset(2026, 12, 22, hour, 0, 0, TimeSpan.Zero);
        var changes = new[] { Entry("a", now.AddHours(-3)), Entry("old", now.AddDays(-3)) };
        Assert.Equal(expected, OwnChanges.ToTell(changes, now.AddDays(-1), toldToday, now).Count);
    }

    [Fact]
    public void One_notification_covers_them_all()
    {
        var sorted = Entry("Roblox", Noon, ActivityType.Sorted) with { Detail = OwnChanges.WhySorted("Games", SuggestionSource.KnownApp) };
        Assert.Equal(("FocusCollie made a change on SAM-PC", "Roblox: put in Games."), OwnChanges.Notification(new[] { sorted }, "SAM-PC"));
        var many = OwnChanges.Notification(new[] { sorted, Entry("b", Noon), Entry("c", Noon), Entry("d", Noon), Entry("e", Noon) }, "SAM-PC");
        Assert.Equal(("FocusCollie made 5 changes on SAM-PC", "Roblox: put in Games. b. c. And 2 more."), many);
    }

    [Fact]
    public void A_new_list_says_what_was_added()
    {
        var before = new SchoolSites { Version = 1, Sites = new() { "a.org" } };
        Assert.Equal("Added: b.org", OwnChanges.NewList(before, before with { Version = 2, Sites = new() { "a.org", "b.org" } }, Noon).Detail);
        Assert.StartsWith("Corrections only", OwnChanges.NewList(before, before with { Version = 2 }, Noon).Detail);
        Assert.StartsWith("Corrections only", OwnChanges.NewList(KnownPrograms.BuiltIn, KnownPrograms.BuiltIn, Noon).Detail);
        Assert.StartsWith("Added: ", OwnChanges.NewList(new CategoryList(), AppCategories.BuiltIn, Noon).Detail);
    }

    [Fact]
    public void A_new_version_says_what_it_was_and_what_it_added()
    {
        Assert.Null(OwnChanges.NewVersion("0.8.0", "0.8.0", Noon));
        Assert.Equal(("FocusCollie updated to version 0.10.0", "It was version 0.9.0 before"), Words(OwnChanges.NewVersion("0.9.0", "0.10.0", Noon)!));
        Assert.Equal("FocusCollie went back to version 0.9.0", OwnChanges.NewVersion("0.10.0", "0.9.0", Noon)!.ItemName);
        Assert.Null(OwnChanges.NewVersion(null, "0.8.0", Noon)!.Detail);

        var before = Fresh();
        Assert.Null(OwnChanges.NewInLists(before, before, Noon));
        var after = AppGroups.AddUtilities(before with { Rules = before.Rules.Append(new Rule { Id = "zoom", Name = "Zoom" }).ToList() });
        Assert.StartsWith("Added: the Utilities group and Zoom.", OwnChanges.NewInLists(before, after, Noon)!.Detail);

        static (string, string?) Words(ActivityEntry e) => (e.ItemName, e.Detail);
    }
}
