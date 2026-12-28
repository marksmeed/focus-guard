using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class RewardTests
{
    // Monday 21 Dec 2026, UTC.
    private static DateTimeOffset At(int hour, int minute = 0, int day = 21) => new(2026, 12, day, hour, minute, 0, TimeSpan.Zero);
    private static readonly List<DayOfWeek> EveryDay = Enum.GetValues<DayOfWeek>().ToList();
    private static readonly RewardPlan Plan = new() { On = true, Sites = new() { "go4schools.com" }, EarnMinutes = 60, RewardMinutes = 20, MaxMinutesADay = 60, GroupId = "games" };

    private static LimiterConfig Config(RewardPlan? plan = null) => Rewards.Save(new LimiterConfig
    {
        Enabled = true, WebsitesOn = true,
        Groups = new()
        {
            new() { Id = "games", Name = "Games", DailyLimitMinutes = 60, Schedule = new() { new() { Days = EveryDay, Start = new(16, 0), End = new(20, 0) } } },
            new() { Id = "tools", Name = "Utilities", AlwaysAllowed = true },
        },
        Rules = new()
        {
            new() { Id = "mc", Name = "Minecraft", Group = Group.Scheduled, GroupId = "games", ExeNames = new() { "mc.exe" } },
            new() { Id = "bad", Name = "Other", Group = Group.Blocked, GroupId = "games", ExeNames = new() { "bad.exe" } },
        },
    }, plan ?? Plan);

    private static LimiterState Revised(int minutes, LimiterState? state = null, string day = "2026-12-21") =>
        (state ?? new()) with { Usage = new() { Day = day, Seconds = new() { [Rewards.UsageKey] = minutes * 60 } } };
    private static RuleEngine Engine(LimiterConfig config, LimiterState state) => new(config, state, TimeZoneInfo.Utc);
    private static (LimiterState State, int Minutes) Earn(LimiterConfig config, LimiterState state, DateTimeOffset now) => Rewards.Earn(config, state, Engine(config, state), now);
    private static LimiterState WithReady(LimiterConfig config, int minutes, DateTimeOffset now) => Rewards.AddReady(new(), Engine(config, new()), minutes, now);
    private static (LimiterState State, AppGroup Group, int Minutes) Start(LimiterConfig config, LimiterState state, DateTimeOffset now) => Rewards.Start(config, state, Engine(config, state), now);
    private static RewardCard Card(LimiterConfig config, LimiterState state, DateTimeOffset now) => DaySummary.For(config, state, now, TimeZoneInfo.Utc).Reward!;

    [Fact]
    public void Each_hour_asks_a_parent_once_and_the_requests_add_up()
    {
        var config = Config();
        Assert.Equal(0, Earn(config, Revised(59), At(15)).Minutes);
        var (state, minutes) = Earn(config, Revised(60), At(15));
        Assert.Equal(20, minutes);
        var request = Assert.Single(state.PendingRequests);
        Assert.Equal(("reward:games", "Games for 1 hour of revision", 20), (request.RuleId, request.ItemName, request.Minutes));
        Assert.Equal(0, Earn(config, Revised(61, state), At(15, 1)).Minutes);
        state = Earn(config, Revised(120, state), At(16)).State;
        Assert.Equal(("Games for 2 hours of revision", 40), (state.PendingRequests.Single().ItemName, state.PendingRequests.Single().Minutes));
        Assert.Equal(0, Rewards.Ready(state, Engine(config, state), At(16))); // Nothing opens until a parent says yes.
    }

    [Fact]
    public void There_is_a_most_for_each_day_and_the_next_day_starts_again()
    {
        var config = Config(Plan with { MaxMinutesADay = 50 });
        var (state, minutes) = Earn(config, Revised(300), At(15));
        Assert.Equal(40, minutes); // Whole rewards only.
        Assert.True(Card(config, state, At(15)).AllEarned);
        Assert.Equal(0, Earn(config, Revised(600, state), At(18)).Minutes);
        Assert.Equal(20, Earn(config, Revised(60, state, "2026-12-22"), At(15, 0, 22)).Minutes);
    }

    [Fact]
    public void Automatic_rewards_are_ready_at_once()
    {
        var config = Config(Plan with { Automatic = true });
        var state = Earn(config, Revised(60), At(15)).State;
        Assert.Empty(state.PendingRequests);
        Assert.Equal(20, Rewards.Ready(state, Engine(config, state), At(15)));
        Assert.True(Card(config, state, At(15)).CanStart);
        Assert.False(Engine(config, state).EvaluateApp(new(@"C:\mc.exe"), At(15)).Allowed); // Not until the child starts it.
    }

    [Fact]
    public void Extra_time_is_kept_until_the_end_of_the_next_day()
    {
        var config = Config();
        var state = WithReady(config, 20, At(15));
        Assert.Equal(new[] { 20, 20, 0 }, new[] { At(23), At(23, 59, 22), At(0, 0, 23) }.Select(t => Rewards.Ready(state, Engine(config, state), t)));
    }

    [Fact]
    public void Started_time_opens_the_group_past_its_times_and_limit_without_using_the_limit()
    {
        var config = Config();
        var (state, _, minutes) = Start(config, WithReady(config, 20, At(12)) with { Usage = new() { Day = "2026-12-21", Seconds = new() { ["games"] = 3600 } } }, At(12));
        Assert.Equal((20, 0), (minutes, state.Reward.ReadyMinutes));
        var engine = Engine(config, state);
        Assert.True(engine.EvaluateApp(new(@"C:\mc.exe"), At(12, 19)).Allowed);
        Assert.False(engine.EvaluateApp(new(@"C:\mc.exe"), At(12, 20)).Allowed);
        Assert.False(engine.EvaluateApp(new(@"C:\bad.exe"), At(12, 5)).Allowed); // Blocked by itself stays blocked.
        Assert.Null(engine.GroupUsingTime(config.Rules[0], At(12, 5)));
        var card = Card(config, state, At(12, 5));
        Assert.Equal(("12:20", "Games until 12:20"), (card.Until, card.Title));
        Assert.Throws<ArgumentException>(() => Start(config, state, At(12, 5)));
    }

    [Fact]
    public void More_time_carries_on_from_what_is_running()
    {
        var config = Config();
        var state = Start(config, WithReady(config, 20, At(12)), At(12)).State;
        state = Rewards.AddReady(state, Engine(config, state), 20, At(12, 10));
        state = Start(config, state, At(12, 10)).State;
        Assert.Equal(At(12, 40), Assert.Single(state.Overrides).Until);
    }

    [Fact]
    public void Homework_mode_wins_and_what_is_left_is_kept()
    {
        var config = Config() with { Homework = new() { On = true, Schedule = new() { new() { Days = EveryDay, Start = new(16, 0), End = new(17, 0) } } } };
        var ready = WithReady(config, 20, At(12));
        Assert.Contains("Homework mode", Assert.Throws<ArgumentException>(() => Start(config, ready, At(16, 30))).Message);
        Assert.False(Card(config, ready, At(16, 30)).CanStart);
        var (state, _, minutes) = Start(config, ready, At(15, 55));
        Assert.Equal((5, 15), (minutes, state.Reward.ReadyMinutes));
        // Homework mode started by hand meanwhile closes it too.
        var hand = Start(config, ready, At(12)).State;
        hand = hand with { Overrides = hand.Overrides.Append(new() { Kind = OverrideKind.HomeworkMode, Until = At(13) }).ToList() };
        Assert.False(Engine(config, hand).EvaluateApp(new(@"C:\mc.exe"), At(12, 5)).Allowed);
    }

    [Fact]
    public void It_doesnt_open_the_account_outside_its_hours()
    {
        var config = Config() with { PcHours = new() { On = true, Schedule = new() { new() { Days = EveryDay, Start = new(8, 0), End = new(21, 0) } } } };
        var ready = WithReady(config, 20, At(12));
        Assert.Throws<ArgumentException>(() => Start(config, ready, At(22)));
        Assert.Equal(10, Start(config, ready, At(20, 50)).Minutes);
        var free = ready with { Overrides = new() { new() { Kind = OverrideKind.FreeTime, Until = At(13) } } };
        Assert.Throws<ArgumentException>(() => Start(config, free, At(12)));
    }

    [Fact]
    public void Extra_time_opens_a_website_past_its_own_limit()
    {
        var config = Config();
        config = SiteLimits.Save(config with { Rules = config.Rules.Append(new() { Id = "rb", Name = "Roblox", Kind = RuleKind.Site, Group = Group.Scheduled, GroupId = "games", Domains = new() { "roblox.com" } }).ToList() },
            new() { Site = "roblox.com", DailyLimitMinutes = 10 }, out _);
        var used = WithReady(config, 20, At(17)) with { Usage = new() { Day = "2026-12-21", Seconds = new() { ["site:roblox.com"] = 600 } } };
        Assert.False(Engine(config, used).EvaluateSite("roblox.com", At(17)).Allowed);
        Assert.True(Engine(config, Start(config, used, At(17)).State).EvaluateSite("www.roblox.com", At(17, 1)).Allowed);
    }

    [Fact]
    public void Only_the_chosen_websites_count()
    {
        Assert.True(Rewards.Counts(Plan, "www.go4schools.com/students"));
        Assert.False(Rewards.Counts(Plan, "notgo4schools.com"));
        Assert.Null(Rewards.Active(Config() with { WebsitesOn = false }));
        Assert.Null(Rewards.Active(Config() with { Groups = new() }));
        Assert.Equal("GO 4 Schools, Sparx and bbc.co.uk", Rewards.Names(Plan with { Sites = new() { "go4schools.com", "sparxmaths.uk", "bbc.co.uk" } }));
    }

    [Fact]
    public void Part_of_a_website_counts_by_itself()
    {
        var plan = Plan with { Sites = new() { "bbc.co.uk/bitesize" } };
        Assert.True(Rewards.Counts(plan, "www.bbc.co.uk/bitesize/subjects/z6pfb9q"));
        Assert.True(Rewards.Counts(plan, "bbc.co.uk/bitesize"));
        Assert.All(new[] { "bbc.co.uk", "bbc.co.uk/iplayer", "bbc.co.uk/bitesizes", "example.com/bitesize" }, page => Assert.False(Rewards.Counts(plan, page)));
    }

    [Fact]
    public void Extra_time_isnt_wasted_while_the_group_is_open_anyway()
    {
        var config = Config();
        var ready = WithReady(config, 20, At(12));
        Assert.Contains("keep this for later", Assert.Throws<ArgumentException>(() => Start(config, ready, At(17))).Message);
        Assert.Equal((false, "Games can be used now anyway, so keep this for later."), Card(config, ready, At(17)) is var c ? (c.CanStart, c.Detail) : default);
        Assert.Equal(20, Start(config, ready, At(19, 56)).Minutes); // Nearly over, so nothing has to close first.
        var used = ready with { Usage = new() { Day = "2026-12-21", Seconds = new() { ["games"] = 56 * 60 } } };
        Assert.Equal(20, Start(config, used, At(17)).Minutes);
    }

    [Fact]
    public void Rewards_are_kept_with_the_settings()
    {
        var config = Config();
        Assert.Null(Rewards.Keep(new() { Usage = new() { Day = "2026-12-21", Seconds = new() { ["games"] = 60 } } }));
        var state = Earn(config, Revised(70), At(15)).State;
        state = Rewards.AddReady(state, Engine(config, state), 20, At(15)) with { Usage = new() { Day = "2026-12-21", Seconds = new() { ["games"] = 60, [Rewards.UsageKey] = 70 * 60 } } };
        var kept = System.Text.Json.JsonSerializer.Deserialize<RewardRecord>(System.Text.Json.JsonSerializer.Serialize(Rewards.Keep(state)));
        var other = state with
        {
            Reward = new() { ReadyDay = "2026-12-21", ReadyMinutes = 900 }, Usage = state.Usage with { Seconds = new() { ["games"] = 90, [Rewards.UsageKey] = 9000 } },
            PendingRequests = new() { new(At(15), "mc", "Minecraft", 30), new(At(15), "reward:games", "Games", 240) },
        };
        var after = Rewards.Restore(other, kept);
        Assert.Equal(state.Reward, after.Reward);
        Assert.Equal((90, 4200), (after.Usage.Seconds["games"], after.Usage.Seconds[Rewards.UsageKey]));
        Assert.Equal(new[] { ("mc", 30), ("reward:games", 20) }, after.PendingRequests.Select(r => (r.RuleId!, r.Minutes)));
        Assert.Equal(4200, Rewards.Restore(new(), kept).Usage.Seconds[Rewards.UsageKey]);
        after = Rewards.Restore(other, null);
        Assert.Equal((new RewardState(), false, 1), (after.Reward, after.Usage.Seconds.ContainsKey(Rewards.UsageKey), after.PendingRequests.Count));
    }

    [Theory]
    [InlineData(4, 20, 60, "games")]
    [InlineData(60, 0, 60, "games")]
    [InlineData(60, 20, 10, "games")]
    [InlineData(60, 20, 60, "tools")]
    [InlineData(60, 20, 60, "gone")]
    public void Choices_that_cant_work_are_refused(int earn, int reward, int most, string group) =>
        Assert.Throws<ArgumentException>(() => Config(Plan with { EarnMinutes = earn, RewardMinutes = reward, MaxMinutesADay = most, GroupId = group }));

    [Fact]
    public void Websites_are_tidied_and_checked()
    {
        Assert.Equal(new[] { "bbc.co.uk/bitesize", "bbc.co.uk", "senecalearning.com" }, Config(Plan with { Sites = new() { "https://www.bbc.co.uk/bitesize/?a=b", "bbc.co.uk", " ", "bbc.co.uk/", "senecalearning.com/" } }).Rewards!.Sites);
        Assert.Throws<ArgumentException>(() => Config(Plan with { Sites = new() { "maths revision" } }));
        Assert.Throws<ArgumentException>(() => Config(Plan with { Sites = new() }));
    }

    [Fact]
    public void A_waiting_reward_follows_the_plan()
    {
        var config = Config();
        var state = Earn(config, Revised(60), At(15)).State;
        var videos = config with { Groups = config.Groups.Append(new() { Id = "videos", Name = "Videos" }).ToList(), Rewards = config.Rewards! with { GroupId = "videos" } };
        Assert.Equal(("reward:videos", "Videos for 1 hour of revision"), Rewards.Refit(videos, state).PendingRequests.Select(r => (r.RuleId, r.ItemName)).Single());
        Assert.Empty(Rewards.Refit(config with { Rewards = Plan with { On = false } }, state).PendingRequests);
    }

    [Fact]
    public void The_child_sees_how_far_they_are()
    {
        var config = Config();
        var card = Card(config, Revised(35), At(15));
        Assert.Equal((35, "35 of 60 minutes done", "1 hour on GO 4 Schools earns 20 minutes of Games."), (card.DoneMinutes, card.Title, card.Detail));
        Assert.Equal((20, "Your parent has been asked to say yes."), (Card(config, Earn(config, Revised(60), At(15)).State, At(15)) is var c ? (c.WaitingMinutes, c.Detail) : default));
        Assert.Contains(DaySummary.For(config, Start(config, WithReady(config, 20, At(12)), At(12)).State, At(12), TimeZoneInfo.Utc).Coming, x => x.At == "12:20" && x.Text.Contains("Extra time for Games ends"));
    }

    [Fact]
    public void The_child_cant_ask_for_one() => Assert.Empty(Asks.Allowed(new[] { "reward:games", "group:games" }, new HashSet<string> { "mc" }));
}
