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
        public bool PasswordsFail;
        private int _next = 1010;

        public FakePc Add(string sid, string name, bool admin = true, string password = "old") { Users[sid] = new(name, password, admin, false, Now.AddDays(-100)); return this; }
        private void Do(string what) { Did.Add(what); if (what == FailAt) throw new AccountException("no: " + what); }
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
    public void Another_account_with_the_parents_name_isnt_taken_over()
    {
        var pc = new FakePc().Add(Sam, "Sam");
        pc.Users.Remove(On(pc).Sid);
        pc.Add("S-1-5-21-1-2-3-1050", "Parent", admin: false);
        Assert.Throws<AccountException>(() => ParentAccounts.SetPassword(pc, _config, Good, Now, Save));
        Assert.False(pc.Users["S-1-5-21-1-2-3-1050"].Admin);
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
