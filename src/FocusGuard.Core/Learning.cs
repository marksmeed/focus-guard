namespace FocusGuard.Core;

/// <summary>
/// The days a new PC is watched before apps on no list are closed. While <see cref="LimiterConfig.Learning"/> is set, those
/// apps stay open, also after <see cref="Until"/>: only a parent ends it.
/// </summary>
public sealed record LearningPlan
{
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset Until { get; init; }
}

/// <summary>How learning is going, for the Parent panel.</summary>
public sealed record LearningInfo
{
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset Until { get; init; }
    /// <summary>The days are over, and FocusGuard is waiting for a parent to start blocking.</summary>
    public bool Finished { get; init; }
    /// <summary>Programs that are sorted or always left open, and ones a parent still has to decide. Null until they have been counted.</summary>
    public int? Sorted { get; init; }
    public int? NeedYou { get; init; }
    /// <summary>When the parent was last told that learning has finished.</summary>
    public DateTimeOffset? ToldAt { get; init; }
}

/// <summary>Starting and ending learning mode, and when to remind a parent about it.</summary>
public static class Learning
{
    public const int Days = 7;
    public static readonly TimeSpan RemindEvery = TimeSpan.FromDays(3);

    /// <summary>Starts it, or starts it again from now. What a parent has blocked or timed keeps its rules.</summary>
    public static LimiterConfig Start(LimiterConfig config, DateTimeOffset now) =>
        config with { Learning = new LearningPlan { StartedAt = now, Until = now.AddDays(Days) }, ProgramsChecked = false, CheckFirst = false };

    /// <summary>
    /// Ends it and turns blocking on. Apps on no list then follow the parent's own setting for them, which hasn't changed.
    /// This starts closing them, so <see cref="RunningScan.IsDue"/> has the running programs checked first.
    /// </summary>
    public static LimiterConfig End(LimiterConfig config) => config with { Learning = null, Enabled = true };

    public static bool IsFinished(LimiterConfig config, DateTimeOffset now) => config.Learning is { } plan && now >= plan.Until;

    /// <summary>True when the parent should be told now that learning has finished: once at the end, then every three days.</summary>
    public static bool ShouldTell(LimiterConfig config, DateTimeOffset? toldAt, DateTimeOffset now) =>
        config.Learning is { } plan && now >= plan.Until && (toldAt is not { } told || told < plan.Until || now - told >= RemindEvery);

    /// <summary>
    /// The settings for a fresh install that learns first. Steam is one of the examples FocusGuard starts with, and the
    /// parent hasn't blocked it, so it goes with the other games.
    /// </summary>
    public static LimiterConfig Fresh(LimiterConfig config, DateTimeOffset now)
    {
        config = AppGroups.Ensure(config);
        var games = config.Groups.Any(g => g.Id == "games");
        return Start(config with
        {
            Enabled = true,
            Rules = config.Rules.Select(r => games && r is { Id: "steam", Group: Group.Blocked } ? r with { Group = Group.Scheduled, GroupId = "games" } : r).ToList(),
        }, now);
    }

    /// <summary>"FocusGuard has finished learning. 41 programs are sorted and 3 need you."</summary>
    public static string FinishedText(int sorted, int needYou)
    {
        var known = sorted == 1 ? "1 program is sorted" : $"{sorted} programs are sorted";
        return "FocusGuard has finished learning. " + (needYou == 0 ? $"{known}." : $"{known} and {needYou} {(needYou == 1 ? "needs" : "need")} you.");
    }

    /// <summary>The time left, e.g. "6 days left" or "ends today".</summary>
    public static string LeftText(DateTimeOffset until, DateTimeOffset now)
    {
        var days = (int)Math.Ceiling((until - now).TotalDays);
        return days <= 0 ? "finished" : days == 1 ? "less than a day left" : $"{days} days left";
    }
}
