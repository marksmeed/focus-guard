using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class NoticeGroupTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
    private readonly NoticeGroup _group = new();

    private static NoticeItem Closed(string id, string? name = null) => new(id, name ?? id, NoticeKind.Closed, "Blocked");
    private static NoticeItem Countdown(string id, int seconds = 30, string? name = null) =>
        new(id, name ?? id, NoticeKind.Countdown, "Blocked") { ClosesAt = Now.AddSeconds(seconds) };
    private static NoticeItem Ending(string id, int minutes = 5) => new(id, id, NoticeKind.EndingSoon) { ClosesAt = Now.AddMinutes(minutes) };
    private static ClosingSoon Counting(string id, int seconds) => new(id, id, Now.AddSeconds(seconds), "Blocked", Grace: true);
    private string[] Ids => _group.Items.Select(i => i.RuleId).ToArray();

    [Fact]
    public void Apps_that_open_together_share_one_message()
    {
        _group.Add(Countdown("Steam"), Now);
        _group.Add(Countdown("Helper", 25), Now.AddSeconds(3));
        _group.Add(Countdown("Game", 28), Now.AddSeconds(6));
        Assert.Equal("Steam and 2 more close in 25 seconds", _group.Title(Now));
        Assert.Equal("Blocked", _group.SharedReason);
    }

    [Fact]
    public void A_closed_app_joining_a_countdown_changes_the_heading()
    {
        _group.Add(Countdown("Steam"), Now);
        _group.Add(Closed("Game"), Now);
        Assert.Equal("Steam and Game aren't allowed right now", _group.Title(Now));
        _group.Add(Closed("Steam"), Now.AddSeconds(30));
        Assert.Equal("Steam and Game were closed", _group.Title(Now));
        Assert.Null(_group.NextClose);
    }

    [Fact]
    public void An_app_keeps_its_name_and_its_request_when_the_countdown_ends()
    {
        _group.Add(Countdown("*unlisted*:steam.exe", 30, "Steam"), Now);
        _group.MarkAsked(new[] { "*unlisted*:steam.exe" });
        _group.Add(Closed("*unlisted*:steam.exe", "steam"), Now.AddMinutes(3));
        var item = Assert.Single(_group.Items);
        Assert.Equal(("Steam", true, NoticeKind.Closed), (item.Name, item.Asked, item.Kind));
    }

    [Fact]
    public void Something_much_later_starts_a_new_message()
    {
        _group.Add(Closed("Steam"), Now);
        _group.Add(Closed("Game"), Now.AddMinutes(2));
        Assert.Equal(new[] { "Game" }, Ids);
    }

    [Fact]
    public void A_countdown_still_running_is_kept_however_late_the_next_one_comes()
    {
        _group.Add(Countdown("Steam", 150), Now);
        _group.Add(Closed("Game"), Now.AddMinutes(2));
        Assert.Equal(new[] { "Steam", "Game" }, Ids);
    }

    [Fact]
    public void Warnings_wait_for_a_countdown_and_give_way_to_one()
    {
        Assert.True(_group.Add(Ending("Minecraft"), Now));
        Assert.True(_group.Add(Ending("Roblox"), Now));
        Assert.True(_group.OnlyEndingSoon);
        Assert.True(_group.Add(Countdown("Steam"), Now));
        Assert.Equal(new[] { "Steam" }, Ids);
        Assert.False(_group.Add(Ending("Minecraft"), Now));
        _group.Add(Closed("Steam"), Now);
        Assert.False(_group.Add(Ending("Minecraft"), Now.AddSeconds(30)));
        Assert.True(_group.Add(Ending("Minecraft"), Now.AddMinutes(2)));
        Assert.Equal(new[] { "Minecraft" }, Ids);
    }

    [Fact]
    public void Countdowns_follow_the_PC_and_go_when_a_parent_allows_the_app()
    {
        _group.Add(Countdown("Steam"), Now);
        _group.Add(Countdown("Game"), Now);
        _group.Add(Closed("Helper"), Now);
        Assert.False(_group.Update(new[] { Counting("Steam", 150), Counting("Game", 30) }, Now));
        Assert.Equal(Now.AddSeconds(150), _group.Items[0].ClosesAt);
        Assert.True(_group.Update(new[] { Counting("Game", 30) }, Now));
        Assert.Equal(new[] { "Game", "Helper" }, Ids);
    }

    [Fact]
    public void Requests_made_in_one_go_stay_together_after_they_are_saved()
    {
        var at = DateTimeOffset.Now;
        var saved = Ipc.Deserialize<List<TimeRequest>>(Ipc.Serialize(new List<TimeRequest>
        {
            new(at.AddSeconds(-9), "word", "Word", 15), new(at, "a", "Steam", 30), new(at, "b", "Game", 30), new(at, "site:roblox.com", "roblox.com", 30),
        }))!;
        var asks = Asks.From(saved);
        Assert.Equal(new[] { "Word", "3 apps and websites" }, asks.Select(a => a.What));
        Assert.Equal("Steam, Game and roblox.com", asks[1].Names);
        Assert.Equal("A, B and 3 more", Asks.Names(new[] { "A", "B", "C", "D", "E" }));
    }

    [Fact]
    public void Only_known_things_can_be_asked_for_and_everything_else_only_alone()
    {
        var rules = new HashSet<string> { "minecraft" };
        Assert.Equal(new[] { "minecraft", "*unlisted*:a.exe", "site:roblox.com" },
            Asks.Allowed(new[] { "minecraft", RuleEngine.UnlistedRuleId, "*unlisted*:a.exe", "site:roblox.com", "nope", "*unlisted*:", "*unlisted*:" + new string('a', 300) }, rules));
        Assert.Equal(new[] { RuleEngine.UnlistedRuleId }, Asks.Allowed(new[] { RuleEngine.UnlistedRuleId }, rules));
    }

    [Fact]
    public void Only_so_many_can_wait_and_they_always_fit_in_a_message_to_a_phone()
    {
        List<TimeRequest> Waiting(int count, string id) => Enumerable.Range(0, count).Select(i => new TimeRequest(Now, id + i, id + i, 30)).ToList();
        Assert.True(Asks.Fit(Waiting(50, "*unlisted*:game")));
        Assert.False(Asks.Fit(Waiting(51, "a")));
        Assert.False(Asks.Fit(Waiting(50, "*unlisted*:" + new string('\u6e38', 240)))); // Six characters each once written as JSON.
    }

    [Fact]
    public void Asking_is_limited_to_what_a_person_would_do()
    {
        var limit = new AskLimit();
        for (var i = 0; i < 10; i++) Assert.True(limit.TryAsk(Now.AddSeconds(i)));
        Assert.False(limit.TryAsk(Now.AddMinutes(1)));
        Assert.True(limit.TryAsk(Now.AddMinutes(6)));
    }

    [Fact]
    public void What_a_parent_left_out_stays_out_until_it_is_answered()
    {
        List<TimeRequest> Asked(int minute, params string[] ids) => ids.Select(id => new TimeRequest(Now.AddMinutes(minute), id, id, 30)).ToList();
        var leftOut = new LeftOut();
        leftOut.Update(Asked(0, "steam", "game"));
        leftOut.Set("game", true);
        leftOut.Update(Asked(1, "steam", "game")); // Asked again.
        Assert.True(leftOut.Has("game"));
        Assert.False(leftOut.Has("steam"));
        leftOut.Update(Asked(1, "steam")); // Answered.
        leftOut.Update(Asked(2, "steam", "game"));
        Assert.False(leftOut.Has("game"));
    }

    [Fact]
    public void A_request_can_name_one_item_or_several()
    {
        Assert.Equal(new[] { "a" }, new IpcRequest { RuleId = "a" }.Targets());
        Assert.Equal(new[] { "b", "c" }, new IpcRequest { RuleId = "a", RuleIds = new() { "b", "", "c", "b" } }.Targets());
        Assert.Empty(new IpcRequest().Targets());
    }
}
