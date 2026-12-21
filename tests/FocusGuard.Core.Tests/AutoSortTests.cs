using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class AutoSortTests
{
    private static readonly CategoryList List = AppCategories.BuiltIn;

    private static LimiterConfig Fresh() => AppGroups.Ensure(new LimiterConfig());

    private static Rule? Match(LimiterConfig c, string path) => new RuleEngine(c, new LimiterState()).MatchApp(new AppInfo(path));

    [Fact]
    public void BuiltInListLoads()
    {
        Assert.True(List.Version >= 1);
        Assert.Contains(List.Apps, a => a.Group == "games" && a.ExeNames.Contains("RobloxPlayerBeta.exe"));
    }

    [Fact]
    public void KnownAppsGoToTheirGroups()
    {
        var (config, sorted) = AppCategories.AutoSort(Fresh(), new[]
        {
            new AppToSort(@"C:\Users\sam\AppData\Local\Roblox\Versions\version-1\RobloxPlayerBeta.exe", "Roblox Player"),
            new AppToSort(@"C:\Users\sam\AppData\Local\Discord\app-1.0\Discord.exe", "Discord"),
            new AppToSort(@"C:\Program Files\Notepad++\notepad++.exe", "Notepad++"),
        }, List);
        Assert.Equal(2, sorted.Count);
        Assert.Equal("games", Match(config, @"C:\Users\sam\AppData\Local\Roblox\Versions\version-2\RobloxPlayerBeta.exe")?.GroupId);
        Assert.Null(Match(config, @"D:\Other\Discord.exe"));
        var discord = Match(config, @"C:\Users\sam\AppData\Local\Discord\app-1.1\Discord.exe");
        Assert.Equal("social", discord?.GroupId);
        Assert.True(discord!.AutoSorted);
        Assert.Null(Match(config, @"C:\Program Files\Notepad++\notepad++.exe"));
    }

    [Fact]
    public void GamesInLauncherFoldersAreMatchedByTheirFolder()
    {
        var path = @"D:\SteamLibrary\steamapps\common\Space Game\bin\game.exe";
        var (config, _) = AppCategories.AutoSort(Fresh(), new[] { new AppToSort(path, "Space Game") }, List);
        var rule = Match(config, path);
        Assert.Equal("games", rule?.GroupId);
        Assert.Equal(@"\steamapps\common\Space Game\", rule!.PathContains.Single());
        Assert.Null(Match(config, @"C:\Tools\game.exe")); // A different game.exe elsewhere isn't caught.
    }

    [Fact]
    public void InstallersAndCrashHelpersInGameFoldersAreLeftAlone()
    {
        var (_, sorted) = AppCategories.AutoSort(Fresh(), new[]
        {
            new AppToSort(@"C:\Steam\steamapps\common\Steamworks Shared\_CommonRedist\vcredist\vc_redist.x64.exe", "vc_redist"),
            new AppToSort(@"C:\Epic Games\Game\UnityCrashHandler64.exe", "Unity Crash Handler"),
        }, List);
        Assert.Empty(sorted);
    }

    [Fact]
    public void StoreCategoriesSortStoreAppsByPackage()
    {
        var path = @"C:\Program Files\WindowsApps\4DF9E0F8.Netflix_6.99.5.0_x64__mcm4njqhnhss8\Netflix.exe";
        Assert.Equal(@"\WindowsApps\4DF9E0F8.Netflix_", AppCategories.StorePackage(path));
        var (config, _) = AppCategories.AutoSort(Fresh(), new[] { new AppToSort(path, "Streaming", "Entertainment") }, List);
        Assert.Equal("videos", Match(config, @"C:\Program Files\WindowsApps\4DF9E0F8.Netflix_7.0.0.0_x64__mcm4njqhnhss8\Netflix.exe")?.GroupId);
        Assert.Null(AppCategories.Suggest(List, new AppToSort(path, "Streaming", "Productivity")));
    }

    [Fact]
    public void AParentsChoiceIsNeverChanged()
    {
        var config = RuleEditor.SetAppGroup(Fresh(), @"C:\Games\Roblox\RobloxPlayerBeta.exe", Group.Blocked, "Roblox");
        var (next, sorted) = AppCategories.AutoSort(config, new[] { new AppToSort(@"C:\Games\Roblox\RobloxPlayerBeta.exe", "Roblox") }, List);
        Assert.Empty(sorted);
        Assert.Same(config, next);
        Assert.Equal(Group.Blocked, Match(next, @"C:\Games\Roblox\RobloxPlayerBeta.exe")?.Group);
    }

    [Fact]
    public void MovingAnAutoSortedAppMakesItTheParents()
    {
        var path = @"C:\Users\sam\AppData\Local\Discord\Discord.exe";
        var (config, _) = AppCategories.AutoSort(Fresh(), new[] { new AppToSort(path, "Discord") }, List);
        config = RuleEditor.SetAppGroup(config, path, Group.Blocked);
        var rule = Match(config, path)!;
        Assert.Equal(Group.Blocked, rule.Group);
        Assert.False(rule.AutoSorted);
    }

    [Fact]
    public void TurnedOffSortsNothing()
    {
        var config = Fresh() with { AutoSortApps = false };
        var (_, sorted) = AppCategories.AutoSort(config, new[] { new AppToSort(@"C:\x\Discord.exe", "Discord") }, List);
        Assert.Empty(sorted);
    }

    [Fact]
    public void ADeletedGroupIsSkipped()
    {
        var config = AppGroups.Delete(Fresh(), "social");
        var (_, sorted) = AppCategories.AutoSort(config, new[] { new AppToSort(@"C:\x\Discord.exe", "Discord") }, List);
        Assert.Empty(sorted);
    }

    [Fact]
    public void OnlyANewerDownloadedListIsUsed()
    {
        Assert.Same(AppCategories.BuiltIn, AppCategories.Newest(new CategoryList { Version = 0 }));
        var newer = new CategoryList { Version = AppCategories.BuiltIn.Version + 1 };
        Assert.Same(newer, AppCategories.Newest(newer));
    }
}

public class StoreCategoryTests
{
    [Fact]
    public void GamesCountAsGamesWhateverTheirGenre()
    {
        const string json = """{"Products":[{"ProductKind":"Game","ProductFamily":"Games","Properties":{"Category":"Action & adventure"}}]}""";
        Assert.Equal("Games", AppCategories.ParseStoreCategory(json));
    }

    [Fact]
    public void AppsUseTheirCategory()
    {
        Assert.Equal("Social", AppCategories.ParseStoreCategory("""{"Products":[{"ProductKind":"Application","ProductFamily":"Apps","Properties":{"Category":"Social"}}]}"""));
        Assert.Null(AppCategories.ParseStoreCategory("""{"Products":[]}"""));
    }
}
