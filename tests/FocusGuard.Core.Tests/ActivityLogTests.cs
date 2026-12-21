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
}
