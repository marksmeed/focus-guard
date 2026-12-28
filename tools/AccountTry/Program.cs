// Tries what FocusGuard does to Windows accounts (ParentAccounts and WindowsAccounts) on a real PC, with made-up accounts
// only. Nothing is installed, FocusGuard's own settings aren't read or changed, and the made-up accounts are removed.
// Run by try.ps1. AccountTry <file for the result> [cleanup]
using System.Security.Cryptography;
using FocusGuard.Core;
using FocusGuard.Service;

const string Child = "FgTryChild", Parent = "FgTryParent";
var file = args[0];
var bad = 0;
void Say(string line) { Console.WriteLine(line); File.AppendAllText(file, line + Environment.NewLine); }
void Check(string name, bool ok, string more = "") { if (!ok) bad++; Say($"{(ok ? "PASS " : "FAIL ")} {name}{(ok ? "" : ": " + more)}"); }
string NewPassword() => "Try " + Convert.ToHexString(RandomNumberGenerator.GetBytes(8)) + " kettle";
string List(IEnumerable<WindowsAccount> accounts) => string.Join(", ", accounts.Select(a => a.Name).Order());

var windows = new WindowsAccounts();
var names = new[] { Child, Parent, Parent + " 2" };
if (args.Length > 1)
{
    // Only by these names, which the first run made sure nobody had.
    foreach (var name in names) if (windows.SidOf(name) is { } left) { windows.Delete(left); Say($"Removed {name}"); }
    return names.Any(n => windows.SidOf(n) is not null) ? 1 : 0;
}
if (names.FirstOrDefault(n => windows.SidOf(n) is not null) is { } taken) { Say($"STOP  There is already an account called {taken}. Nothing was changed."); return 2; }

var before = windows.Administrators();
Say($"Administrators before: {List(before)}");
var only = new MadeHere(windows);
try
{
    string childPassword = NewPassword(), first = NewPassword(), second = NewPassword(), third = NewPassword();
    var child = only.Create(Child, childPassword);
    only.MakeAdministrator(child);
    Check("a made-up child is an administrator", windows.Administrators().Any(a => a.Sid == child));

    // Everyone who was an administrator already counts as a parent, so only the made-up child may change.
    var config = new LimiterConfig { ExemptUserSids = before.Select(a => a.Sid).ToList(), EnforcedUsers = new() { Child } };
    var (children, others) = ParentAccounts.Sort(config, windows.Administrators());
    if (children.Count != 1 || children[0].Sid != child || others.Count != before.Count) { Check("only the made-up child would change", false, List(children)); return 1; }
    Check("only the made-up child would change", true);
    void Save(Func<LimiterConfig, LimiterConfig> change) => config = change(config);

    var made = ParentAccounts.Separate(only, config, Parent, first, DateTimeOffset.Now, Save);
    bool Admin(string sid) => windows.Administrators().Any(a => a.Sid == sid);
    Check("the parent account is an administrator, and the child no longer is", Admin(made.Sid) && !Admin(child), List(windows.Administrators()));
    Check("both passwords work", windows.PasswordWorks(made.Sid, first) && windows.PasswordWorks(child, childPassword));
    Check("a wrong password doesn't", !windows.PasswordWorks(made.Sid, second));
    Check("nothing to tell the parent", ParentAccounts.Look(windows, config.ParentAccount!).News.Count == 0, string.Join(" | ", ParentAccounts.Look(windows, config.ParentAccount!).News.Select(n => n.Words)));

    ParentAccounts.SetPassword(only, config, second, DateTimeOffset.Now, Save);
    Check("a new password works, and the old one doesn't", windows.PasswordWorks(made.Sid, second) && !windows.PasswordWorks(made.Sid, first));
    only.MakeOrdinary(made.Sid);
    ParentAccounts.SetPassword(only, config, third, DateTimeOffset.Now, Save);
    Check("a new password makes it an administrator again", Admin(made.Sid) && windows.PasswordWorks(made.Sid, third));

    only.Delete(made.Sid);
    only.Create(Parent, first);
    var name = ParentAccounts.SetPassword(only, config, second, DateTimeOffset.Now, Save);
    var again = config.ParentAccount!.Sid;
    Check("a deleted one is made again beside another with its name", name == Parent + " 2" && Admin(again) && windows.PasswordWorks(again, second) && !Admin(windows.SidOf(Parent)!), name);

    only.MakeAdministrator(child);
    Check("the child as an administrator again would be told", ParentAccounts.Look(windows, config.ParentAccount!).News.Any(n => n.Key == $"child {child}"));
    only.MakeOrdinary(child);
    ParentAccounts.Undo(only, config, Save);
    Check("undoing it makes the child an administrator again", Admin(child) && config.ParentAccount is null);
}
catch (Exception ex) { Check("it ran to the end", false, ex.ToString()); }
finally
{
    foreach (var sid in only.Made.ToList())
    {
        try { only.Delete(sid); }
        catch (Exception ex) { Check("a made-up account is removed", false, ex.Message); }
    }
}
var after = windows.Administrators();
Check("the made-up accounts are gone", names.All(n => windows.SidOf(n) is null));
Check("the administrators are the same as before", after.Select(a => a.Sid).Order().SequenceEqual(before.Select(a => a.Sid).Order()), List(after));
Say(bad == 0 ? "All passed" : $"{bad} failed");
return bad == 0 ? 0 : 1;

/// <summary>Refuses to change any account that wasn't made in this run, whatever it is asked.</summary>
internal sealed class MadeHere(IWindowsAccounts windows) : IWindowsAccounts
{
    public List<string> Made { get; } = new();
    private string Own(string sid) => Made.Contains(sid) ? sid : throw new InvalidOperationException($"{sid} wasn't made here, so it is left alone.");
    public List<WindowsAccount> Administrators() => windows.Administrators();
    public AccountState? Find(string sid) => windows.Find(sid);
    public string? SidOf(string name) => windows.SidOf(name);
    public string Create(string name, string password) { var sid = windows.Create(name, password); Made.Add(sid); return sid; }
    public void Delete(string sid) { windows.Delete(Own(sid)); Made.Remove(sid); }
    public void MakeAdministrator(string sid) => windows.MakeAdministrator(Own(sid));
    public void MakeOrdinary(string sid) => windows.MakeOrdinary(Own(sid));
    public bool PasswordWorks(string sid, string password) => windows.PasswordWorks(Own(sid), password);
    public void SetPassword(string sid, string password) => windows.SetPassword(Own(sid), password);
}
