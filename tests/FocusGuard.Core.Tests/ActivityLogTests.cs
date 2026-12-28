using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class ActivityLogTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 21, 18, 0, 0, TimeSpan.Zero);

    [Fact]
    public void KeepsEntriesAcrossRestartsNewestFirst()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".jsonl");
        try
        {
            var log = new ActivityLog(path);
            log.Add(new ActivityEntry(T0, ActivityType.Blocked, "Minecraft", "Not allowed now"));
            log.Add(new ActivityEntry(T0.AddMinutes(1), ActivityType.Asked, "Minecraft", "Asked for 30 minutes"));
            var reloaded = new ActivityLog(path).Recent(T0.AddDays(-1), 10);
            Assert.Equal(2, reloaded.Count);
            Assert.Equal(ActivityType.Asked, reloaded[0].Kind);
            Assert.Equal("Minecraft", reloaded[1].ItemName);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void DropsEntriesOlderThanThirtyDays()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".jsonl");
        try
        {
            var log = new ActivityLog(path);
            log.Add(new ActivityEntry(T0, ActivityType.Blocked, "Old"));
            log.Add(new ActivityEntry(T0.AddDays(31), ActivityType.Blocked, "New"));
            var all = new ActivityLog(path).Recent(DateTimeOffset.MinValue, 10);
            Assert.Single(all);
            Assert.Equal("New", all[0].ItemName);
        }
        finally { File.Delete(path); File.Delete(path + ".tmp"); }
    }

    [Theory]
    [InlineData(30, "30 minutes")]
    [InlineData(60, "1 hour")]
    [InlineData(90, "1 hour 30 minutes")]
    [InlineData(120, "2 hours")]
    public void DescribesDurations(int minutes, string text) => Assert.Equal(text, ActivityLog.Duration(minutes));

    [Fact]
    public void Closed_websites_are_told_apart_from_closed_apps()
    {
        var at = new DateTimeOffset(2026, 12, 22, 13, 0, 0, TimeSpan.Zero);
        Assert.True(new ActivityEntry(at, ActivityType.Blocked, "video.test", "Not on the list", Site: true).IsClosedSite);
        Assert.True(new ActivityEntry(at, ActivityType.Blocked, "video.test", "Not on the list. It's on the Parent panel's Websites page").IsClosedSite);
        Assert.False(new ActivityEntry(at, ActivityType.Blocked, "Steam", "Not on the list").IsClosedSite);
        var kept = System.Text.Json.JsonSerializer.Deserialize<ActivityEntry>("""{"At":"2026-12-22T13:00:00Z","Kind":"Blocked","ItemName":"Steam"}""");
        Assert.False(kept!.IsClosedSite);
    }

    [Fact]
    public void Only_one_service_tidies_and_it_keeps_what_the_other_wrote()
    {
        var path = Path.Combine(Path.GetTempPath(), $"fg-activity-{Guid.NewGuid():N}.jsonl");
        try
        {
            ActivityEntry At(int day, string name) => new(T0.AddDays(day), ActivityType.Alert, name, "");
            new ActivityLog(path).Add(At(0, "old"));
            var main = new ActivityLog(path);
            var guard = new ActivityLog(path, tidy: false);
            main.Add(At(20, "main"));
            guard.Add(At(31, "guard"));
            Assert.Equal(3, new ActivityLog(path).Recent(DateTimeOffset.MinValue, 10).Count);
            main.Add(At(32, "later"));
            Assert.Equal(new[] { "later", "guard", "main" }, new ActivityLog(path).Recent(DateTimeOffset.MinValue, 10).Select(e => e.ItemName));
        }
        finally { File.Delete(path); }
    }
}
