using System.Text.Json;
using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public sealed partial class PhoneLinkTests
{
    private static readonly string Set = PhoneCrypto.RandomId(), OtherPc = PhoneCrypto.RandomId();
    private static object Share => new { @do = "shareRules", id = "s", set = Set, pcs = new[] { new { id = OtherPc, name = "Bedroom" } } };

    private async Task<FakePhone> SharingPhone()
    {
        _host.Config = SiteRules.Ensure(AppGroups.Ensure(_host.Config));
        var phone = new FakePhone((await _link.CreateOfferAsync(default)).Link, _relay);
        phone.Pair("Mum's iPhone");
        await _link.StepAsync(default);
        phone.Send(Share);
        await _link.StepAsync(default);
        return phone;
    }

    private static object NoticeOf(FakePhone phone, int minutes, string? set = null, long? until = null) => new
    {
        @do = "useRules", id = "u", set = set ?? Set, until, newRules = SharedRulesTests.Pack(JsonSerializer.Serialize(new { format = 1, parts = new { notice = minutes } })),
        saw = new { notice = phone.Read("rules").GetProperty("prints").GetProperty("notice").GetString() },
    };

    private static object TestPush()
    {
        using var browser = System.Security.Cryptography.ECDiffieHellman.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        return new { endpoint = "https://push.test/1", p256dh = PhoneCrypto.Encode(PhoneCrypto.PublicBytes(browser)), auth = PhoneCrypto.RandomId() };
    }

    private static JsonElement Result(FakePhone phone, string id) => phone.Read("now").GetProperty("results").EnumerateArray().Last(r => r.GetProperty("id").GetString() == id);

    [Fact]
    public async Task A_phone_gets_the_rules_and_then_who_shares_them()
    {
        var phone = new FakePhone((await _link.CreateOfferAsync(default)).Link, _relay);
        phone.Pair("Mum's iPhone");
        await _link.StepAsync(default);
        Assert.Equal(SharedRules.Parts.Count, phone.Read("rules").GetProperty("parts").EnumerateObject().Count());
        Assert.False(phone.Read("rules").TryGetProperty("set", out _));
        Assert.Equal(SharedRules.Format, phone.Read("now").GetProperty("settings").GetInt32());
        Assert.Equal(JsonValueKind.Object, phone.Read("now").GetProperty("sharing").ValueKind); // This PC can do it.
        phone.Send(Share);
        await _link.StepAsync(default);
        Assert.Equal(Set, phone.Read("rules").GetProperty("set").GetString());
        Assert.Equal("Bedroom", phone.Read("now").GetProperty("sharing").GetProperty("pcs")[0].GetProperty("name").GetString());
        Assert.Equal("1|Mum's iPhone", Assert.Single(_host.Shared));
    }

    [Fact]
    public async Task Rules_from_another_PC_are_used_when_the_parent_saw_what_they_replace()
    {
        var phone = await SharingPhone();
        phone.Send(NoticeOf(phone, 5));
        await _link.StepAsync(default);
        Assert.True(Result(phone, "u").GetProperty("ok").GetBoolean());
        Assert.Equal(5, _host.Config.ClosingNotice);
        Assert.Empty(_link.Sharing!.Changed);

        // Changed at the PC after the parent looked.
        var late = NoticeOf(phone, 10);
        _host.Config = _host.Config with { ClosingNotice = 20 };
        phone.Send(late);
        await _link.StepAsync(default);
        Assert.False(Result(phone, "u").GetProperty("ok").GetBoolean());
        Assert.Equal(20, _host.Config.ClosingNotice);
        Assert.Contains("notice", _link.Sharing!.Changed.Keys);
    }

    [Fact]
    public async Task Another_set_of_PCs_or_none_is_refused()
    {
        var phone = await SharingPhone();
        phone.Send(NoticeOf(phone, 5, set: PhoneCrypto.RandomId()));
        await _link.StepAsync(default);
        Assert.False(Result(phone, "u").GetProperty("ok").GetBoolean());
        var use = NoticeOf(phone, 5);
        phone.Send(new { @do = IpcCommands.StopSharing, id = "x" });
        phone.Send(use);
        await _link.StepAsync(default);
        Assert.Null(_link.Sharing);
        Assert.False(Result(phone, "u").GetProperty("ok").GetBoolean());
        Assert.False(phone.Read("rules").TryGetProperty("set", out _));
        Assert.NotEqual(5, _host.Config.ClosingNotice);
    }

    private async Task<FakePhone> OwnRulesPhone()
    {
        _host.Config = SiteRules.Ensure(AppGroups.Ensure(_host.Config));
        var phone = new FakePhone((await _link.CreateOfferAsync(default)).Link, _relay);
        phone.Pair("Mum's iPhone");
        await _link.StepAsync(default);
        return phone;
    }

    private static object OwnNotice(FakePhone phone, int minutes, long? until = null) => new
    {
        @do = "useRules", id = "o", until, newRules = SharedRulesTests.Pack(JsonSerializer.Serialize(new { format = 1, parts = new { notice = minutes } })),
        saw = new { notice = phone.Read("rules").GetProperty("prints").GetProperty("notice").GetString() },
    };

    [Fact]
    public async Task A_phone_changes_the_rules_of_a_PC_with_rules_of_its_own()
    {
        var phone = await OwnRulesPhone();
        phone.Send(OwnNotice(phone, 5));
        await _link.StepAsync(default);
        Assert.True(Result(phone, "o").GetProperty("ok").GetBoolean());
        Assert.Equal(5, _host.Config.ClosingNotice);
        Assert.Null(_link.Sharing);

        // Changed at the PC after the parent looked.
        var late = OwnNotice(phone, 15);
        _host.Config = _host.Config with { ClosingNotice = 20 };
        phone.Send(late);
        await _link.StepAsync(default);
        Assert.False(Result(phone, "o").GetProperty("ok").GetBoolean());
        Assert.Equal(20, _host.Config.ClosingNotice);
    }

    [Fact]
    public async Task Rules_for_this_PC_alone_are_refused_once_it_shares_them()
    {
        var phone = await OwnRulesPhone();
        var own = OwnNotice(phone, 5);
        phone.Send(Share);
        phone.Send(own);
        await _link.StepAsync(default);
        Assert.False(Result(phone, "o").GetProperty("ok").GetBoolean());
        Assert.NotEqual(5, _host.Config.ClosingNotice);
    }

    [Fact]
    public async Task Rules_for_this_PC_alone_do_not_wait_for_days()
    {
        var phone = await OwnRulesPhone();
        phone.Send(OwnNotice(phone, 5, until: DateTimeOffset.UtcNow.AddDays(3).ToUnixTimeMilliseconds()));
        _relay.TimeOffset = TimeSpan.FromDays(1);
        await _link.StepAsync(default);
        Assert.NotEqual(5, _host.Config.ClosingNotice);
    }

    [Fact]
    public async Task Website_limits_and_homework_choices_reach_the_PC()
    {
        var phone = await OwnRulesPhone();
        phone.Send(new { @do = IpcCommands.SetSiteLimit, id = "1", site = "youtube.com", minutes = 30, weekendMinutes = 60 });
        phone.Send(new { @do = IpcCommands.RemoveSiteLimit, id = "2", site = "youtube.com" });
        phone.Send(new { @do = IpcCommands.SetHomeworkItem, id = "3", app = PhoneSnapshots.AppId(FakeHost.AppPath), on = true });
        phone.Send(new { @do = IpcCommands.SetHomeworkItem, id = "4", app = "gone", on = true });
        phone.Send(new { @do = IpcCommands.SetHomeworkItem, id = "5", site = "bbc.co.uk", on = false });
        phone.Send(new { @do = IpcCommands.SetAutoSort, id = "6", on = false });
        await _link.StepAsync(default);
        Assert.False(Result(phone, "4").GetProperty("ok").GetBoolean());
        Assert.Collection(_host.Ran,
            r => Assert.Equal(new SiteLimit { Site = "youtube.com", DailyLimitMinutes = 30, WeekendLimitMinutes = 60 }, r.SiteLimit),
            r => Assert.Equal((IpcCommands.RemoveSiteLimit, "youtube.com"), (r.Command, r.SiteLimit!.Site)),
            r => Assert.Equal((FakeHost.AppPath, null, true), (r.ExePath, r.Site, r.Enabled)),
            r => Assert.Equal((null, "bbc.co.uk", false), (r.ExePath, r.Site, r.Enabled)),
            r => Assert.Equal((IpcCommands.SetAutoSort, false), (r.Command, r.Enabled)));
    }

    [Theory]
    [InlineData(1, 14, true)]
    [InlineData(13, 14, true)]
    [InlineData(1, 15, false)] // Asks for longer than it may.
    [InlineData(3, 2, false)] // Its time is over.
    public async Task Rules_can_wait_for_a_PC_that_is_off_but_not_for_ever(int daysLate, int untilDays, bool works)
    {
        var phone = await SharingPhone();
        phone.Send(NoticeOf(phone, 5, until: DateTimeOffset.UtcNow.AddDays(untilDays).ToUnixTimeMilliseconds() - 5000));
        _relay.TimeOffset = TimeSpan.FromDays(daysLate);
        await _link.StepAsync(default);
        Assert.Equal(works, _host.Config.ClosingNotice == 5);
    }

    [Theory]
    [InlineData(IpcCommands.StartOverride)]
    [InlineData(IpcCommands.ClearOverrides)]
    [InlineData(IpcCommands.SetParentLock)]
    [InlineData(IpcCommands.SetPin)]
    [InlineData(IpcCommands.SetSiteGroup)]
    [InlineData(IpcCommands.StopSharing)]
    [InlineData("shareRules")]
    public async Task Nothing_else_can_wait(string command)
    {
        var phone = await SharingPhone();
        _host.Ran.Clear();
        phone.Send(new { @do = command, id = "w", kind = "FreeTime", minutes = 60, set = PhoneCrypto.RandomId(), pcs = new[] { new { id = PhoneCrypto.RandomId(), name = "Other" } }, until = DateTimeOffset.UtcNow.AddDays(2).ToUnixTimeMilliseconds() });
        _relay.TimeOffset = TimeSpan.FromDays(1);
        await _link.StepAsync(default);
        Assert.Empty(_host.Ran);
        Assert.Equal(Set, _link.Sharing?.Set);
    }

    [Fact]
    public async Task Changes_at_the_PC_are_told_once_when_the_parent_is_done()
    {
        var phone = await SharingPhone();
        phone.Send(new { @do = "setPush", id = "p", push = TestPush() });
        await _link.StepAsync(default);
        _relay.Alerts.Clear();
        var start = DateTimeOffset.Now;
        _host.Clock = start;
        _host.Config = _host.Config with { ClosingNotice = 5 };
        var wait = await _link.StepAsync(default);
        Assert.True(wait <= TimeSpan.FromMinutes(3));
        Assert.Empty(_relay.Alerts);
        _host.Clock = start.AddMinutes(1);
        _host.Config = _host.Config with { WebsitesOn = true };
        await _link.StepAsync(default);
        _host.Clock = start.AddMinutes(2.5);
        await _link.StepAsync(default);
        Assert.Empty(_relay.Alerts);
        _host.Clock = start.AddMinutes(4);
        await _link.StepAsync(default);
        await _link.StepAsync(default);
        Assert.Single(_relay.Alerts);
        Assert.Equal(2, phone.Read("rules").GetProperty("changed").EnumerateObject().Count());
    }

    [Fact]
    public async Task What_a_phone_changes_is_no_news()
    {
        var phone = await SharingPhone();
        _host.OnRun = () => _host.Config = _host.Config with { WebsitesOn = true };
        phone.Send(new { @do = IpcCommands.SetWebsites, id = "w", on = true });
        await _link.StepAsync(default);
        await _link.StepAsync(default);
        Assert.Empty(_link.Sharing!.Changed);
        Assert.True(phone.Read("rules").GetProperty("parts").GetProperty("websites").GetProperty("on").GetBoolean());
    }

    [Fact]
    public async Task Sharing_ends_with_the_last_phone()
    {
        var phone = await SharingPhone();
        Assert.True(_link.Remove(phone.Id));
        Assert.Null(_link.Sharing);
    }

    [Fact]
    public async Task A_relay_that_does_not_take_rules_holds_nothing_up()
    {
        _relay.NoRules = true;
        var phone = await SharingPhone();
        Assert.Equal(JsonValueKind.Object, phone.Read("apps").ValueKind);
    }

    [Fact]
    public async Task Rules_that_are_too_big_are_said_to_be_and_hold_nothing_up()
    {
        var phone = await SharingPhone();
        _host.Config = _host.Config with { Rules = Enumerable.Range(0, 500).Select(i => new Rule { Id = $"r{i}", Name = new string('n', 100), Kind = RuleKind.Site, Domains = new() { $"{i}.{new string('d', 290)}.com" } }).ToList() };
        phone.Send(new { @do = IpcCommands.SetWebsites, id = "w", on = true });
        await _link.StepAsync(default);
        Assert.True(phone.Read("rules").GetProperty("tooBig").GetBoolean());
        Assert.False(phone.Read("rules").TryGetProperty("parts", out _));
        _relay.RefuseRules = true;
        _host.Config = _host.Config with { Rules = new() };
        phone.Send(new { @do = IpcCommands.SetWebsites, id = "w2", on = true });
        await _link.StepAsync(default);
        Assert.Contains(_host.Logs, l => l.Contains("didn't take the rules"));
    }
}
