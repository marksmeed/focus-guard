using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class PhoneCryptoTests
{
    [Fact]
    public void Push_encryption_matches_the_RFC_8291_example()
    {
        var pub = PhoneCrypto.Decode("BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8");
        using var sender = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = PhoneCrypto.Decode("yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw"),
            Q = new ECPoint { X = pub[1..33], Y = pub[33..] },
        });
        var result = PhoneCrypto.EncryptPush(Encoding.UTF8.GetBytes("When I grow up, I want to be a watermelon"),
            PhoneCrypto.Decode("BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4"),
            PhoneCrypto.Decode("BTBZMqHH6r4Tts7J_aSIgg"), sender, PhoneCrypto.Decode("DGv6ra1nlYgDCS1FRnbzlw"));
        Assert.Equal("DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN",
            PhoneCrypto.Encode(result));
    }

    [Fact]
    public void Sealed_messages_open_only_with_the_same_key_and_place()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var message = PhoneCrypto.Seal(key, "up|a|b", Encoding.UTF8.GetBytes("hello"));
        Assert.Equal("hello", Encoding.UTF8.GetString(PhoneCrypto.Open(key, "up|a|b", message)));
        Assert.ThrowsAny<CryptographicException>(() => PhoneCrypto.Open(key, "up|a|c", message));
        Assert.ThrowsAny<CryptographicException>(() => PhoneCrypto.Open(RandomNumberGenerator.GetBytes(32), "up|a|b", message));
        Assert.ThrowsAny<CryptographicException>(() => PhoneCrypto.Open(key, "up|a|b", "AAAA"));
        Assert.ThrowsAny<CryptographicException>(() => PhoneCrypto.Open(key, "up|a|b", "not base64!"));
    }
}

public partial class PhoneLinkTests
{
    private readonly FakeRelay _relay = new();
    private readonly FakeHost _host = new();
    private readonly PhoneLink _link;

    public PhoneLinkTests() => _link = _host.Link = new PhoneLink(_host, new PhoneRelay(new HttpClient(_relay), "https://relay.test/"), "https://app.test/");

    private async Task<FakePhone> ConnectAsync(string name = "Mum's iPhone")
    {
        var phone = new FakePhone((await _link.CreateOfferAsync(default)).Link, _relay);
        phone.Pair(name);
        await _link.StepAsync(default);
        return phone;
    }

    [Fact]
    public async Task Nothing_to_do_until_a_code_is_made()
    {
        Assert.False(_link.Active);
        await _link.CreateOfferAsync(default);
        Assert.True(_link.Active);
    }

    [Fact]
    public async Task A_phone_connects_and_gets_a_snapshot()
    {
        var phone = await ConnectAsync();
        Assert.Equal("Mum's iPhone", Assert.Single(_link.Phones).Name);
        var now = phone.Read("now");
        Assert.Equal("Sam", now.GetProperty("child").GetString());
        Assert.True(now.GetProperty("phones")[0].GetProperty("you").GetBoolean());
        Assert.DoesNotContain("Users", phone.Read("apps").ToString()); // no file paths
        Assert.NotNull(_host.HeardTime);
    }

    [Fact]
    public async Task A_phone_without_the_secret_is_refused_and_removed()
    {
        var link = (await _link.CreateOfferAsync(default)).Link;
        var parts = link.Split('.');
        var secretAt = parts.Length - 3;
        parts[secretAt] = PhoneCrypto.RandomId();
        var phone = new FakePhone(string.Join('.', parts), _relay);
        phone.Pair("Intruder");
        await _link.StepAsync(default);
        Assert.Empty(_link.Phones);
        Assert.DoesNotContain(phone.Id, _relay.Phones);
    }

    [Fact]
    public async Task A_code_ends_with_the_PCs_name()
    {
        var link = (await _link.CreateOfferAsync(default)).Link;
        Assert.Equal(_host.PcName, System.Text.Encoding.UTF8.GetString(PhoneCrypto.Decode(link.Split('.')[^1])));
    }

    [Fact]
    public async Task A_code_works_once()
    {
        var link = (await _link.CreateOfferAsync(default)).Link;
        new FakePhone(link, _relay).Pair("First");
        new FakePhone(link, _relay).Pair("Second");
        await _link.StepAsync(default);
        Assert.Equal("First", Assert.Single(_link.Phones).Name);
    }

    [Fact]
    public async Task Commands_run_without_a_PIN_and_report_back()
    {
        var phone = await ConnectAsync();
        phone.Send(new { @do = "startOverride", kind = "FreeTime", minutes = 30, id = "a" });
        await _link.StepAsync(default);
        var ran = Assert.Single(_host.Ran);
        Assert.Equal((IpcCommands.StartOverride, OverrideKind.FreeTime, 30), (ran.Command, ran.Kind, ran.Minutes));
        var result = phone.Read("now").GetProperty("results")[0];
        Assert.Equal("a", result.GetProperty("id").GetString());
        Assert.True(result.GetProperty("ok").GetBoolean());
    }

    [Theory]
    [InlineData("setParentLock", true)]
    [InlineData("setPinAtPc", false)]
    public async Task A_phone_can_lock_the_PC_and_turn_off_its_PIN(string command, bool on)
    {
        var phone = await ConnectAsync();
        Assert.False(phone.Read("now").GetProperty("parentLock").GetProperty("on").GetBoolean()); // Says that this PC can do it.
        phone.Send(new { @do = command, on, id = "a" });
        await _link.StepAsync(default);
        var ran = Assert.Single(_host.Ran);
        Assert.Equal((command, (bool?)on), (ran.Command, ran.Enabled));
    }

    [Fact]
    public async Task A_phone_can_say_when_a_lock_ends()
    {
        var phone = await ConnectAsync();
        Assert.True(phone.Read("now").GetProperty("parentLock").GetProperty("canEnd").GetBoolean());
        phone.Send(new { @do = "setParentLock", on = true, endMinutes = 60, id = "a" });
        phone.Send(new { @do = "setParentLock", on = true, id = "b" }); // An older app leaves the end as it is.
        await _link.StepAsync(default);
        Assert.Equal(new int?[] { 60, null }, _host.Ran.Select(r => r.EndMinutes));
    }

    [Fact]
    public async Task A_phone_can_ask_for_updates()
    {
        var phone = await ConnectAsync();
        Assert.True(phone.Read("now").TryGetProperty("update", out _)); // How the app knows that this PC can be asked.
        phone.Send(new { @do = "checkForUpdates", id = "a" });
        phone.Send(new { @do = "setBetaUpdates", on = true, id = "b" }); // Only at the PC.
        await _link.StepAsync(default);
        Assert.Equal(IpcCommands.CheckForUpdates, Assert.Single(_host.Ran).Command);
    }

    [Fact]
    public void Downloading_an_update_is_not_news_for_a_phone_every_second()
    {
        var host = new FakeHost();
        string? Update(StatusInfo status) => JsonSerializer.SerializeToElement(PhoneSnapshots.Now(status, host.Config, "SAM-PC", Array.Empty<PhoneSummary>(), "x", Array.Empty<PhoneResult>())).GetProperty("update").GetString();
        var status = host.Status(DateTimeOffset.Now) with { UpdateStatus = "Downloading version 0.9.7… 40%", UpdatePercent = 40 };
        Assert.Equal(Update(status), Update(status with { UpdateStatus = "Downloading version 0.9.7… 41%", UpdatePercent = 41 }));
    }

    [Fact]
    public async Task An_app_is_found_by_its_id()
    {
        var phone = await ConnectAsync();
        var app = phone.Read("apps").GetProperty("apps")[0].GetProperty("id").GetString();
        phone.Send(new { @do = "setAppGroup", app, group = "Always", id = "a" });
        await _link.StepAsync(default);
        Assert.Equal(FakeHost.AppPath, Assert.Single(_host.Ran).ExePath);
    }

    [Fact]
    public async Task Websites_can_be_changed()
    {
        var phone = await ConnectAsync();
        phone.Send(new { @do = "setSiteGroup", site = "group:games", group = "Scheduled", groupId = "games", id = "a" });
        phone.Send(new { @do = "removeSite", rule = "web-example-com", id = "b" });
        phone.Send(new { @do = "setWebsites", on = true, id = "c" });
        phone.Send(new { @do = "setSiteDefault", group = "Always", id = "d" });
        phone.Send(new { @do = "setOtherBrowsers", on = false, id = "e" });
        await _link.StepAsync(default);
        Assert.False(_host.Ran[4].Enabled);
        Assert.Equal(new[] { IpcCommands.SetSiteGroup, IpcCommands.RemoveSite, IpcCommands.SetWebsites, IpcCommands.SetSiteDefault, IpcCommands.SetOtherBrowsers }, _host.Ran.Select(r => r.Command));
        Assert.Equal(("group:games", Group.Scheduled, "games"), (_host.Ran[0].Site, _host.Ran[0].Group, _host.Ran[0].GroupId));
        Assert.Equal("web-example-com", _host.Ran[1].RuleId);
        Assert.True(_host.Ran[2].Enabled);
        Assert.Equal(Group.Always, _host.Ran[3].Group);
    }

    [Fact]
    public void The_list_of_websites_fits_in_the_relay_and_keeps_every_rule()
    {
        var at = DateTimeOffset.Now;
        var opened = Enumerable.Range(0, 500).Select(i => new SiteSummary { Site = $"{i}.{new string('x', 240)}.com", Name = $"{i}.{new string('x', 240)}.com", Domains = new() { $"{i}.{new string('x', 240)}.com" }, LastSeen = at.AddMinutes(i) });
        var ruled = Enumerable.Range(0, 100).Select(i => new SiteSummary { Site = $"site{i}.com", Name = $"Site {i}", Domains = new() { $"site{i}.com" }, RuleId = $"web-{i}" });
        var json = JsonSerializer.Serialize(PhoneSnapshots.Sites(new StatusInfo { Sites = opened.Concat(ruled).ToList() }), PhoneSnapshots.Json);
        Assert.InRange(json.Length, 100_000, 262_144 * 3 / 4 - 1000);
        var sites = JsonDocument.Parse(json).RootElement.GetProperty("sites").EnumerateArray().ToList();
        Assert.Equal(100, sites.Count(s => s.TryGetProperty("rule", out _)));
        Assert.Contains(sites, s => s.GetProperty("site").GetString()!.StartsWith("499.")); // the newest
        Assert.DoesNotContain(sites, s => s.GetProperty("site").GetString()!.StartsWith("0."));
    }

    [Fact]
    public async Task A_repeated_message_runs_once()
    {
        var phone = await ConnectAsync();
        var body = phone.Send(new { @do = "clearOverrides", id = "a" });
        await _link.StepAsync(default);
        _relay.Deliver(phone.Id, "command", body);
        await _link.StepAsync(default);
        Assert.Single(_host.Ran);
    }

    [Fact]
    public async Task A_repeated_message_is_still_refused_after_a_restart()
    {
        var phone = await ConnectAsync();
        var body = phone.Send(new { @do = "clearOverrides", id = "a" });
        await _link.StepAsync(default);
        var restarted = new PhoneLink(_host, new PhoneRelay(new HttpClient(_relay), "https://relay.test/"));
        _relay.Deliver(phone.Id, "command", body);
        await restarted.StepAsync(default);
        Assert.Single(_host.Ran);
    }

    [Fact]
    public async Task An_old_message_is_refused()
    {
        var phone = await ConnectAsync();
        phone.Send(new { @do = "startOverride", kind = "FreeTime", minutes = 30, id = "a" });
        _relay.TimeOffset = TimeSpan.FromMinutes(11);
        await _link.StepAsync(default);
        Assert.Empty(_host.Ran);
        Assert.False(phone.Read("now").GetProperty("results")[0].GetProperty("ok").GetBoolean());
    }

    [Theory]
    [InlineData("maintenance")]
    [InlineData("setParentEmail")]
    [InlineData("nonsense")]
    public async Task Other_commands_are_refused(string command)
    {
        var phone = await ConnectAsync();
        phone.Send(new { @do = command, id = "a" });
        await _link.StepAsync(default);
        Assert.Empty(_host.Ran);
        Assert.False(phone.Read("now").GetProperty("results")[0].GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task One_phone_cannot_send_as_another()
    {
        var mum = await ConnectAsync("Mum");
        var dad = await ConnectAsync("Dad");
        _relay.Deliver(dad.Id, "command", mum.Sealed(new { @do = "clearOverrides", id = "a" }));
        await _link.StepAsync(default);
        Assert.Empty(_host.Ran);
    }

    [Fact]
    public async Task A_removed_phone_can_do_nothing()
    {
        var phone = await ConnectAsync();
        phone.Send(new { @do = "clearOverrides", id = "a" });
        Assert.True(_link.Remove(phone.Id));
        await _link.StepAsync(default);
        Assert.Empty(_host.Ran);
        Assert.DoesNotContain(phone.Id, _relay.Phones);
        Assert.False(_link.Active);
    }

    [Fact]
    public async Task Taking_away_the_phone_connected_first_is_noted_whoever_does_it()
    {
        var first = await ConnectAsync("First");
        var second = await ConnectAsync("Second");
        var third = await ConnectAsync("Third");
        third.Send(new { @do = "removePhone", phone = second.Id, id = "a" });
        await _link.StepAsync(default);
        Assert.Equal(0, _host.FirstRemoved); // The first one can still be asked.
        third.Send(new { @do = "removePhone", phone = first.Id, id = "b" });
        await _link.StepAsync(default);
        Assert.Equal(1, _host.FirstRemoved);
        third.Send(new { @do = "removePhone", phone = third.Id, id = "c" }); // By itself.
        await _link.StepAsync(default);
        Assert.Empty(_link.Phones);
        Assert.Equal(1, _host.FirstRemoved);
        var next = await ConnectAsync();
        _link.Remove(next.Id); // At the PC.
        Assert.Equal(2, _host.FirstRemoved);
    }

    [Fact]
    public async Task A_phone_that_leaves_is_forgotten()
    {
        var phone = await ConnectAsync();
        _relay.Phones.Remove(phone.Id);
        await _link.StepAsync(default);
        Assert.Empty(_link.Phones);
    }

    [Fact]
    public async Task A_second_parent_joins_with_a_code_from_the_first_phone()
    {
        var mum = await ConnectAsync("Mum");
        mum.Send(new { @do = "invite", id = "a" });
        await _link.StepAsync(default);
        var dad = new FakePhone(mum.Read("now").GetProperty("results")[0].GetProperty("link").GetString()!, _relay);
        dad.Pair("Dad");
        await _link.StepAsync(default);
        Assert.Equal(new[] { "Mum", "Dad" }, _link.Phones.Select(p => p.Name));
    }

    [Fact]
    public async Task Asking_for_time_alerts_each_phone_once()
    {
        var phone = await ConnectAsync();
        using var browser = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        phone.Send(new
        {
            @do = "setPush", id = "a",
            push = new { endpoint = "https://push.test/1", p256dh = PhoneCrypto.Encode(PhoneCrypto.PublicBytes(browser)), auth = PhoneCrypto.RandomId() },
        });
        await _link.StepAsync(default);
        Assert.Empty(_relay.Alerts);
        _host.Requests.Add(new TimeRequest(DateTimeOffset.Now, "minecraft", "Minecraft", 30));
        await _link.StepAsync(default);
        await _link.StepAsync(default);
        Assert.Equal("https://push.test/1", Assert.Single(_relay.Alerts));
        Assert.True(_link.Phones[0].Alerts);
    }

    [Fact]
    public async Task A_phone_that_stops_taking_alerts_is_not_tried_again()
    {
        var phone = await ConnectAsync();
        using var browser = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        phone.Send(new { @do = "setPush", id = "a", push = new { endpoint = "https://push.test/gone", p256dh = PhoneCrypto.Encode(PhoneCrypto.PublicBytes(browser)), auth = PhoneCrypto.RandomId() } });
        _host.Requests.Add(new TimeRequest(DateTimeOffset.Now, "minecraft", "Minecraft", 30));
        _host.Clock = DateTimeOffset.Now;
        await _link.StepAsync(default);
        _host.Clock = _host.Now.AddMinutes(3); // Its address isn't new any more.
        await _link.StepAsync(default);
        Assert.False(Assert.Single(_link.Phones).Alerts);
    }

    /// <summary>Google can call an address gone for some seconds after giving it to the phone.</summary>
    [Fact]
    public async Task An_alert_waits_until_a_new_address_is_known()
    {
        _host.Clock = DateTimeOffset.Now;
        await ConnectWithAlertsAsync("Mum");
        _relay.AddressUnknown = true;
        _host.Requests.Add(new TimeRequest(_host.Now, "minecraft", "Minecraft", 30));
        _link.Tell("FocusGuard on SAM-PC", "It was removed.", again: false);
        await _link.StepAsync(default);
        Assert.True(Assert.Single(_link.Phones).Alerts);
        Assert.Empty(_relay.Alerts);
        _relay.AddressUnknown = false;
        _host.Clock = _host.Now.AddSeconds(5);
        await _link.StepAsync(default);
        await _link.StepAsync(default);
        Assert.Equal(2, _relay.Alerts.Count);
    }

    // ---------- Warnings that couldn't be sent when they happened ----------

    /// <summary>The same PC after a restart.</summary>
    private PhoneLink Restarted() => new(_host, new PhoneRelay(new HttpClient(_relay), "https://relay.test/"), "https://app.test/");

    [Fact]
    public async Task A_phone_gets_its_alerts_and_the_activity_in_its_own_language()
    {
        FakePhone phone = null!;
        var read = await ConnectAndReadAsync(p => phone = p);
        Assert.Equal("en", phone.Read("now").GetProperty("language").GetString()); // How the app knows that this PC can be told.
        phone.Send(new { @do = "setPhoneLanguage", language = "de", id = "l" });
        await _link.StepAsync(default);
        await _link.StepAsync(default);
        Assert.Equal("de", phone.Read("now").GetProperty("language").GetString());
        var before = _relay.Alerts.Count;
        _host.Entries.Add(new ActivityEntry(_host.Now, ActivityType.Blocked, "Steam", "Outside Games time"));
        _link.Tell("Rules changed at SAM-PC", "Outside Games time.");
        await _link.StepAsync(default);
        await _link.StepAsync(default);
        var alert = read(before);
        Assert.Equal("Außerhalb der Zeit für Spiele.", alert.GetProperty("body").GetString());
        Assert.Equal("Outside Games time.", alert.GetProperty("english").GetProperty("body").GetString());
        var item = phone.Read("activity").GetProperty("items")[0];
        Assert.Equal("Outside Games time", item.GetProperty("detail").GetString()); // The app goes by this one.
        Assert.Equal("Außerhalb der Zeit für Spiele", item.GetProperty("shownDetail").GetString());

        // Back to English: as it was before there were languages.
        phone.Send(new { @do = "setPhoneLanguage", language = "en", id = "m" });
        await _link.StepAsync(default);
        _link.Tell("Rules changed at SAM-PC", "Outside Games time.");
        await _link.StepAsync(default);
        await _link.StepAsync(default);
        Assert.Equal("Outside Games time.", read(before + 1).GetProperty("body").GetString());
        Assert.False(read(before + 1).TryGetProperty("english", out _));
    }

    private async Task<Func<int, JsonElement>> ConnectAndReadAsync(Action<FakePhone>? connected = null)
    {
        var phone = await ConnectAsync("Mum");
        connected?.Invoke(phone);
        var browser = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var auth = PhoneCrypto.RandomId();
        phone.Send(new { @do = "setPush", id = "a", push = new { endpoint = "https://push.test/1", p256dh = PhoneCrypto.Encode(PhoneCrypto.PublicBytes(browser)), auth } });
        await _link.StepAsync(default);
        return i => ReadPush(_relay.Bodies[i], browser, PhoneCrypto.Decode(auth));
    }

    /// <summary>Opens an alert as a phone's browser does (RFC 8291).</summary>
    private static JsonElement ReadPush(string sent, ECDiffieHellman browser, byte[] auth)
    {
        var bytes = PhoneCrypto.Decode(sent);
        var server = bytes[21..86];
        using var other = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = server[1..33], Y = server[33..] } });
        var secret = HKDF.DeriveKey(HashAlgorithmName.SHA256, browser.DeriveRawSecretAgreement(other.PublicKey), 32, auth,
            Encoding.ASCII.GetBytes("WebPush: info\0").Concat(PhoneCrypto.PublicBytes(browser)).Concat(server).ToArray());
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 16, bytes[..16], Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0"));
        var nonce = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 12, bytes[..16], Encoding.ASCII.GetBytes("Content-Encoding: nonce\0"));
        var plain = new byte[bytes.Length - 86 - 16];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(nonce, bytes.AsSpan(86, plain.Length), bytes.AsSpan(86 + plain.Length), plain);
        return JsonSerializer.Deserialize<JsonElement>(plain.AsSpan(0, Array.LastIndexOf(plain, (byte)2)));
    }

    [Fact]
    public async Task A_warning_waits_through_a_restart_until_it_can_be_sent()
    {
        var read = await ConnectAndReadAsync();
        var start = new DateTimeOffset(2026, 12, 21, 16, 2, 0, TimeSpan.Zero); // A Monday.
        _host.Clock = start;
        _relay.Unreachable = true;
        _link.Tell("FocusGuard on SAM-PC", "An update was blocked.", again: false);
        await Assert.ThrowsAsync<HttpRequestException>(() => _link.StepAsync(default));

        var again = Restarted();
        _host.Clock = start.AddHours(20);
        await Assert.ThrowsAsync<HttpRequestException>(() => again.StepAsync(default));
        _relay.Unreachable = false;
        await again.StepAsync(default);
        await again.StepAsync(default);
        Assert.Single(_relay.Alerts);
        Assert.Equal("Mon 16:02: An update was blocked.", read(0).GetProperty("body").GetString());
        await Restarted().StepAsync(default);
        Assert.Single(_relay.Alerts);
    }

    [Fact]
    public async Task A_warning_sent_at_once_has_no_time_and_each_kind_its_own_place()
    {
        var read = await ConnectAndReadAsync();
        _host.Clock = DateTimeOffset.Now;
        _link.Tell("FocusGuard on SAM-PC", "One.", again: false);
        _link.Tell("Safe Mode on SAM-PC", "Two.", again: false);
        await _link.StepAsync(default);
        Assert.Equal(new[] { "One.", "Two." }, new[] { read(0), read(1) }.Select(a => a.GetProperty("body").GetString()));
        Assert.NotEqual(read(0).GetProperty("tag").GetString(), read(1).GetProperty("tag").GetString());
        Assert.Matches("-news-[A-Za-z0-9_-]+$", read(0).GetProperty("tag").GetString());
    }

    [Fact]
    public async Task Two_warnings_from_the_same_part_are_both_sent()
    {
        await ConnectAndReadAsync();
        _link.Tell("FocusGuard on SAM-PC", "One.", again: false);
        _link.Tell("FocusGuard on SAM-PC", "Two.", again: false);
        _link.Tell("FocusGuard on SAM-PC", "Two.", again: false);
        await _link.StepAsync(default);
        Assert.Equal(2, _relay.Alerts.Count);
    }

    [Fact]
    public async Task Many_late_warnings_share_one_alert()
    {
        var read = await ConnectAndReadAsync();
        var start = new DateTimeOffset(2026, 12, 21, 16, 2, 0, TimeSpan.Zero);
        for (var i = 0; i < 5; i++) { _host.Clock = start.AddMinutes(i); _link.Tell("FocusGuard on SAM-PC", $"Number {i}.", again: false); }
        _host.Clock = start.AddHours(3);
        _link.Tell("Safe Mode on SAM-PC", "Now.", again: false);
        await _link.StepAsync(default);
        await _link.StepAsync(default);
        Assert.Equal(2, _relay.Alerts.Count);
        Assert.Equal("5 earlier warnings from SAM-PC", read(0).GetProperty("title").GetString());
        Assert.Contains("from 16:02 to 16:06", read(0).GetProperty("body").GetString());
        Assert.Equal("Now.", read(1).GetProperty("body").GetString());
    }

    [Fact]
    public async Task Warnings_do_not_wait_for_ever_or_for_a_phone_that_has_gone()
    {
        await ConnectAndReadAsync();
        var start = DateTimeOffset.Now;
        _host.Clock = start;
        for (var i = 0; i < 30; i++) _link.Tell("FocusGuard on SAM-PC", $"Number {i}.", again: false);
        Assert.Equal(20, _host.LoadLink().Waiting.Count);
        Assert.Equal("Number 29.", _host.LoadLink().Waiting[^1].Body);
        _host.Clock = start.AddDays(8);
        await _link.StepAsync(default);
        Assert.Empty(_relay.Alerts);
        Assert.Empty(_host.LoadLink().Waiting);
        _link.Tell("FocusGuard on SAM-PC", "One more.", again: false);
        _link.Remove(_link.Phones[0].Id);
        Assert.Empty(_host.LoadLink().Waiting);
    }

    private async Task CutOffAsync(PhoneLink link, DateTimeOffset from, int minutes, bool online)
    {
        for (var i = 0; i <= minutes; i += 2) { _host.Clock = from.AddMinutes(i); link.CouldNotReach(online); }
        _host.Clock = from.AddMinutes(minutes + 1);
        await link.StepAsync(default);
    }

    [Fact]
    public async Task Being_cut_off_while_the_PC_is_online_is_told_once_it_is_over()
    {
        await ConnectAndReadAsync();
        var start = DateTimeOffset.Now;
        await CutOffAsync(_link, start, 10, online: true);
        Assert.Empty(_host.CutOffs); // Too short to matter.
        await CutOffAsync(_link, start.AddHours(1), 60, online: false);
        Assert.Empty(_host.CutOffs); // The internet was off.
        await CutOffAsync(_link, start.AddHours(3), 30, online: true);
        Assert.Equal((start.AddHours(3), start.AddHours(3).AddMinutes(31)), Assert.Single(_host.CutOffs));
        await _link.StepAsync(default);
        Assert.Single(_host.CutOffs);
    }

    [Fact]
    public async Task Being_cut_off_is_remembered_over_a_restart_and_sleep_does_not_count()
    {
        await ConnectAndReadAsync();
        var start = DateTimeOffset.Now;
        for (var i = 0; i <= 20; i += 2) { _host.Clock = start.AddMinutes(i); _link.CouldNotReach(online: true); }
        var again = Restarted();
        await CutOffAsync(again, start.AddHours(1), 2, online: true);
        Assert.Equal(start, Assert.Single(_host.CutOffs).From);

        _host.Clock = start.AddHours(2);
        again.CouldNotReach(online: true);
        _host.Clock = start.AddHours(12); // It slept.
        again.CouldNotReach(online: true);
        await again.StepAsync(default);
        Assert.Single(_host.CutOffs);
    }

    [Fact]
    public async Task An_alert_for_two_days_without_word_is_left_once_and_can_be_turned_off()
    {
        var phone = await ConnectWithAlertsAsync("Mum");
        await _link.StepAsync(default);
        await _link.StepAsync(default);
        Assert.Equal(new[] { "https://push.test/1" }, _relay.Aways.Where(a => a is not null));
        phone.Send(new { @do = "setAwayAlerts", on = false, id = "b" });
        await _link.StepAsync(default);
        await _link.StepAsync(default);
        Assert.Null(_relay.Aways[^1]);
        Assert.False(_link.Phones[0].AwayAlerts);
        Assert.NotNull(_relay.Alarms[^1]); // The other one stays.
        phone.Send(new { @do = "setAwayAlerts", on = true, id = "c" });
        await _link.StepAsync(default);
        await _link.StepAsync(default);
        Assert.NotNull(_relay.Aways[^1]);
        await _link.SayGoodbyeAsync(default);
        Assert.NotNull(_relay.Aways[^1]);
        await _link.SayGoodbyeAsync(default, removing: true);
        Assert.Null(_relay.Aways[^1]);
    }

    [Fact]
    public async Task A_relay_that_does_not_know_that_alert_yet_is_asked_once()
    {
        _relay.NoAway = true;
        var phone = await ConnectWithAlertsAsync("Mum");
        await _link.StepAsync(default);
        _relay.NoAway = false;
        await _link.StepAsync(default);
        Assert.Empty(_relay.Aways);
        Assert.Equal("SAM-PC", phone.Read("now").GetProperty("pc").GetString()); // The rest went on.
    }

    [Fact]
    public async Task Warnings_from_FocusGuard_itself_have_a_place_for_each_kind()
    {
        var read = await ConnectAndReadAsync();
        _link.Tell("FocusGuard on SAM-PC", "Can't close.", again: false, kind: "close");
        _link.Tell("FocusGuard on SAM-PC", "Cut off until 10.", again: false, kind: "cut-off");
        await _link.StepAsync(default);
        _link.Tell("FocusGuard on SAM-PC", "Cut off until 12.", again: false, kind: "cut-off");
        await _link.StepAsync(default);
        var tags = new[] { read(0), read(1), read(2) }.Select(a => a.GetProperty("tag").GetString()).ToList();
        Assert.NotEqual(tags[0], tags[1]);
        Assert.Equal(tags[1], tags[2]);
    }

    private BackupAlert Backup(Func<PhoneLinkData?>? load = null) => new(new PhoneRelay(new HttpClient(_relay), "https://relay.test/"), load ?? _host.LoadLink);
    private static readonly DateTimeOffset Afternoon = new(2026, 12, 21, 16, 2, 0, TimeSpan.Zero);

    [Fact]
    public async Task The_guard_can_tell_the_phones_when_the_main_service_can_not_start()
    {
        var read = await ConnectAndReadAsync();
        var backup = Backup();
        await backup.StepAsync(Afternoon, default);
        _relay.Unreachable = true;
        backup.Tell("FocusGuard on SAM-PC", "It can't start.", "start", Afternoon);
        await Assert.ThrowsAsync<HttpRequestException>(() => backup.StepAsync(Afternoon, default));
        Assert.True(backup.Waiting);
        _relay.Unreachable = false;
        await backup.StepAsync(Afternoon.AddMinutes(1), default);
        await backup.StepAsync(Afternoon.AddMinutes(2), default);
        Assert.False(backup.Waiting);
        Assert.Single(_relay.Alerts);
        Assert.Equal("It can't start.", read(0).GetProperty("body").GetString());
    }

    [Fact]
    public async Task The_guard_says_that_it_is_over_when_it_could_not_say_so_in_time()
    {
        var read = await ConnectAndReadAsync();
        var backup = Backup();
        backup.Over("Never said.");
        Assert.False(backup.Waiting);
        backup.Tell("FocusGuard on SAM-PC", "It can't start.", "start", Afternoon);
        backup.Over("It couldn't start from 16:02 to 17:00.");
        backup.Over("It couldn't start from 16:02 to 18:30."); // Still running, but it was over at 17:00.
        await backup.StepAsync(Afternoon.AddHours(1), default);
        Assert.Equal("It couldn't start from 16:02 to 17:00.", read(0).GetProperty("body").GetString());
    }

    [Theory]
    [InlineData("https://push.test/gone", null)]
    [InlineData("https://push.test/1", "not a key")]
    public async Task The_guard_passes_over_a_phone_that_can_not_be_told(string endpoint, string? key)
    {
        await ConnectAndReadAsync();
        var data = _host.LoadLink();
        var good = data.Phones[0];
        var bad = good with { Id = "bad", Push = good.Push! with { Endpoint = endpoint, P256dh = key ?? good.Push!.P256dh } };
        var backup = Backup(() => data with { Phones = new() { bad, good } });
        backup.Tell("FocusGuard on SAM-PC", "It can't start.", "start", Afternoon);
        await backup.StepAsync(Afternoon, default);
        Assert.False(backup.Waiting);
        Assert.Single(_relay.Alerts);
    }

    [Fact]
    public async Task The_guard_waits_when_the_phones_can_not_be_read()
    {
        await ConnectAndReadAsync();
        PhoneLinkData? data = null;
        var backup = Backup(() => data);
        backup.Tell("FocusGuard on SAM-PC", "It can't start.", "start", Afternoon);
        await Assert.ThrowsAsync<IOException>(() => backup.StepAsync(Afternoon, default));
        data = _host.LoadLink();
        await backup.StepAsync(Afternoon, default);
        Assert.Single(_relay.Alerts);
    }

    private static ActivityEntry Change(DateTimeOffset at, string name = "Roblox") => new(at, ActivityType.Sorted, name, "Put in Games, because it's on FocusGuard's app list") { RuleId = "roblox" };

    [Fact]
    public async Task Changes_are_told_once_a_day_even_after_a_restart()
    {
        var phone = await ConnectWithAlertsAsync("Mum");
        var noon = new DateTimeOffset(DateTime.Today.AddDays(1).AddHours(12));
        _host.Clock = noon;
        _host.Changes.Add(Change(noon.AddMinutes(-2)));
        await _link.StepAsync(default);
        Assert.Empty(_relay.Alerts); // More may be coming.
        _host.Clock = noon.AddMinutes(20);
        await _link.StepAsync(default);
        await _link.StepAsync(default);
        Assert.Single(_relay.Alerts);

        var again = new PhoneLink(_host, new PhoneRelay(new HttpClient(_relay), "https://relay.test/"), "https://app.test/");
        _host.Changes.Insert(0, Change(noon.AddHours(1), "Steam"));
        _host.Clock = noon.AddHours(2);
        await again.StepAsync(default);
        Assert.Single(_relay.Alerts);
        _host.Clock = noon.AddDays(1);
        await again.StepAsync(default);
        await again.StepAsync(default);
        Assert.Equal(2, _relay.Alerts.Count);
    }

    [Fact]
    public async Task A_phone_can_turn_off_being_told_about_changes_and_keep_its_other_alerts()
    {
        var phone = await ConnectWithAlertsAsync("Mum");
        phone.Send(new { @do = "setChangeAlerts", on = false, id = "b" });
        await _link.StepAsync(default);
        Assert.False(_link.Phones[0].ChangeAlerts);
        var noon = new DateTimeOffset(DateTime.Today.AddDays(1).AddHours(12));
        _host.Clock = noon;
        _host.Changes.Add(Change(noon.AddHours(-1)));
        await _link.StepAsync(default);
        Assert.Empty(_relay.Alerts);
        Assert.True(_link.Phones[0].Alerts);
    }

    private static readonly DateOnly Monday = new(2027, 1, 4);
    private static DateTimeOffset On(int day, int hour, int minute = 0) => new(2027, 1, day, hour, minute, 0, TimeSpan.Zero);
    private static Weeks SomeWeeks(int minutes = 90) => new(default,
        new WeekSummary { From = Monday, Groups = { new("Games", minutes) }, AppsClosed = 2 }, new WeekSummary { From = Monday.AddDays(-7), Groups = { new("Videos", 60) } });

    [Fact]
    public async Task A_phone_is_sent_the_weekly_summary_once_even_after_a_restart()
    {
        var phone = await ConnectWithAlertsAsync("Mum");
        _host.Week = SomeWeeks();
        _host.Clock = On(10, 17, 59);
        await _link.StepAsync(default);
        Assert.Empty(_relay.Alerts);
        _host.Clock = On(10, 18);
        await _link.StepAsync(default);
        await _link.StepAsync(default);
        Assert.Single(_relay.Alerts);
        var again = new PhoneLink(_host, new PhoneRelay(new HttpClient(_relay), "https://relay.test/"), "https://app.test/");
        _host.Clock = On(10, 20);
        await again.StepAsync(default);
        Assert.Single(_relay.Alerts);
        // Monday: that week is now the last one, and the phone has been told about it.
        _host.Week = new Weeks(default, new WeekSummary { From = Monday.AddDays(7) }, SomeWeeks().This);
        _host.Clock = On(11, 10);
        await again.StepAsync(default);
        Assert.Single(_relay.Alerts);
        Assert.Equal(90, phone.Read("now").GetProperty("weeks").GetProperty("last").GetProperty("groups")[0].GetProperty("minutes").GetInt32());
    }

    [Fact]
    public async Task A_phone_can_turn_off_the_weekly_summary_and_keep_its_other_alerts()
    {
        var phone = await ConnectWithAlertsAsync("Mum");
        phone.Send(new { @do = "setWeekAlerts", on = false, id = "b" });
        await _link.StepAsync(default);
        Assert.False(_link.Phones[0].WeekAlerts);
        _host.Week = SomeWeeks();
        _host.Clock = On(10, 19);
        await _link.StepAsync(default);
        Assert.Empty(_relay.Alerts);
        Assert.True(_link.Phones[0].Alerts);
        Assert.True(_link.Phones[0].ChangeAlerts);
        Assert.False(phone.Read("now").GetProperty("phones")[0].GetProperty("week").GetBoolean());
    }

    [Fact]
    public async Task No_weekly_summary_while_blocking_is_off()
    {
        await ConnectWithAlertsAsync("Mum");
        _host.Week = SomeWeeks();
        _host.Enabled = false;
        _host.Clock = On(10, 19);
        await _link.StepAsync(default);
        Assert.Empty(_relay.Alerts);
    }

    [Fact]
    public async Task Time_this_week_is_sent_only_to_a_phone_with_the_app_open_or_with_the_summary()
    {
        var phone = await ConnectWithAlertsAsync("Mum");
        int Minutes() => phone.Read("now").GetProperty("weeks").GetProperty("this").GetProperty("groups")[0].GetProperty("minutes").GetInt32();
        _host.Week = SomeWeeks(90);
        _host.Clock = On(9, 12);
        await _link.StepAsync(default);
        Assert.Equal(90, Minutes());
        _relay.AppOpen = false;
        _host.Week = SomeWeeks(95);
        await _link.StepAsync(default);
        Assert.Equal(90, Minutes());
        _host.Week = SomeWeeks(100);
        _host.Clock = On(10, 18);
        await _link.StepAsync(default);
        Assert.Single(_relay.Alerts);
        Assert.Equal(100, Minutes());
        var week = phone.Read("now").GetProperty("weeks").GetProperty("this");
        Assert.Equal(("2027-01-04", "2027-01-10", 2), (week.GetProperty("from").GetString(), week.GetProperty("to").GetString(), week.GetProperty("appsClosed").GetInt32()));
        Assert.False(week.TryGetProperty("timeFrom", out _));
    }

    [Fact]
    public async Task A_phone_can_undo_a_change_and_say_it_was_seen()
    {
        var phone = await ConnectAsync();
        var at = DateTimeOffset.Now;
        phone.Send(new { @do = "undoChange", rule = "roblox", id = "a" });
        phone.Send(new { @do = "changesSeen", seenUpTo = at, id = "b" });
        await _link.StepAsync(default);
        Assert.Equal((IpcCommands.UndoChange, "roblox"), (_host.Ran[0].Command, _host.Ran[0].RuleId));
        Assert.Equal((IpcCommands.ChangesSeen, at), (_host.Ran[1].Command, _host.Ran[1].SeenUpTo));
    }

    [Fact]
    public async Task Unchanged_snapshots_are_not_sent_again()
    {
        await ConnectAsync();
        await _link.StepAsync(default);
        var sent = _relay.Puts;
        await _link.StepAsync(default);
        Assert.Equal(sent, _relay.Puts);
    }

    [Fact]
    public async Task A_relay_that_lost_its_data_is_registered_with_again()
    {
        await ConnectAsync();
        _relay.Forget();
        await _link.StepAsync(default);
        Assert.Single(_link.Phones);
        Assert.Single(_relay.Phones); // put back, so the phone carries on working
    }

    private async Task<FakePhone> ConnectWithAlertsAsync(string name, string endpoint = "https://push.test/1")
    {
        var phone = await ConnectAsync(name);
        using var browser = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        phone.Send(new { @do = "setPush", id = "a", push = new { endpoint, p256dh = PhoneCrypto.Encode(PhoneCrypto.PublicBytes(browser)), auth = PhoneCrypto.RandomId() } });
        await _link.StepAsync(default);
        return phone;
    }

    [Fact]
    public async Task A_picture_of_a_website_reaches_only_the_phone_that_asked_and_is_taken_away_again()
    {
        _host.Link = _link;
        _host.Clock = DateTimeOffset.Now;
        var phone = await ConnectAsync();
        phone.Send(new { @do = "previewSite", rule = "site:maths.org", id = "p1" });
        await _link.StepAsync(default); // Doesn't wait for it.
        _host.Preview.SetResult(new SitePreview { Site = "maths.org", Picture = new byte[SitePreviews.MostBytes], Blurred = true });
        Assert.True(await _host.Checks.WaitAsync(TimeSpan.FromSeconds(5)));
        await _link.StepAsync(default);
        var got = phone.Read("preview");
        Assert.Equal(("p1", "maths.org", true), (got.GetProperty("id").GetString(), got.GetProperty("site").GetString(), got.GetProperty("blurred").GetBoolean()));
        Assert.Equal(SitePreviews.MostBytes, got.GetProperty("picture").GetBytesFromBase64().Length);

        _host.Clock = _host.Now.AddMinutes(3);
        await _link.StepAsync(default);
        Assert.False(phone.Read("preview").TryGetProperty("picture", out _));
    }

    [Fact]
    public async Task A_report_is_read_on_the_phone_and_only_that_one_is_sent()
    {
        _host.Link = _link;
        var phone = await ConnectAsync();
        phone.Send(new { @do = "makeReport", id = "r1" });
        await _link.StepAsync(default); // Doesn't wait for it.
        _host.Report.SetResult("FocusCollie 1.0, closed apps");
        Assert.True(await _host.Checks.WaitAsync(TimeSpan.FromSeconds(5)));
        await _link.StepAsync(default);
        Assert.Equal(("r1", "FocusCollie 1.0, closed apps"), (phone.Read("report").GetProperty("id").GetString(), phone.Read("report").GetProperty("text").GetString()));

        phone.Send(new { @do = "sendReport", report = "other", id = "s0" });
        _host.ReportError = "No";
        phone.Send(new { @do = "sendReport", report = "r1", note = "Sound", id = "s1" });
        await _link.StepAsync(default);
        Assert.Equal(new[] { "FocusCollie 1.0, closed apps|Sound||Mum's iPhone" }, _host.Reports);
        _host.ReportError = null;
        phone.Send(new { @do = "sendReport", report = "r1", note = "Sound", id = "s2" });
        await _link.StepAsync(default);
        Assert.Equal(2, _host.Reports.Count);
        Assert.False(phone.Read("report").TryGetProperty("text", out _)); // Taken away once it's sent.
        phone.Send(new { @do = "sendReport", report = "r1", id = "s3" });
        await _link.StepAsync(default);
        Assert.Equal(2, _host.Reports.Count);
    }

    [Fact]
    public async Task An_alarm_is_left_once_and_taken_away_when_blocking_or_alerts_are_off()
    {
        var phone = await ConnectWithAlertsAsync("Mum");
        await _link.StepAsync(default);
        Assert.Equal(new[] { "https://push.test/1" }, _relay.Alarms);
        _host.Enabled = false;
        await _link.StepAsync(default);
        await _link.StepAsync(default);
        _host.Enabled = true;
        await _link.StepAsync(default);
        phone.Send(new { @do = "setPush", id = "b" });
        await _link.StepAsync(default);
        Assert.Equal(new[] { "https://push.test/1", null, "https://push.test/1", null }, _relay.Alarms);
    }

    [Fact]
    public async Task A_relay_that_lost_its_data_gets_the_alarm_again()
    {
        await ConnectWithAlertsAsync("Mum");
        _relay.Forget();
        await _link.StepAsync(default);
        Assert.Equal(2, _relay.Alarms.Count);
    }

    [Fact]
    public async Task Goodbye_is_only_said_with_a_phone_connected()
    {
        await _link.SayGoodbyeAsync(default);
        Assert.Equal(0, _relay.Goodbyes);
        await ConnectAsync();
        await _link.SayGoodbyeAsync(default);
        Assert.Equal(1, _relay.Goodbyes);
        _link.Asleep = true;
        await _link.StepAsync(default);
        Assert.True(_relay.Asleep);
        _link.Asleep = false;
        await _link.StepAsync(default);
        Assert.False(_relay.Asleep);
    }

    [Fact]
    public async Task Connecting_another_phone_is_noted_and_the_first_phone_is_told()
    {
        await ConnectWithAlertsAsync("Mum");
        await ConnectAsync("Stranger");
        Assert.Equal(new[] { "Mum: Connected", "Stranger: Connected" }, _host.Noted);
        Assert.Single(_relay.Alerts);
    }

    [Fact]
    public async Task News_reaches_the_phones_Activity_even_with_the_app_closed()
    {
        var phone = await ConnectWithAlertsAsync("Mum");
        _relay.AppOpen = false;
        _host.Entries.Add(new ActivityEntry(DateTimeOffset.Now, ActivityType.Alert, "FocusGuard", "Its health check was removed"));
        _link.Tell("FocusGuard on SAM-PC", "Its health check was removed.");
        await _link.StepAsync(default);
        Assert.Single(_relay.Alerts);
        Assert.Equal("Its health check was removed", phone.Read("activity").GetProperty("items")[0].GetProperty("detail").GetString());
    }

    [Fact]
    public async Task News_is_still_told_when_Activity_cannot_be_sent()
    {
        await ConnectWithAlertsAsync("Mum");
        _host.Entries.Add(new ActivityEntry(DateTimeOffset.Now, ActivityType.Alert, "FocusGuard", "New"));
        _relay.RefusePuts = _relay.Phones.Single();
        _link.Tell("FocusGuard on SAM-PC", "New.");
        await _link.StepAsync(default);
        Assert.Single(_relay.Alerts);
    }

    [Fact]
    public async Task News_is_still_told_when_sending_Activity_takes_too_long()
    {
        await ConnectWithAlertsAsync("Mum");
        _host.Entries.Add(new ActivityEntry(DateTimeOffset.Now, ActivityType.Alert, "FocusGuard", "New"));
        _relay.SlowPuts = true;
        _link.Tell("FocusGuard on SAM-PC", "New.");
        await _link.StepAsync(default);
        Assert.Single(_relay.Alerts);
    }

    [Fact]
    public async Task The_same_warning_is_not_sent_every_hour()
    {
        await ConnectWithAlertsAsync("Mum");
        var start = DateTimeOffset.Now;
        async Task<int> TellAt(double hours, string body, bool again = false)
        {
            _host.Clock = start.AddHours(hours);
            _link.Tell("FocusGuard on SAM-PC", body, again: again);
            await _link.StepAsync(default);
            return _relay.Alerts.Count;
        }
        Assert.Equal(1, await TellAt(0, "It was removed."));
        Assert.Equal(1, await TellAt(1, "It was removed."));
        Assert.Equal(2, await TellAt(2, "Something else."));
        Assert.Equal(2, await TellAt(5.9, "It was removed."));
        Assert.Equal(3, await TellAt(6.1, "It was removed."));
        // Someone pressing Forgot PIN counts every time.
        Assert.Equal(4, await TellAt(6.2, "It was removed.", again: true));
    }

    private const string Why = "Security software may be stopping it: check its rules for FocusGuard, and put a password on it.";

    [Fact]
    public async Task Apps_that_could_not_be_closed_share_one_alert()
    {
        await ConnectWithAlertsAsync("Mum");
        foreach (var app in new[] { "node", "CCXProcess", "CoreSync" }) _link.Tell($"{app} on SAM-PC", AppReport.CannotCloseAlert(Why, 5), again: false, item: app);
        _link.Tell("Parent PIN on SAM-PC", "Several wrong PINs were typed.", item: "Parent PIN");
        await _link.StepAsync(default);
        Assert.Equal(2, _relay.Alerts.Count);
        _link.Tell("node on SAM-PC", AppReport.CannotCloseAlert(Why, 5), again: false, item: "node");
        await _link.StepAsync(default);
        Assert.Equal(2, _relay.Alerts.Count);
    }

    [Theory]
    [InlineData("a,b", "2 apps stayed open on PC", "closing a and b.")]
    [InlineData("a,b,c,d", "4 apps stayed open on PC", "closing a, b, c and d.")]
    [InlineData("a,b,c,d,e", "5 apps stayed open on PC", "closing a, b, c and 2 more.")]
    public void One_alert_names_the_apps_that_stayed_open(string names, string title, string part)
    {
        var alert = AppReport.CannotCloseSeveral(names.Split(','), "PC", AppReport.CannotCloseAlert(Why, 5));
        Assert.Equal(title, alert.Title);
        Assert.Contains(part, alert.Body);
        Assert.True(AppReport.CannotCloseSeveral(Enumerable.Repeat(new string('x', 60), 9).ToList(), "PC", AppReport.CannotCloseAlert(Why, 5)).Body.Length <= 200);
    }

    [Fact]
    public async Task A_warning_that_did_not_get_through_is_not_counted_as_told()
    {
        await ConnectWithAlertsAsync("Mum");
        var start = DateTimeOffset.Now;
        _host.Clock = start;
        _relay.RefusePushes = true;
        _link.Tell("FocusGuard on SAM-PC", "It was removed.", again: false);
        await _link.StepAsync(default);
        Assert.Empty(_relay.Alerts);
        _relay.RefusePushes = false;
        _host.Clock = start.AddHours(1);
        _link.Tell("FocusGuard on SAM-PC", "It was removed.", again: false);
        await _link.StepAsync(default);
        Assert.Single(_relay.Alerts);
    }

    [Fact]
    public async Task Asking_again_and_again_sends_few_alerts()
    {
        await ConnectWithAlertsAsync("Mum");
        for (var i = 0; i < 5; i++)
        {
            _host.Requests.Clear();
            _host.Requests.Add(new TimeRequest(DateTimeOffset.Now, "minecraft", "Minecraft", 30));
            await _link.StepAsync(default);
        }
        Assert.Single(_relay.Alerts);
        _host.Requests.Clear();
        for (var i = 0; i < 30; i++) _host.Requests.Add(new TimeRequest(DateTimeOffset.Now, $"app{i}", $"App {i}", 30));
        await _link.StepAsync(default);
        Assert.Equal(6, _relay.Alerts.Count);
    }

    [Fact]
    public async Task Apps_asked_for_in_one_go_share_one_alert()
    {
        await ConnectWithAlertsAsync("Mum");
        var at = DateTimeOffset.Now;
        for (var i = 0; i < 8; i++) _host.Requests.Add(new TimeRequest(at, $"app{i}", $"App {i}", 30));
        await _link.StepAsync(default);
        await _link.StepAsync(default);
        Assert.Single(_relay.Alerts);
        _host.Requests.Add(new TimeRequest(at.AddSeconds(5), "minecraft", "Minecraft", 30)); // The group used up only one alert.
        await _link.StepAsync(default);
        Assert.Equal(2, _relay.Alerts.Count);
    }

    [Fact]
    public async Task New_names_in_a_group_do_not_get_round_the_limit_on_alerts()
    {
        await ConnectWithAlertsAsync("Mum");
        for (var i = 1; i <= 20; i++)
        {
            _host.Requests.Clear();
            var at = DateTimeOffset.Now.AddMilliseconds(i);
            for (var n = 0; n < i; n++) _host.Requests.Add(new TimeRequest(at, $"app{n}", $"App {n}", 30));
            await _link.StepAsync(default);
        }
        Assert.Equal(6, _relay.Alerts.Count);
    }

    [Fact]
    public async Task Alert_details_that_cannot_work_are_refused()
    {
        var phone = await ConnectAsync();
        phone.Send(new { @do = "setPush", id = "a", push = new { endpoint = "https://push.test/1" } });
        _host.Requests.Add(new TimeRequest(DateTimeOffset.Now, "minecraft", "Minecraft", 30));
        await _link.StepAsync(default);
        Assert.False(phone.Read("now").GetProperty("results")[0].GetProperty("ok").GetBoolean());
        Assert.False(_link.Phones[0].Alerts);
    }

    [Fact]
    public async Task Trouble_with_one_phone_does_not_stop_the_others()
    {
        var bad = await ConnectAsync("Bad");
        var good = await ConnectAsync("Good");
        _relay.RefusePuts = bad.Id;
        _host.Requests.Add(new TimeRequest(DateTimeOffset.Now, "minecraft", "Minecraft", 30));
        await _link.StepAsync(default);
        Assert.Equal(1, good.Read("now").GetProperty("requests").GetArrayLength());
    }

    // ---------- Stand-ins ----------

    [Theory]
    [InlineData("*unlisted*", "Other apps and sites")]
    [InlineData("*unlisted*:robloxplayer.exe", "Roblox")]
    [InlineData("*unlisted*:mystery.exe", "mystery")]
    [InlineData("site:example.com", "example.com")]
    public void An_unlock_of_an_app_on_no_list_shows_the_apps_name(string ruleId, string name)
    {
        var host = new FakeHost();
        var status = host.Status(DateTimeOffset.Now) with
        {
            ActiveOverrides = new() { new Override { Kind = OverrideKind.UnlockItem, RuleId = ruleId, Until = DateTimeOffset.Now.AddHours(1) } },
        };
        var now = JsonSerializer.SerializeToElement(PhoneSnapshots.Now(status, host.Config, "SAM-PC", Array.Empty<PhoneSummary>(), "x", Array.Empty<PhoneResult>()));
        Assert.Equal(name, now.GetProperty("unlocks")[0].GetProperty("name").GetString());
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void The_phone_is_told_when_single_things_have_a_choice_for_homework(bool? choice, bool told)
    {
        var host = new FakeHost();
        JsonElement Now(LimiterConfig config) => JsonSerializer.SerializeToElement(PhoneSnapshots.Now(host.Status(DateTimeOffset.Now), config, "SAM-PC", Array.Empty<PhoneSummary>(), "x", Array.Empty<PhoneResult>()));
        var app = Now(host.Config with { Rules = new() { new Rule { Id = "a", Name = "A", AllowInHomework = choice } } });
        var site = Now(host.Config with { Rules = new(), SiteLists = new() { new SiteListChoice("games", Group.Blocked, null) { AllowInHomework = choice } } });
        Assert.All(new[] { app, site }, now => Assert.Equal(told, now.GetProperty("homeworkChoices").ValueKind == JsonValueKind.True));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public void Websites_are_only_offered_for_unlocking_while_website_rules_are_on(bool on, int rules)
    {
        var status = new StatusInfo
        {
            WebsitesOn = on,
            Rules = new() { new RuleSummary("steam", "Steam", RuleKind.App, Group.Blocked), new RuleSummary("site:example.com", "example.com", RuleKind.Site, Group.Blocked) },
        };
        Assert.Equal(rules, JsonSerializer.SerializeToElement(PhoneSnapshots.Apps(status)).GetProperty("rules").GetArrayLength());
    }

    [Fact]
    public void An_app_on_set_times_says_which_group_it_is_in()
    {
        var status = new StatusInfo { Rules = new() { new("minecraft", "Minecraft", RuleKind.App, Group.Scheduled, "games"), new("steam", "Steam", RuleKind.App, Group.Blocked, "games") } };
        var rules = JsonSerializer.SerializeToElement(PhoneSnapshots.Apps(status), PhoneSnapshots.Json).GetProperty("rules");
        Assert.Equal("games", rules[0].GetProperty("groupId").GetString());
        Assert.False(rules[1].TryGetProperty("groupId", out _));
    }

    [Fact]
    public async Task Each_new_code_is_counted_so_the_service_checks_straight_away()
    {
        await _link.CreateOfferAsync(default);
        await _link.CreateOfferAsync(default);
        Assert.Equal(2, _link.OffersMade);
    }

    private sealed class FakeHost : IPhoneHost
    {
        public const string AppPath = @"C:\Users\Sam\AppData\Roblox\RobloxPlayer.exe";
        private PhoneLinkData _saved = new();
        public readonly List<IpcRequest> Ran = new();
        public readonly List<TimeRequest> Requests = new();
        public string PcName => "SAM-PC";
        public LimiterConfig Config { get; set; } = new() { EnforcedUsers = new() { "Sam" } };
        public bool Enabled = true;
        public StatusInfo Status(DateTimeOffset now) => new()
        {
            Enabled = Enabled,
            ChangesUnseen = Changes.Count,
            PendingRequests = Requests.ToList(),
            SeenApps = new() { new SeenApp { Path = AppPath, ExeName = "RobloxPlayer.exe", DisplayName = "Roblox" } },
        };
        public readonly List<ActivityEntry> Entries = new();
        public List<ActivityEntry> Activity(DateTimeOffset now) => Entries.ToList();
        public IpcResponse Execute(IpcRequest request, PhoneSummary phone) { Ran.Add(request); OnRun?.Invoke(); return IpcResponse.Success(); }
        public Action? OnRun;
        public readonly List<string> Shared = new();
        public void UseRules(IReadOnlyDictionary<string, JsonElement> parts, IReadOnlyDictionary<string, string> saw, bool confirmed, PhoneSummary phone) { CheckNotLocked(); Config = SharedRules.Use(Config, parts, saw); }
        public void SharingChanged(RuleSharing? sharing, PhoneSummary? phone) { CheckNotLocked(); Shared.Add($"{sharing?.With.Count}|{phone?.Name}"); }
        public TaskCompletionSource<string> Report = new();
        public readonly TaskCompletionSource<SitePreview> Preview = new();
        public Task<SitePreview> PreviewAsync(string? rule, string? site) => Preview.Task;
        public readonly List<string> Reports = new();
        public string? ReportError;
        public Task<string> MakeReportAsync() => Report.Task;
        public Task<IpcResponse> SendReportAsync(string report, string? note, string? email, PhoneSummary phone, CancellationToken ct)
        {
            Reports.Add($"{report}|{note}|{email}|{phone.Name}");
            return Task.FromResult(ReportError is null ? IpcResponse.Success() : IpcResponse.Fail(ReportError));
        }
        public readonly List<(DateTimeOffset From, DateTimeOffset To)> CutOffs = new();
        public void WasCutOff(DateTimeOffset from, DateTimeOffset to) { CheckNotLocked(); CutOffs.Add((from, to)); }
        public readonly SemaphoreSlim Checks = new(0);
        public void CheckNow() { CheckNotLocked(); Checks.Release(); }
        public readonly List<string> Noted = new();
        public int FirstRemoved;
        public void FirstPhoneRemoved() { CheckNotLocked(); FirstRemoved++; }
        public DateTimeOffset? HeardTime;
        public void RelayTime(DateTimeOffset time) => HeardTime = time;
        public void PhoneChanged(string phoneName, string what) { CheckNotLocked(); Noted.Add($"{phoneName}: {what}"); }
        public DateTimeOffset Now { get { CheckNotLocked(); return Clock ?? DateTimeOffset.Now; } }
        public DateTimeOffset? Clock;
        public readonly List<ActivityEntry> Changes = new();
        public Weeks? Week;
        public Weeks? Weeks(DateTimeOffset now) => Week is null ? null : Week with { Now = now };
        public List<ActivityEntry> UnseenChanges(DateTimeOffset now) => Changes.ToList();

        /// <summary>
        /// The service locks its own state here, and asks for <see cref="PhoneLink.Phones"/> while holding that lock.
        /// So the link must never call these while it holds its lock, or the two could wait for each other for ever.
        /// </summary>
        public PhoneLink? Link;
        private void CheckNotLocked()
        {
            if (Link is not { } link) return;
            var asking = new Thread(() => _ = link.Phones) { IsBackground = true };
            asking.Start();
            Assert.True(asking.Join(TimeSpan.FromSeconds(5)), "Called while the phone link holds its lock.");
        }

        public PhoneLinkData LoadLink() => _saved;
        public void SaveLink(PhoneLinkData data) => _saved = JsonSerializer.Deserialize<PhoneLinkData>(JsonSerializer.Serialize(data, Store.JsonOptions), Store.JsonOptions)!;
        public readonly List<string> Logs = new();
        public void Log(string message, Exception? error = null) => Logs.Add(message);
    }

    /// <summary>The phone's half, as phone/link.js does it.</summary>
    private sealed class FakePhone
    {
        private readonly string _pc;
        private readonly byte[] _secret;
        private readonly byte[] _pcPublic;
        private readonly FakeRelay _relay;
        private byte[] _up = Array.Empty<byte>(), _down = Array.Empty<byte>();
        private long _n;
        public string Id { get; } = PhoneCrypto.RandomId();

        public FakePhone(string link, FakeRelay relay)
        {
            var parts = link[(link.IndexOf('#') + 1)..].Split('.');
            Assert.Equal("1", parts[0]);
            (_pc, _secret, _pcPublic, _relay) = (parts[1], PhoneCrypto.Decode(parts[2]), PhoneCrypto.Decode(parts[3]), relay);
        }

        public void Pair(string name)
        {
            using var key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            (_up, _down) = PhoneCrypto.LinkKeys(key, _pcPublic, _secret, _pc, Id);
            var body = JsonSerializer.SerializeToUtf8Bytes(new { pub = PhoneCrypto.Encode(PhoneCrypto.PublicBytes(key)), name, tokenHash = new string('a', 64) });
            _relay.Phones.Add(Id);
            _relay.Deliver(Id, "pair", PhoneCrypto.Seal(PhoneCrypto.PairKey(_secret), $"pair|{_pc}|{Id}", body));
        }

        public string Sealed(object command)
        {
            var json = JsonSerializer.SerializeToNode(command)!.AsObject();
            json["n"] = _n = Math.Max(_n + 1, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            return PhoneCrypto.Seal(_up, $"up|{_pc}|{Id}", Encoding.UTF8.GetBytes(json.ToJsonString()));
        }

        public string Send(object command)
        {
            var body = Sealed(command);
            _relay.Deliver(Id, "command", body);
            return body;
        }

        public JsonElement Read(string slot) =>
            JsonSerializer.Deserialize<JsonElement>(PhoneCrypto.Open(_down, $"down|{_pc}|{Id}|{slot}", _relay.Slots[(Id, slot)])).GetProperty("d");
    }

    private sealed class FakeRelay : HttpMessageHandler
    {
        private readonly List<RelayMessage> _messages = new();
        private bool _known;
        private long _next;
        public readonly HashSet<string> Phones = new();
        public readonly Dictionary<(string, string), string> Slots = new();
        public readonly List<string> Alerts = new();
        public readonly List<string?> Alarms = new();
        public int Goodbyes;
        public bool Asleep;
        public bool AppOpen = true;
        public int Puts;
        public string? RefusePuts;
        public bool RefusePushes;
        public bool AddressUnknown;
        public bool Unreachable;
        /// <summary>As relay.php was before it took these.</summary>
        public bool NoAway;
        public bool NoRules, RefuseRules;
        public readonly List<string?> Aways = new();
        public readonly List<string> Bodies = new();
        public bool SlowPuts;
        public TimeSpan TimeOffset;

        public void Deliver(string phone, string kind, string body) => _messages.Add(new RelayMessage(++_next, phone, kind, body));
        public void Forget() { _known = false; Phones.Clear(); _messages.Clear(); }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var r = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            if (Unreachable) throw new HttpRequestException("No such host is known.");
            string S(string name) => r.GetProperty(name).GetString()!;
            var op = S("op");
            if (op == "pc.register")
            {
                if (!_known) foreach (var p in r.GetProperty("phones").EnumerateArray()) Phones.Add(p.GetProperty("id").GetString()!);
                _known = true;
            }
            if (op == "pc.put" && SlowPuts) throw new TaskCanceledException(); // As HttpClient does when its time is up.
            if (op == "pc.poll") Asleep = r.GetProperty("asleep").GetBoolean();
            object answer = !_known ? new { ok = false, error = "unknown" } : op switch
            {
                "pc.poll" => Poll(r.GetProperty("ack").EnumerateArray().Select(a => a.GetInt64()).ToHashSet()),
                "pc.put" when S("phone") == RefusePuts => new { ok = false, error = "bad body" },
                "pc.put" when RefuseRules && S("slot") == "rules" => new { ok = false, error = "bad body" },
                "pc.put" when NoRules && S("slot") == "rules" => new { ok = false, error = "bad slot" },
                "pc.put" => Put(S("phone"), S("slot"), S("body")),
                "pc.remove" => Remove(S("phone")),
                "pc.push" when AddressUnknown || S("endpoint").EndsWith("gone") => new { ok = false, error = "gone" },
                "pc.push" when RefusePushes => new { ok = false, error = "push 503" },
                "pc.push" => Push(S("endpoint"), S("body")),
                "pc.away" when NoAway => new { ok = false, error = "bad op" },
                "pc.away" => Away(r.TryGetProperty("endpoint", out var a) ? a.GetString() : null),
                "pc.alarm" => Alarm(r.TryGetProperty("endpoint", out var e) ? e.GetString() : null),
                "pc.bye" => Bye(),
                _ => new { ok = true },
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(answer) };
        }

        private object Poll(HashSet<long> ack)
        {
            _messages.RemoveAll(m => ack.Contains(m.Id));
            return new
            {
                ok = true, time = (DateTimeOffset.UtcNow + TimeOffset).ToUnixTimeMilliseconds(), next = 2,
                messages = _messages.ToList(), watching = AppOpen ? Phones : new HashSet<string>(), phones = Phones,
            };
        }

        private object Put(string phone, string slot, string body) { Puts++; Slots[(phone, slot)] = body; return new { ok = true }; }
        private object Remove(string phone) { Phones.Remove(phone); _messages.RemoveAll(m => m.Phone == phone); return new { ok = true }; }
        private object Alarm(string? endpoint) { Alarms.Add(endpoint); return new { ok = true }; }
        private object Bye() { Goodbyes++; return new { ok = true }; }
        private object Away(string? endpoint) { Aways.Add(endpoint); return new { ok = true }; }
        private object Push(string endpoint, string body) { Alerts.Add(endpoint); Bodies.Add(body); return new { ok = true }; }
    }
}
