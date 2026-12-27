using FocusGuard.Core;

namespace FocusGuard.Core.Tests;

public class ParentAccountsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 20, 0, 0, TimeSpan.Zero);
    private const string Good = "blue kettle 42";
    private const string Sam = "S-1-5-21-1-2-3-1001", Mum = "S-1-5-21-1-2-3-1002";

    /// <summary>A PC's accounts, which notes the order things happen in.</summary>
    private sealed class FakePc : IWindowsAccounts
    {
        public sealed record User(string Name, string Password, bool Admin, bool Disabled, DateTimeOffset SetAt);
        public readonly Dictionary<string, User> Users = new();
        public readonly List<string> Did = new();
        public string? FailAt;
        public readonly HashSet<string> AlsoFail = new();
        public bool PasswordsFail;
        private int _next = 1010;

        public FakePc Add(string sid, string name, bool admin = true, string password = "old") { Users[sid] = new(name, password, admin, false, Now.AddDays(-100)); return this; }
        private void Do(string what) { Did.Add(what); if (what == FailAt || AlsoFail.Contains(what)) throw new AccountException("no: " + what); }
        public List<WindowsAccount> Administrators() => Users.Where(u => u.Value is { Admin: true, Disabled: false }).Select(u => new WindowsAccount(u.Key, u.Value.Name)).ToList();
        public AccountState? Find(string sid) => Users.TryGetValue(sid, out var u) ? new(sid, u.Name, u.Disabled, u.SetAt) : null;
        public string? SidOf(string name) => Users.FirstOrDefault(u => u.Value.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Key;
        public string Create(string name, string password) { Do($"create {name}"); var sid = $"S-1-5-21-1-2-3-{_next++}"; Users[sid] = new(name, password, false, false, Now); return sid; }
        public void Delete(string sid) { Do($"delete {Users[sid].Name}"); Users.Remove(sid); }
        public void MakeAdministrator(string sid) { Do($"raise {Users[sid].Name}"); Users[sid] = Users[sid] with { Admin = true }; }
        public void MakeOrdinary(string sid) { Do($"lower {Users[sid].Name}"); Users[sid] = Users[sid] with { Admin = false }; }
        public bool PasswordWorks(string sid, string password) { Do($"try {Users[sid].Name}"); return !PasswordsFail && Users[sid].Password == password; }
        public void SetPassword(string sid, string password) { Do($"password {Users[sid].Name}"); Users[sid] = Users[sid] with { Password = password, Disabled = false, SetAt = Now.AddHours(1) }; }
    }

    private LimiterConfig _config = new() { ExemptUserSids = new() { Mum }, EnforcedUsers = new() { "Sam" } };
    private void Save(Func<LimiterConfig, LimiterConfig> change) => _config = change(_config);
    private ParentAccount Separate(FakePc pc, string name = "Parent", string password = Good) => ParentAccounts.Separate(pc, _config, name, password, Now, Save);
    private ParentAccount On(FakePc pc) { Separate(pc); pc.Did.Clear(); return _config.ParentAccount!; }

    [Fact]
    public void The_parents_account_works_before_the_childs_changes()
    {
        var pc = new FakePc().Add(Sam, "Sam").Add(Mum, "Mum");
        var account = Separate(pc);
        Assert.Equal(new[] { "create Parent", "raise Parent", "try Parent", "lower Sam" }, pc.Did);
        Assert.False(pc.Users[Sam].Admin);
        Assert.True(pc.Users[Mum].Admin);
        Assert.Equal(new[] { Sam }, account.Children.Select(c => c.Sid));
        Assert.Equal(new[] { Mum, account.Sid }, _config.ExemptUserSids);
        Assert.Equal(account, _config.ParentAccount);
    }

    [Fact]
    public void When_everyone_was_limited_the_child_still_is()
    {
        _config = new LimiterConfig();
        var account = Separate(new FakePc().Add(Sam, "Sam"));
        Assert.Equal(new[] { account.Sid }, _config.ExemptUserSids);
        Assert.Equal(new[] { "Sam" }, _config.EnforcedUsers);
    }

    [Theory]
    [InlineData("create Parent")]
    [InlineData("raise Parent")]
    [InlineData("lower Sam")]
    [InlineData("lower Ben")]
    public void If_something_goes_wrong_everything_is_as_it_was(string failAt)
    {
        const string ben = "S-1-5-21-1-2-3-1003";
        var pc = new FakePc { FailAt = failAt }.Add(Sam, "Sam").Add(ben, "Ben").Add(Mum, "Mum");
        var before = _config;
        Assert.Throws<AccountException>(() => Separate(pc));
        Assert.Equal(new[] { Sam, ben, Mum }, pc.Administrators().Select(a => a.Sid));
        Assert.Equal(3, pc.Users.Count);
        Assert.Null(_config.ParentAccount);
        Assert.Equal(before.ExemptUserSids, _config.ExemptUserSids);
    }

    [Fact]
    public void A_password_that_doesnt_work_changes_nothing()
    {
        var pc = new FakePc { PasswordsFail = true }.Add(Sam, "Sam");
        Assert.Throws<AccountException>(() => Separate(pc));
        Assert.True(pc.Users[Sam].Admin);
        Assert.Single(pc.Users);
    }

    [Fact]
    public void A_name_already_used_is_only_taken_when_it_is_a_parents_administrator_with_that_password()
    {
        var pc = new FakePc().Add(Sam, "Sam").Add(Mum, "Mum", password: Good);
        Assert.Throws<AccountException>(() => Separate(pc, "Sam"));
        Assert.Throws<AccountException>(() => Separate(pc, "mum", "not it at all"));
        Assert.True(pc.Users[Sam].Admin);
        Assert.True(pc.Users.ContainsKey(Mum));
        Assert.Equal(Mum, Separate(pc, "mum").Sid);
        Assert.False(pc.Users[Sam].Admin);
        Assert.Equal(2, pc.Users.Count);
    }

    [Fact]
    public void Some_PCs_are_left_alone()
    {
        Assert.Contains("already ordinary", ParentAccounts.Cannot(_config, new[] { new WindowsAccount(Mum, "Mum") }));
        Assert.Equal(ParentAccounts.WorkPc, ParentAccounts.Cannot(_config, new[] { new WindowsAccount(Sam, "Sam"), new WindowsAccount("S-1-12-1-5", "sam@school") }));
        Assert.Contains("Windows' own", ParentAccounts.Cannot(_config, new[] { new WindowsAccount("S-1-5-21-1-2-3-500", "Administrator") }));
        Assert.Null(ParentAccounts.Cannot(_config, new[] { new WindowsAccount(Sam, "Sam") }));
        var pc = new FakePc().Add(Sam, "Sam");
        On(pc);
        Assert.Throws<AccountException>(() => Separate(pc, "Other"));
    }

    [Fact]
    public void Undoing_it_puts_the_child_back_and_keeps_the_parents_account()
    {
        const string ben = "S-1-5-21-1-2-3-1003";
        var pc = new FakePc().Add(Sam, "Sam").Add(ben, "Ben");
        var account = On(pc);
        pc.Users.Remove(ben);
        Assert.Equal(new[] { "Ben" }, ParentAccounts.Undo(pc, _config, Save).Select(a => a.Name));
        Assert.True(pc.Users[Sam].Admin);
        Assert.True(pc.Users[account.Sid].Admin);
        Assert.Null(_config.ParentAccount);
        Assert.Contains(account.Sid, _config.ExemptUserSids!);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("Parent", true)]
    [InlineData("Mum & Dad", true)]
    [InlineData("a/b", false)]
    [InlineData("HOME-PC", false)]
    [InlineData("Parent.", false)]
    [InlineData("A name that is much too long", false)]
    public void Names_Windows_takes(string name, bool ok) => Assert.Equal(ok, ParentAccounts.NameProblem(name, "Home-PC") is null);

    [Theory]
    [InlineData("short1", false)]
    [InlineData("1234567890", false)]
    [InlineData("aaaaaaaaaa", false)]
    [InlineData("Parent12", false)]
    [InlineData("the pin is", false)]
    [InlineData(" blue kettle", false)]
    [InlineData(Good, true)]
    public void Passwords(string password, bool ok) => Assert.Equal(ok, ParentAccounts.PasswordProblem(password, "Parent", p => p == "the pin is") is null);

    [Fact]
    public void A_phone_connected_afterwards_waits_a_week()
    {
        var account = new ParentAccount { MadeAt = Now };
        PhoneSummary Phone(DateTimeOffset at) => new("p", "Phone", at, true);
        Assert.Null(ParentAccounts.PhoneWaitsUntil(account, Phone(Now.AddMinutes(-1)), Now.AddMinutes(1)));
        Assert.Equal(Now.AddDays(8), ParentAccounts.PhoneWaitsUntil(account, Phone(Now.AddDays(1)), Now.AddDays(7)));
        Assert.Null(ParentAccounts.PhoneWaitsUntil(account, Phone(Now.AddDays(1)), Now.AddDays(8)));
    }

    [Fact]
    public void The_email_and_word_have_to_be_there_and_not_new()
    {
        var word = MemorableWord.Create("three odd words");
        Assert.NotNull(ParentAccounts.NoEmailWay(new LimiterConfig { MemorableWord = word }, Now));
        Assert.NotNull(ParentAccounts.NoEmailWay(new LimiterConfig { ParentEmail = "a@example.com" }, Now));
        var config = new LimiterConfig { ParentEmail = "a@example.com", MemorableWord = word, ParentAccount = new ParentAccount { MadeAt = Now }, WordChangedAt = Now.AddDays(-1) };
        Assert.Null(ParentAccounts.NoEmailWay(config, Now.AddHours(1)));
        Assert.Contains("memorable word", ParentAccounts.NoEmailWay(config with { WordChangedAt = Now.AddDays(1) }, Now.AddDays(2)));
        Assert.Contains("parent email", ParentAccounts.NoEmailWay(config with { EmailChangedAt = Now.AddDays(1) }, Now.AddDays(2)));
        Assert.Null(ParentAccounts.NoEmailWay(config with { EmailChangedAt = Now.AddDays(1) }, Now.AddDays(8)));
        Assert.True(ParentAccounts.HasWayBack(new LimiterConfig(), 1, Now));
        Assert.False(ParentAccounts.HasWayBack(new LimiterConfig(), 0, Now));
    }

    [Fact]
    public void A_new_password_also_lets_the_parent_back_in()
    {
        var pc = new FakePc().Add(Sam, "Sam");
        var account = On(pc);
        pc.Users[account.Sid] = pc.Users[account.Sid] with { Admin = false, Disabled = true };
        ParentAccounts.SetPassword(pc, _config, "another one 7", Now, Save);
        Assert.Equal(new[] { account.Sid }, pc.Administrators().Select(a => a.Sid));
        Assert.Equal("another one 7", pc.Users[account.Sid].Password);
        Assert.Empty(ParentAccounts.Look(pc, _config.ParentAccount!).News); // FocusGuard's own change isn't news.

        pc.Users.Remove(account.Sid);
        ParentAccounts.SetPassword(pc, _config, "and one more 8", Now, Save);
        Assert.Equal("Parent", pc.Users[_config.ParentAccount!.Sid].Name);
        Assert.Equal(new[] { Mum, _config.ParentAccount.Sid }, _config.ExemptUserSids);
        Assert.False(pc.Users[Sam].Admin);
    }

    [Fact]
    public void Another_account_with_the_parents_name_isnt_taken_over_or_in_the_way()
    {
        const string other = "S-1-5-21-1-2-3-1050";
        var pc = new FakePc().Add(Sam, "Sam");
        pc.Users.Remove(On(pc).Sid);
        pc.Add(other, "Parent", admin: false);
        Assert.Equal("Parent 2", ParentAccounts.SetPassword(pc, _config, Good, Now, Save));
        Assert.False(pc.Users[other].Admin);
        Assert.Equal("old", pc.Users[other].Password);
        Assert.Equal("Parent 2", _config.ParentAccount!.Name);
        Assert.Equal(new[] { _config.ParentAccount.Sid }, pc.Administrators().Select(a => a.Sid));
    }

    [Fact]
    public void Making_the_parents_account_again_can_be_retried_after_it_fails()
    {
        var pc = new FakePc().Add(Sam, "Sam");
        pc.Users.Remove(On(pc).Sid);
        pc.FailAt = "raise Parent";
        Assert.Throws<AccountException>(() => ParentAccounts.SetPassword(pc, _config, Good, Now, Save));
        Assert.Null(pc.SidOf("Parent"));
        pc.FailAt = null;
        Assert.Equal("Parent", ParentAccounts.SetPassword(pc, _config, Good, Now, Save));
        Assert.Equal(new[] { _config.ParentAccount!.Sid }, pc.Administrators().Select(a => a.Sid));
    }

    [Fact]
    public void The_parents_account_stays_when_a_child_cant_be_put_back()
    {
        const string ben = "S-1-5-21-1-2-3-1003";
        var pc = new FakePc { FailAt = "lower Ben" }.Add(Sam, "Sam").Add(ben, "Ben");
        pc.AlsoFail.Add("raise Sam");
        var error = Assert.Throws<AccountException>(() => Separate(pc));
        Assert.Contains("Sam", error.Message);
        var account = _config.ParentAccount!;
        Assert.True(pc.Users[account.Sid].Admin);
        Assert.Equal(Good, pc.Users[account.Sid].Password);
        pc.AlsoFail.Clear();
        ParentAccounts.Undo(pc, _config, Save); // As the message says.
        Assert.True(pc.Users[Sam].Admin);
    }

    [Fact]
    public void A_change_made_before_the_time_is_known_waits_a_week_from_when_it_is()
    {
        var account = new ParentAccount { MadeAt = Now };
        var config = new LimiterConfig
        {
            ParentEmail = "a@example.com", MemorableWord = MemorableWord.Create("three odd words"), ParentAccount = account,
            EmailChangedAt = ParentAccounts.DateOf(account, Now.AddYears(-1), sure: false), WordChangedAt = ParentAccounts.DateOf(account, Now.AddDays(30), sure: true),
        };
        var online = Now.AddDays(90);
        Assert.Contains("parent email", ParentAccounts.NoEmailWay(config, online));
        config = Ipc.Deserialize<LimiterConfig>(Ipc.Serialize(config))!;
        config = ParentAccounts.WithDates(config, online);
        Assert.Equal(online, config.EmailChangedAt);
        Assert.Equal(Now.AddDays(30), config.WordChangedAt);
        Assert.Contains("parent email", ParentAccounts.NoEmailWay(config, online.AddDays(6)));
        Assert.Null(ParentAccounts.NoEmailWay(config, online.AddDays(7)));
        Assert.Same(config, ParentAccounts.WithDates(config, online));
        // Never as if it had been there from the start.
        Assert.False(ParentAccounts.IsSettled(account, ParentAccounts.DateOf(account, Now.AddDays(-5), sure: true), Now.AddDays(1)));
    }

    [Fact]
    public void Making_it_needs_a_yes_for_that_name_and_password()
    {
        var approval = new AccountApproval();
        var id = approval.Ask("Mum", Good, Now);
        Assert.False(approval.Take(id, "Mum", Good, Now)); // Nobody said yes.
        Assert.Equal("Mum", approval.Current(Now)!.Name);
        Assert.False(approval.Allow("another", Now));
        Assert.True(approval.Allow(id, Now));
        Assert.Null(approval.Current(Now));
        Assert.False(approval.Take(id, "Mum", "something else 9", Now));
        Assert.False(approval.Take(id, "Dad", Good, Now));
        Assert.True(approval.Take(id, "Mum", Good, Now));
        Assert.False(approval.Take(id, "Mum", Good, Now));

        id = approval.Ask("Mum", Good, Now);
        Assert.True(approval.Refuse(Now));
        Assert.Equal(PinAnswer.Refused, approval.Look(id, Now));
        Assert.False(approval.Allow(id, Now));
        id = approval.Ask("Mum", Good, Now);
        Assert.False(approval.Allow(id, Now.AddMinutes(16)));
        Assert.True(approval.Allow(id, Now));
        Assert.False(approval.Take(id, "Mum", Good, Now.AddMinutes(16)));
    }

    [Fact]
    public void A_new_phone_cant_allow_it_while_an_older_one_can()
    {
        PhoneSummary Phone(string id, int days) => new(id, id, Now.AddDays(-days), true);
        var phones = new[] { Phone("first", 3), Phone("second", 1) };
        Assert.Null(ParentAccounts.MayAllowFrom(phones, "first", null, Now));
        Assert.Equal(Now.AddDays(6), ParentAccounts.MayAllowFrom(phones, "second", null, Now));
        Assert.Null(ParentAccounts.MayAllowFrom(phones, "second", null, Now.AddDays(6)));
    }

    [Fact]
    public void Removing_the_phones_isnt_a_way_to_make_it_without_a_yes()
    {
        var none = Array.Empty<PhoneSummary>();
        var config = new LimiterConfig { FirstPhoneRemovedAt = Now };
        Assert.Null(ParentAccounts.WaitsAfterRemoval(new LimiterConfig(), none, Now));
        Assert.Contains("7 days", ParentAccounts.WaitsAfterRemoval(config, none, Now.AddDays(6)));
        Assert.Null(ParentAccounts.WaitsAfterRemoval(config, none, Now.AddDays(7)));
        // While the PC doesn't know the time, and a week from when it does.
        config = config with { FirstPhoneRemovedAt = ParentAccounts.DateOf(null, Now, sure: false) };
        Assert.Contains("next online", ParentAccounts.WaitsAfterRemoval(config, none, Now));
        config = ParentAccounts.WithDates(config, Now);
        Assert.NotNull(ParentAccounts.WaitsAfterRemoval(config, none, Now.AddDays(6)));
        Assert.Null(ParentAccounts.WaitsAfterRemoval(config, none, Now.AddDays(7)));
    }

    [Theory]
    [InlineData(1)] // Connected after the first one was removed,
    [InlineData(-1)] // or just before it.
    public void A_phone_put_in_its_place_cant_allow_it_for_a_week(int hours)
    {
        var config = new LimiterConfig { FirstPhoneRemovedAt = Now };
        var phone = new PhoneSummary("new", "New", Now.AddHours(hours), true);
        var old = new PhoneSummary("old", "Old", Now.AddDays(-30), true);
        DateTimeOffset? From(DateTimeOffset at, params PhoneSummary[] phones) => ParentAccounts.MayAllowFrom(phones, "new", config.FirstPhoneRemovedAt, at);
        Assert.NotNull(From(Now.AddDays(6), phone));
        Assert.NotNull(ParentAccounts.WaitsAfterRemoval(config, new[] { phone }, Now.AddDays(6)));
        Assert.Null(From(Now.AddDays(7), phone));
        Assert.Null(ParentAccounts.WaitsAfterRemoval(config, new[] { phone }, Now.AddDays(7)));
        // Another parent's phone that was there all along still can.
        Assert.Null(ParentAccounts.WaitsAfterRemoval(config, new[] { old, phone }, Now.AddDays(1)));
        Assert.Null(ParentAccounts.MayAllowFrom(new[] { old, phone }, "old", config.FirstPhoneRemovedAt, Now.AddDays(1)));
        Assert.NotNull(From(Now.AddDays(1), old, phone));
    }

    [Fact]
    public void Changes_made_elsewhere_are_told()
    {
        var pc = new FakePc().Add(Sam, "Sam").Add(Mum, "Mum");
        var account = On(pc);
        List<string> Told() { var (after, news) = ParentAccounts.Look(pc, account); account = after; return news.Select(n => n.Key).ToList(); }
        Assert.Empty(Told());
        pc.MakeAdministrator(Sam);
        Assert.Equal(new[] { $"child {Sam}" }, Told());
        pc.MakeOrdinary(Sam);
        pc.Add("S-1-5-21-1-2-3-1060", "New");
        Assert.Equal(new[] { "new S-1-5-21-1-2-3-1060" }, Told());
        Assert.Empty(Told()); // Once is enough.
        pc.Users[account.Sid] = pc.Users[account.Sid] with { SetAt = Now.AddDays(1) };
        Assert.Equal(new[] { "password" }, Told());
        Assert.Empty(Told());
        pc.Users[account.Sid] = pc.Users[account.Sid] with { Disabled = true };
        Assert.Equal(new[] { "off" }, Told());
        pc.Users.Remove(account.Sid);
        Assert.Equal(new[] { "gone" }, Told());
    }

    [Fact]
    public void It_is_kept_with_the_settings_without_the_password()
    {
        Separate(new FakePc().Add(Sam, "Sam"));
        var text = Ipc.Serialize(_config);
        Assert.DoesNotContain(Good, text);
        var back = Ipc.Deserialize<LimiterConfig>(text)!.ParentAccount!;
        Assert.Equal(_config.ParentAccount!.Sid, back.Sid);
        Assert.Equal(_config.ParentAccount.Children, back.Children);
    }
}
