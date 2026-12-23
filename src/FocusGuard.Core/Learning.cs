namespace FocusGuard.Core;

/// <summary>
/// The days a new PC is watched before apps on no list are closed. While <see cref="LimiterConfig.Learning"/> is set, those
/// apps stay open, also after <see cref="Until"/>: only a parent ends it.
/// </summary>
public sealed record LearningPlan
{
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset Until { get; init; }
    /// <summary>The parent was told early that blocking can start, and wants all of the days.</summary>
    public bool KeepGoing { get; init; }
}

/// <summary>How learning is going, for the Parent panel.</summary>
public sealed record LearningInfo
{
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset Until { get; init; }
    /// <summary>The days are over or everything has been checked, and FocusGuard is waiting for a parent to start blocking.</summary>
    public bool Finished { get; init; }
    /// <summary>With <see cref="Finished"/>: everything was checked before the days were over.</summary>
    public bool Early { get; init; }
    /// <summary>Programs still being looked up. Null until they have been counted.</summary>
    public int? Checking { get; init; }
    /// <summary>Programs nobody could say anything about, which stay open when blocking starts, until a parent decides.</summary>
    public int? Unknown { get; init; }
    /// <summary>Programs with no suggestion that may close when blocking starts (see <see cref="ProgramGuide.ToChoose"/>).</summary>
    public int? Choose { get; init; }
    /// <summary>Suggestions waiting for a parent to accept them. Null until they have been counted.</summary>
    public int? NeedYou { get; init; }
    /// <summary>When the parent was last told that learning has finished.</summary>
    public DateTimeOffset? ToldAt { get; init; }
}

/// <summary>Starting and ending learning mode, and when to remind a parent about it.</summary>
public static class Learning
{
    public const int Days = 7;
    public static readonly TimeSpan RemindEvery = TimeSpan.FromDays(3);
    /// <summary>Time for the first look at the PC, and for names to start going.</summary>
    public static readonly TimeSpan ReadyAfter = TimeSpan.FromMinutes(30);
    /// <summary>After this, programs still being looked up don't hold it up: the PC may be offline.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromDays(2);

    /// <summary>Starts it, or starts it again from now. What a parent has blocked or timed keeps its rules.</summary>
    public static LimiterConfig Start(LimiterConfig config, DateTimeOffset now) =>
        config with { Learning = new LearningPlan { StartedAt = now, Until = now.AddDays(Days) }, ProgramsChecked = false, CheckFirst = false };

    /// <summary>
    /// Ends it and turns blocking on. Apps on no list then follow the parent's own setting for them, which hasn't changed.
    /// This starts closing them, so <see cref="RunningScan.IsDue"/> has the running programs checked first.
    /// </summary>
    public static LimiterConfig End(LimiterConfig config) => config with { Learning = null, Enabled = true };

    public static bool IsFinished(LimiterConfig config, DateTimeOffset now) => config.Learning is { } plan && now >= plan.Until;

    /// <summary>
    /// Whether everything on this PC has been checked, so a parent needn't wait for the days to end. Programs whose names
    /// aren't sent have nothing to wait for. Blocking still only starts when a parent says so.
    /// </summary>
    public static bool IsReady(LimiterConfig config, IEnumerable<FoundItem> found, DateTimeOffset now) =>
        config.Learning is { KeepGoing: false } plan && now - plan.StartedAt >= ReadyAfter && (now - plan.StartedAt >= Patience || StillChecking(config, found) == 0);

    /// <summary>How many programs the Store or the look-up hasn't answered about yet.</summary>
    public static int StillChecking(LimiterConfig config, IEnumerable<FoundItem> found) => found.Count(i => !i.Decided && !i.AlwaysOpen && !i.Missing &&
        (i.StillLooking || UnknownPrograms.StageOf(i, config.SendUnknown, config.SendUnknownFrom, config.SendSoon).CanWait));

    /// <summary>True once <paramref name="readyAt"/>, when everything had been checked, belongs to the learning going on now. A new program later doesn't change it back.</summary>
    public static bool IsEarly(LimiterConfig config, DateTimeOffset? readyAt, DateTimeOffset now) =>
        config.Learning is { KeepGoing: false } plan && readyAt >= plan.StartedAt && now < plan.Until;

    /// <summary>True when the parent should be told now that blocking can start: once when it can, then every three days.</summary>
    public static bool ShouldTell(LimiterConfig config, DateTimeOffset? toldAt, DateTimeOffset now, DateTimeOffset? readyAt = null)
    {
        if (config.Learning is not { } plan || (now < plan.Until && !IsEarly(config, readyAt, now))) return false;
        // Told early and asked for all of the days: the end of them is news again.
        return toldAt is not { } told || told < plan.StartedAt || (plan.KeepGoing && told < plan.Until) || now - told >= RemindEvery;
    }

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

    /// <summary>"FocusGuard has finished learning. 3 suggestions are ready to accept, then you can start blocking."</summary>
    public static string FinishedText(int suggestions, int choose = 0) => "FocusCollie has finished learning. " +
        (suggestions == 0 ? "You can start blocking when you’re ready."
            : $"{(suggestions == 1 ? "1 suggestion is" : $"{suggestions} suggestions are")} ready to accept, then you can start blocking.") + MayClose(choose, others: suggestions > 0);

    /// <summary>" 3 others may close until you choose what to do with them." Nothing when there are none.</summary>
    public static string MayClose(int choose, bool others) => choose == 0 ? ""
        : choose == 1 ? $" 1 {(others ? "other" : "app")} may close until you choose what to do with it."
        : $" {choose} {(others ? "others" : "apps")} may close until you choose what to do with them.";

    public const string ReadyTitle = "Ready to start blocking";

    /// <summary>"We’ve checked the apps on this PC. 14 suggestions are ready for you to accept, and 2 apps are still unknown. Those 2 stay open until you decide."</summary>
    public static string ReadyText(int suggestions, int unknown, int choose = 0, string pc = "this PC")
    {
        var accept = suggestions == 0 ? null : suggestions == 1 ? "1 suggestion is ready for you to accept" : $"{suggestions} suggestions are ready for you to accept";
        var left = unknown == 0 ? null : unknown == 1 ? "1 app is still unknown" : $"{unknown} apps are still unknown";
        var stays = unknown == 0 ? "" : unknown == 1 ? " That one stays open until you decide." : $" Those {unknown} stay open until you decide.";
        return $"We’ve checked the apps on {pc}. " +
            (accept is null && left is null ? "You can start blocking when you’re ready." : string.Join(", and ", new[] { accept, left }.OfType<string>()) + "." + stays) + MayClose(choose, others: suggestions + unknown > 0);
    }

    /// <summary>What a parent is told, whichever way learning came to its end.</summary>
    public static string Text(LearningInfo info) => info.Early ? ReadyText(info.NeedYou ?? 0, info.Unknown ?? 0, info.Choose ?? 0) : FinishedText(info.NeedYou ?? 0, info.Choose ?? 0);

    /// <summary>The time left, e.g. "6 days left" or "ends today".</summary>
    public static string LeftText(DateTimeOffset until, DateTimeOffset now)
    {
        var days = (int)Math.Ceiling((until - now).TotalDays);
        return days <= 0 ? "finished" : days == 1 ? "less than a day left" : $"{days} days left";
    }
}
