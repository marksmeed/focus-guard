using System.Text.Json;
using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class ClosedItemsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 27, 9, 0, 0, TimeSpan.Zero);

    private static ActivityEntry Closed(string? rule, string name = "Thing") => new(T0, ActivityType.Blocked, name, "Not on the list") { RuleId = rule };

    private static readonly StatusInfo Status = new()
    {
        WebsitesOn = true,
        Rules = new()
        {
            new("steam", "Steam", RuleKind.App, Group.Blocked), new("paint", "Paint", RuleKind.App, Group.Always),
            new("yt", "YouTube", RuleKind.Site, Group.Blocked),
        },
        SeenApps = new()
        {
            new SeenApp { ExeName = "New.exe", Path = @"C:\a\New.exe" },
            new SeenApp { ExeName = "Steam.exe", Path = @"C:\a\Steam.exe", RuleId = "steam" },
            new SeenApp { ExeName = "mspaint.exe", Path = @"C:\a\mspaint.exe", RuleId = "paint" },
            new SeenApp { ExeName = "setup.exe", Path = @"C:\a\setup.exe", RuleId = "steam" },
            new SeenApp { ExeName = "setup.exe", Path = @"C:\b\setup.exe", RuleId = "paint" },
        },
    };

    private static readonly LimiterConfig Config = new() { Rules = new() { new Rule { Id = "yt", Name = "YouTube", Kind = RuleKind.Site, Domains = new() { "youtube.com" } } } };

    [Theory]
    [InlineData("steam", "steam")]
    [InlineData("*unlisted*:new.exe", "*unlisted*:new.exe")]
    [InlineData("*unlisted*:gone.exe", "*unlisted*:gone.exe")]
    [InlineData("*unlisted*:steam.exe", "steam")] // Put in a group since it was closed.
    [InlineData("site:video.test", "site:video.test")]
    [InlineData("site:youtube.com", "yt")] // Given a rule since.
    public void Says_what_to_unlock_now(string then, string now) =>
        Assert.Equal(new ClosedItems.Item(now), new ClosedItems(Status, Config).Find(Closed(then)));

    [Theory]
    [InlineData("paint")]
    [InlineData("*unlisted*:mspaint.exe")]
    public void Says_when_it_opens_anyway_by_now(string rule) => Assert.True(new ClosedItems(Status, Config).Find(Closed(rule))!.Open);

    [Fact]
    public void Websites_open_while_the_website_rules_are_off()
    {
        var off = new ClosedItems(Status with { WebsitesOn = false }, Config);
        Assert.True(off.Find(Closed("site:video.test"))!.Open);
        Assert.True(off.Find(Closed("yt"))!.Open);
        Assert.False(off.Find(Closed("steam"))!.Open);
    }

    [Theory]
    [InlineData(null)] // From an older version.
    [InlineData("deleted")]
    [InlineData("*unlisted*")] // Would open everything on no list.
    [InlineData("*unlisted*:setup.exe")] // Two apps in different groups.
    public void Never_guesses(string? rule) => Assert.Null(new ClosedItems(Status, Config).Find(Closed(rule)));

    [Fact]
    public void Phones_get_it_only_for_what_was_closed()
    {
        var entries = new[]
        {
            Closed("steam", "Steam"), Closed("paint", "Paint"),
            new ActivityEntry(T0, ActivityType.Alert, "Steam", AppReport.CannotCloseAlert("Another program stopped it.", 5)) { RuleId = "steam" },
            new ActivityEntry(T0, ActivityType.Alert, "Clock", "It was changed") { RuleId = "steam" },
            new ActivityEntry(T0, ActivityType.Sorted, "Steam") { RuleId = "steam", CanUndo = true },
        };
        var items = JsonSerializer.SerializeToElement(PhoneSnapshots.Activity(entries, Status, Config), PhoneSnapshots.Json).GetProperty("items").EnumerateArray()
            .Select(i => (Get(i, "rule"), Get(i, "open"), Get(i, "undo"))).ToList();
        Assert.Equal(new[] { ("steam", "", ""), ("", "True", ""), ("steam", "", ""), ("", "", ""), ("", "", "steam") }, items);

        static string Get(JsonElement item, string name) => item.TryGetProperty(name, out var value) ? value.ToString() : "";
    }
}
