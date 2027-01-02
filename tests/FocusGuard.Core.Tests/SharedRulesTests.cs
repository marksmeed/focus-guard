using System.IO.Compression;
using System.Text.Json;
using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public sealed class SharedRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 16, 0, 0, TimeSpan.Zero);
    private static LimiterConfig Fresh() => SiteRules.Ensure(AppGroups.Ensure(new LimiterConfig { Enabled = true }));
    private static LimiterConfig Take(LimiterConfig to, LimiterConfig from, params string[] parts) => SharedRules.Use(to, Only(from, parts), SharedRules.Fingerprints(to));
    private static Dictionary<string, JsonElement> Only(LimiterConfig from, params string[] parts) => SharedRules.Read(from).Where(p => parts.Length == 0 || parts.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value);
    private static Rule App(string id, string? groupId) => new() { Id = id, Name = id, ExeNames = new() { id + ".exe" }, Group = groupId is null ? Group.Always : Group.Scheduled, GroupId = groupId };
    private static JsonElement Json(string text) => JsonSerializer.Deserialize<JsonElement>(text);

    internal static string Pack(string json)
    {
        using var to = new MemoryStream();
        using (var zip = new GZipStream(to, CompressionLevel.Optimal)) zip.Write(System.Text.Encoding.UTF8.GetBytes(json));
        return PhoneCrypto.Encode(to.ToArray());
    }

    [Fact]
    public void Everything_shared_is_the_same_afterwards_and_everything_else_is_kept()
    {
        var from = SiteRules.Set(Fresh(), "example.com", Group.Always) with
        {
            WebsitesOn = true, SafeSearchOn = false, ClosingNotice = 5,
            PcHours = PcHours.Starter with { On = true }, Homework = HomeworkTimes.Starter with { On = true },
            SpecialDays = new() { new() { Id = "a", Name = "Christmas", From = new(2026, 12, 20), To = new(2027, 1, 3) } },
            SiteLimits = new() { new() { Site = "youtube.com", Name = "YouTube", DailyLimitMinutes = 60 } },
            Rewards = new() { On = true, Sites = new() { "go4schools.com" }, GroupId = "games" },
            ParentEmail = "secret@example.com", HadPhone = true,
        };
        from = AppGroups.Save(from, from.Groups[0] with { DailyLimitMinutes = 90 }).Config;
        var to = Fresh() with { Rules = Fresh().Rules.Append(App("mygame", "games")).ToList(), ParentEmail = "own@example.com", DefaultGroup = Group.Always };
        var after = Take(to, from);
        Assert.Equal(SharedRules.Fingerprints(from), SharedRules.Fingerprints(after));
        Assert.Equal("games", after.Rules.Single(r => r.Id == "mygame").GroupId);
        Assert.Equal("own@example.com", after.ParentEmail);
        Assert.Equal(Group.Always, after.DefaultGroup);
        Assert.False(after.HadPhone);
        Assert.Equal(SharedRules.Fingerprints(after), SharedRules.Fingerprints(Take(after, from)));
    }

    [Fact]
    public void Every_setting_is_known_to_be_shared_or_to_stay()
    {
        var stays = new HashSet<string>
        {
            "Version", "Enabled", "DefaultGroup", "Learning", "CheckFirst", "UnlistedGroup", "SendUnknown", "SendUnknownFrom", "SendSoon", "SendLeaveOut", "SitesStarted", "AppsStarted", "UtilitiesStarted",
            "AiHelpersStarted", "ProgramsChecked", "DevelopersTold", "EnforcedUsers", "ExemptUserSids", "TimeZoneId", "ParentPin", "ParentLock", "PinOffSince", "HomeworkList", "HardenServices", "AutoUpdate",
            "BetaUpdates", "Language", "AutoSortApps", "UndoneSorts", "SiteHistoryOn", "SearchWordsOn", "SendSites", "BlocksOtherBrowsers", "SiteHistoryTold", "StopStartupApps", "StopAppsOpening", "StopsAppsOpening",
            "ParentEmail", "HadPhone", "AuthenticatorSecret", "MemorableWord", "AntivirusWithPassword", "PinReset", "ParentAccount", "EmailChangedAt", "WordChangedAt", "FirstPhoneRemovedAt",
        };
        var all = typeof(LimiterConfig).GetProperties().Select(p => p.Name).Where(n => n != "EqualityContract").ToHashSet();
        Assert.Empty(all.Where(n => !stays.Contains(n) && !SharedRules.Settings.Contains(n)));
        Assert.Empty(stays.Intersect(SharedRules.Settings));
        Assert.Empty(stays.Concat(SharedRules.Settings).Where(n => !all.Contains(n)));
    }

    [Fact]
    public void Nothing_private_is_in_what_is_sent()
    {
        var config = Fresh() with { Rules = Fresh().Rules.Append(App("privategame", "games")).ToList(), ParentEmail = "secret@example.com", EnforcedUsers = new() { "Sam" } };
        var text = JsonSerializer.Serialize(SharedRules.Read(config));
        foreach (var word in new[] { "privategame", "secret", "Sam" }) Assert.DoesNotContain(word, text);
    }

    [Fact]
    public void An_app_whose_group_is_gone_is_blocked_unless_the_group_was_always_allowed()
    {
        var (to, music) = AppGroups.Save(Fresh(), new AppGroup { Name = "Music", Schedule = AppGroups.StarterSchedule() });
        (to, var tools) = AppGroups.Save(to, new AppGroup { Name = "Tools", AlwaysAllowed = true });
        to = to with { Rules = to.Rules.Concat(new[] { App("song", music), App("tool", tools) }).ToList() };
        var after = Take(to, Fresh(), SharedRules.Groups);
        Assert.Equal((Group.Blocked, null), (after.Rules.Single(r => r.Id == "song").Group, after.Rules.Single(r => r.Id == "song").GroupId));
        Assert.Equal(Group.Always, after.Rules.Single(r => r.Id == "tool").Group);
    }

    [Fact]
    public void Groups_with_the_same_name_are_the_same_group_whatever_their_ids()
    {
        var from = Fresh() with { Groups = Fresh().Groups.Append(new AppGroup { Id = "music-2", Name = "Music" }).Append(new AppGroup { Id = "group", Name = "Музыка" }).ToList() };
        var to = Fresh() with { Groups = Fresh().Groups.Append(new AppGroup { Id = "group", Name = "music" }).ToList() };
        to = to with { Rules = to.Rules.Append(App("song", "group")).ToList() };
        Assert.Equal("music-2", Take(to, from, SharedRules.Groups).Rules.Single(r => r.Id == "song").GroupId);
        // Renamed on the other PC: still the same group.
        var renamed = Fresh() with { Groups = Fresh().Groups.Select(g => g.Id == "games" ? g with { Name = "Playing" } : g).ToList() };
        to = Fresh() with { Rules = Fresh().Rules.Append(App("play", "games")).ToList() };
        Assert.Equal("games", Take(to, renamed, SharedRules.Groups).Rules.Single(r => r.Id == "play").GroupId);
    }

    [Fact]
    public void Rules_for_a_group_this_PC_does_not_have_are_refused_without_it()
    {
        var (from, music) = AppGroups.Save(Fresh(), new AppGroup { Name = "Music" });
        from = SiteRules.Set(from, "example.com", Group.Scheduled, music) with { Rewards = new() { On = true, Sites = new() { "go4schools.com" }, GroupId = music } };
        Assert.Throws<ArgumentException>(() => Take(Fresh(), from, SharedRules.Websites));
        Assert.Throws<ArgumentException>(() => Take(Fresh(), from, SharedRules.RevisionRewards));
        var after = Take(Fresh(), from);
        Assert.Equal(music, SiteRules.Find(after, "example.com")!.GroupId);
        Assert.True(after.Rewards!.On);
    }

    [Fact]
    public void What_names_a_group_that_is_gone_is_sent_as_it_works()
    {
        var from = Fresh() with { SiteLists = new() { new(SiteListGroups.All[0].Id, Group.Scheduled, "gone") }, Rewards = new() { On = true, Sites = new() { "go4schools.com" }, GroupId = "gone" } };
        var after = Take(Fresh(), from);
        Assert.Equal(Group.Blocked, after.SiteLists.Single(l => l.Id == SiteListGroups.All[0].Id).Group);
        Assert.False(after.Rewards!.On);
        Assert.Equal(SharedRules.Fingerprints(from), SharedRules.Fingerprints(after));
    }

    [Fact]
    public void Time_used_today_goes_with_a_group_whose_id_changes()
    {
        AppGroup Group(string id, string name) => new() { Id = id, Name = name, DailyLimitMinutes = 60, Schedule = new() };
        var before = Fresh() with { Groups = new() { Group("a", "Music"), Group("b", "Games"), Group("c", "Gone") } };
        var after = Take(before, Fresh() with { Groups = new() { Group("b", "Music"), Group("z", "games") } }, SharedRules.Groups);
        var state = new LimiterState
        {
            Usage = new() { Day = "2026-12-30", Seconds = new() { ["a"] = 100, ["b"] = 3000, ["c"] = 7, [Rewards.UsageKey] = 5 } },
            OpenTime = new() { new() { Day = "2026-12-29", Seconds = new() { ["b"] = 40 } } },
            Overrides = new() { new() { Kind = OverrideKind.UnlockItem, RuleId = "group:b" }, new() { Kind = OverrideKind.FreeTime } },
        };
        var next = SharedRules.Carry(state, before, after);
        Assert.Equal(new() { ["b"] = 100, ["z"] = 3000, ["c"] = 7, [Rewards.UsageKey] = 5 }, next.Usage.Seconds);
        Assert.Equal(40, next.OpenTime[0].Seconds["z"]);
        Assert.Equal("group:z", next.Overrides[0].RuleId);
        Assert.Same(state, SharedRules.Carry(state, before, before));
        // Two groups that become one.
        before = Fresh() with { Groups = new() { Group("a", "Music"), Group("b", "music ") } };
        Assert.Equal(3100, SharedRules.Carry(state, before, before with { Groups = new() { Group("n", "Music") } }).Usage.Seconds["n"]);
    }

    /// <summary>A new field changes every fingerprint, and rules from an older PC would quietly give it its default.</summary>
    [Fact]
    public void Format_is_raised_when_a_shared_record_changes()
    {
        var seen = new SortedDictionary<string, string>(StringComparer.Ordinal);
        void Add(Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (type.IsGenericType) { foreach (var of in type.GetGenericArguments()) Add(of); return; }
            if (type.Assembly != typeof(SharedRules).Assembly || seen.ContainsKey(type.Name)) return;
            if (type.IsEnum) { seen[type.Name] = string.Join(" ", Enum.GetNames(type)); return; }
            var fields = type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
                .Where(p => p.GetCustomAttributes(typeof(System.Text.Json.Serialization.JsonIgnoreAttribute), true).Length == 0).ToList();
            seen[type.Name] = string.Join(" ", fields.Select(p => p.Name).Order(StringComparer.Ordinal));
            foreach (var field in fields) Add(field.PropertyType);
        }
        foreach (var type in new[] { typeof(AppGroup), typeof(SharedRules).GetNestedType("SitesPart", System.Reflection.BindingFlags.NonPublic)!, typeof(SiteLimit), typeof(RewardPlan), typeof(PcHours), typeof(HomeworkTimes), typeof(SpecialDay) }) Add(type);
        // If this fails: raise SharedRules.Format and FORMAT in phone/rules.js, show the new field there, then change this.
        var shape = $"{SharedRules.Format}\n" + string.Join("\n", seen.Select(s => $"{s.Key}: {s.Value}"));
        Assert.Equal("""
            1
            AppGroup: AllowInHomework AlwaysAllowed DailyLimitMinutes Id Name Schedule WeekendLimitMinutes
            Group: Always Scheduled Blocked
            HomeworkTimes: On Schedule
            PcHours: On Schedule
            RewardPlan: Automatic EarnMinutes GroupId MaxMinutesADay On RewardMinutes Sites
            ScheduleWindow: Days End Start
            SiteEntry: AllowInHomework AutoSorted Domains Group GroupId Id Name
            SiteLimit: DailyLimitMinutes Name Site WeekendLimitMinutes
            SiteListChoice: AllowInHomework Group GroupId Id
            SitesPart: BrowserGamesOff Edition Lists NoAiAnswers On OtherBrowsersBlocked SafeSearch Sites Unsorted
            SpecialDay: From Id Name To
            """.ReplaceLineEndings("\n"), shape);
    }

    [Fact]
    public void A_yes_from_before_a_newer_change_here_changes_nothing()
    {
        var to = Fresh();
        var saw = SharedRules.Fingerprints(to);
        to = to with { ClosingNotice = 20 };
        var from = Fresh() with { ClosingNotice = 5, WebsitesOn = true };
        Assert.Throws<ArgumentException>(() => SharedRules.Use(to, Only(from), saw));
        Assert.Throws<ArgumentException>(() => SharedRules.Use(to, Only(from), new Dictionary<string, string>()));
        Assert.True(SharedRules.Use(to, Only(from, SharedRules.Websites), saw).WebsitesOn); // That part is as the parent saw it.
    }

    [Theory]
    [InlineData("groups", "[]")]
    [InlineData("groups", "null")]
    [InlineData("groups", "[null]")]
    [InlineData("groups", """[{"id":"a","name":"A","schedule":null}]""")]
    [InlineData("groups", """[{"id":"a","name":"A","schedule":[{"days":[9],"start":"10:00:00","end":"11:00:00"}]}]""")]
    [InlineData("groups", """[{"id":"a","name":"A","schedule":[],"dailyLimitMinutes":-5}]""")]
    [InlineData("groups", """[{"id":"a","name":"A","schedule":[]},{"id":"a","name":"B","schedule":[]}]""")]
    [InlineData("groups", """[{"id":"a","name":"A","schedule":[],"somethingNew":true}]""")]
    [InlineData("websites", """{"on":true}""")]
    [InlineData("websites", """{"on":true,"unsorted":"Always","sites":[{"id":"x","name":"X","domains":[""],"group":"Always"}],"lists":[],"edition":1,"safeSearch":true}""")]
    [InlineData("websites", """{"on":true,"unsorted":"Always","sites":[],"lists":[{"id":"newlist","group":"Blocked"}],"edition":1,"safeSearch":true}""")]
    [InlineData("siteLimits", """[{"site":"a b","name":"A","dailyLimitMinutes":5}]""")]
    [InlineData("rewards", """{"on":true,"sites":[null],"groupId":"games"}""")]
    [InlineData("hours", """{"on":true,"schedule":[]}""")]
    [InlineData("homework", """{"on":true,"schedule":[]}""")]
    [InlineData("holidays", """[{"id":"a","name":"Long","from":"2026-01-01","to":"2028-01-01"}]""")]
    [InlineData("notice", "7")]
    [InlineData("notice", "\"x\"")]
    public void A_part_that_is_not_right_stops_everything(string part, string json)
    {
        var to = Fresh();
        var parts = Only(Fresh() with { ClosingNotice = 5 });
        parts[part] = Json(json);
        Assert.Throws<ArgumentException>(() => SharedRules.Use(to, parts, SharedRules.Fingerprints(to)));
    }

    [Fact]
    public void Rules_are_packed_by_the_phone()
    {
        Assert.Equal(5, SharedRules.Unpack(Pack("""{"format":1,"parts":{"notice":5}}"""))["notice"].GetInt32());
        foreach (var bad in new[] { "{}", "null", "x", """{"format":2,"parts":{"notice":5}}""", """{"format":1,"parts":{}}""", """{"format":1,"parts":{"pin":5}}""", """{"format":1,"parts":{"notice":5},"more":1}""", new string(' ', 2_000_000) })
            Assert.Throws<ArgumentException>(() => SharedRules.Unpack(Pack(bad)));
        Assert.Throws<ArgumentException>(() => SharedRules.Unpack("AAAA"));
        Assert.Throws<ArgumentException>(() => SharedRules.Unpack("%"));
    }

    [Fact]
    public void A_change_at_the_PC_is_noticed_once_and_a_new_version_is_not_one()
    {
        var config = Fresh();
        var sharing = SharedRules.Start("s", new(), config);
        Assert.Same(sharing, SharedRules.Look(sharing, config with { ParentEmail = "x" }, Now));
        config = config with { ClosingNotice = 5 };
        var changed = SharedRules.Look(sharing, config, Now);
        Assert.Equal(new[] { "notice" }, changed.Changed.Keys);
        Assert.Equal(Now, changed.ToTell);
        Assert.Same(changed, SharedRules.Look(changed, config, Now.AddHours(1)));
        var settled = SharedRules.Settle(changed, config, new[] { "notice" });
        Assert.Empty(settled.Changed);
        Assert.Null(settled.ToTell);
        // New websites came with an update.
        var older = settled with { SitesEdition = 0, Seen = new(settled.Seen) { ["websites"] = "other" } };
        Assert.Empty(SharedRules.Look(older, config, Now).Changed);
        // An update changed how they are written down.
        older = settled with { Format = 0, Seen = settled.Seen.ToDictionary(s => s.Key, _ => "other") };
        var settledAgain = SharedRules.Look(older, config, Now);
        Assert.Null(settledAgain.ToTell);
        Assert.Same(settledAgain, SharedRules.Look(settledAgain, config, Now));
    }

    [Fact]
    public void An_older_list_of_websites_gets_the_ones_this_version_knows()
    {
        var from = Fresh() with { SitesEdition = 1 };
        Assert.Equal(SiteCatalog.Edition, Take(Fresh(), from, SharedRules.Websites).SitesEdition);
    }
}
