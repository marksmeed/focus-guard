namespace FocusGuard.Core;

/// <summary>A Windows account, by the id that stays the same when it is renamed.</summary>
public sealed record WindowsAccount(string Sid, string Name);

/// <summary>What FocusGuard needs to know about one account to look after it.</summary>
/// <param name="PasswordSetAt">When its password was last changed, by Windows' own clock.</param>
public sealed record AccountState(string Sid, string Name, bool Disabled, DateTimeOffset PasswordSetAt);

/// <summary>What is kept while a parent has an account of their own on the PC (<see cref="ParentAccounts"/>). Never the password.</summary>
public sealed record ParentAccount
{
    public string Sid { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>The accounts that were administrators before, and are put back when this is undone.</summary>
    public List<WindowsAccount> Children { get; init; } = new();
    public DateTimeOffset MadeAt { get; init; }
    /// <summary>When its password was last changed as far as FocusGuard knows, so a change made elsewhere is noticed.</summary>
    public DateTimeOffset PasswordSetAt { get; init; }
    /// <summary>Every administrator a parent knows about, so a new one is noticed.</summary>
    public List<string> Administrators { get; init; } = new();
    /// <summary>A parent without a phone has asked for a new password, and this is the wait before a code can set it.</summary>
    public WaitingPinReset? Reset { get; init; }
}

/// <summary>What the Parent panel shows about it. Only given with the PIN.</summary>
public sealed record ParentAccountInfo
{
    /// <summary>The parent's account, or null when there is none.</summary>
    public string? Name { get; init; }
    /// <summary>The accounts that became ordinary ones, or would.</summary>
    public List<string> Children { get; init; } = new();
    /// <summary>Accounts that stay administrators, apart from the parent's.</summary>
    public List<string> Others { get; init; } = new();
    /// <summary>Why it can't be set up here, in words, or null.</summary>
    public string? Cannot { get; init; }
    /// <summary>Someone signed in before the change still has their old rights until they sign out.</summary>
    public bool RestartNeeded { get; init; }
    /// <summary>The phones that can set a new password.</summary>
    public List<string> Phones { get; init; } = new();
    /// <summary>Why the email and memorable word can't set a new password, in words, or null.</summary>
    public string? NoEmailWay { get; init; }
    public DateTimeOffset? ResetAt { get; init; }
    public bool ResetReady { get; init; }
}

/// <summary>The few things done to Windows accounts, so the order they happen in can be tested without changing any.</summary>
public interface IWindowsAccounts
{
    /// <summary>The people in Windows' Administrators group on this PC whose accounts can be used, and those that belong to a work or school.</summary>
    List<WindowsAccount> Administrators();
    AccountState? Find(string sid);
    /// <summary>The account with this name, or null.</summary>
    string? SidOf(string name);
    /// <summary>Makes an ordinary account and gives its id.</summary>
    string Create(string name, string password);
    void Delete(string sid);
    void MakeAdministrator(string sid);
    /// <summary>Takes it out of Administrators and makes sure it is still an ordinary user.</summary>
    void MakeOrdinary(string sid);
    /// <summary>Whether Windows accepts this password for it. An empty one never counts.</summary>
    bool PasswordWorks(string sid, string password);
    /// <summary>Sets a new password without the old one, and lets the account be used if it was locked, turned off, past its date or kept to some hours.</summary>
    void SetPassword(string sid, string password);
}

/// <summary>Something about accounts that can't be done, in words for a parent.</summary>
public sealed class AccountException(string message) : Exception(message);

/// <summary>
/// Optional: gives the parent a Windows account of their own and makes the child's an ordinary one. The child keeps their
/// account, so games and files stay where they are. The parent's account is made and tried first, so there is never a
/// moment when the PC has no working administrator.
/// </summary>
public static class ParentAccounts
{
    public const int MinPassword = 8, MaxPassword = 64, MaxName = 20;
    /// <summary>How long a phone, email or memorable word has to have been there before it can set a new password.</summary>
    public static readonly TimeSpan Settled = TimeSpan.FromDays(7);
    private const string Forbidden = "\"/\\[]:;|=,+*?<>@";

    /// <summary>What's wrong with a name for the account, or null.</summary>
    public static string? NameProblem(string? name, string pcName)
    {
        var tidy = (name ?? "").Trim();
        if (tidy.Length == 0) return "Type a name for your account.";
        if (tidy.Length > MaxName) return $"Use at most {MaxName} characters for the name.";
        if (tidy.Any(c => Forbidden.Contains(c) || char.IsControl(c))) return "Use only letters, numbers and spaces in the name.";
        if (tidy.EndsWith('.') || tidy.All(c => c is '.' or ' ')) return "The name can't end with a full stop.";
        if (tidy.Equals(pcName, StringComparison.OrdinalIgnoreCase)) return "The name can't be the same as the PC's name.";
        return null;
    }

    /// <summary>What's wrong with a password, or null.</summary>
    /// <param name="isPin">Whether some text is the parent PIN, which a child is more likely to have seen.</param>
    public static string? PasswordProblem(string? password, string? name, Func<string, bool> isPin)
    {
        password ??= "";
        if (password.Length < MinPassword) return $"Use at least {MinPassword} characters for the password.";
        if (password.Length > MaxPassword) return $"Use at most {MaxPassword} characters for the password.";
        if (password.Any(char.IsControl)) return "Use only characters you can type at the sign-in screen.";
        if (password != password.Trim()) return "The password can't start or end with a space.";
        if (password.All(char.IsAsciiDigit)) return "Use letters as well as numbers, so it isn't a date or a phone number.";
        if (password.Distinct().Count() < 4 || password.ToLowerInvariant() is "password" or "password1" or "focusguard") return "That password is too easy to guess.";
        if (name?.Trim() is { Length: > 0 } n && password.Contains(n, StringComparison.OrdinalIgnoreCase) && password.Length - n.Length < 4) return "Don't use the account's name as the password.";
        return isPin(password) ? "Don't use the parent PIN as the password." : null;
    }

    /// <summary>Whether something was there before the account was made, or has been there long enough since.</summary>
    /// <param name="since">When it was added or last changed. Null when that was before this was kept.</param>
    public static bool IsSettled(ParentAccount account, DateTimeOffset? since, DateTimeOffset now) =>
        since is not { } at || at <= account.MadeAt || now - at >= Settled;

    /// <summary>For something changed while the PC couldn't check the time. Counts as new until it gets a real date.</summary>
    public static readonly DateTimeOffset NotKnown = new(9999, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>The date to keep for a phone, email or word that is added, changed or removed now.</summary>
    /// <param name="sure">The website has confirmed the time since FocusGuard started. Windows' clock alone may be wrong.</param>
    public static DateTimeOffset DateOf(ParentAccount? account, DateTimeOffset now, bool sure) =>
        !sure ? NotKnown : account is not null && now <= account.MadeAt ? account.MadeAt.AddSeconds(1) : now;

    /// <summary>Once the time is confirmed, gives a date to what was changed before that.</summary>
    public static LimiterConfig WithDates(LimiterConfig config, DateTimeOffset now)
    {
        if (config.EmailChangedAt != NotKnown && config.WordChangedAt != NotKnown && config.FirstPhoneRemovedAt != NotKnown) return config;
        DateTimeOffset? Date(DateTimeOffset? at) => at == NotKnown ? DateOf(config.ParentAccount, now, true) : at;
        return config with { EmailChangedAt = Date(config.EmailChangedAt), WordChangedAt = Date(config.WordChangedAt), FirstPhoneRemovedAt = Date(config.FirstPhoneRemovedAt) };
    }

    /// <summary>
    /// From when a phone can allow the account to be made, or null when it can now. The phone connected first can, and any
    /// other after a week, so the PIN isn't enough to connect a phone and allow it with that. For a week after the first one
    /// was removed at the PC, being next in line doesn't count either.
    /// </summary>
    /// <param name="phones">In the order they were connected.</param>
    /// <param name="removedAt">When the phone connected first was last removed at the PC, or null.</param>
    public static DateTimeOffset? MayAllowFrom(IReadOnlyList<PhoneSummary> phones, string phoneId, DateTimeOffset? removedAt, DateTimeOffset now)
    {
        if (phones.FirstOrDefault(p => p.Id == phoneId) is not { } me) return null;
        var first = me.Id == phones[0].Id;
        if (now - me.PairedAt >= Settled || (first && !IsRecent(removedAt, now))) return null;
        return (first && removedAt < me.PairedAt ? removedAt.Value : me.PairedAt) + Settled;
    }

    private static bool IsRecent(DateTimeOffset? at, DateTimeOffset now) => at is { } then && now - then < Settled;

    /// <summary>Why the account can't be made yet, because the phone that would have been asked was removed at the PC. Null when it can.</summary>
    public static string? WaitsAfterRemoval(LimiterConfig config, IReadOnlyList<PhoneSummary> phones, DateTimeOffset now)
    {
        if (config.FirstPhoneRemovedAt is not { } removed || !IsRecent(removed, now)) return null;
        var from = phones.Count == 0 ? removed + Settled : DateTimeOffset.MaxValue;
        foreach (var phone in phones)
        {
            if (MayAllowFrom(phones, phone.Id, removed, now) is not { } at) return null;
            if (at < from) from = at;
        }
        var when = from >= NotKnown ? "7 days after the PC is next online" : $"from {from.ToLocalTime().ToString("d MMMM HH:mm", System.Globalization.CultureInfo.InvariantCulture)}";
        return $"A phone was removed on this PC less than 7 days ago, and no other has been connected for that long. You can do this {when}.";
    }

    /// <summary>From when a phone can set a new password, or null when it can now.</summary>
    public static DateTimeOffset? PhoneWaitsUntil(ParentAccount account, PhoneSummary phone, DateTimeOffset now) =>
        IsSettled(account, phone.PairedAt, now) ? null : phone.PairedAt + Settled;

    /// <summary>Why the email and memorable word together can't set a new password, or null when they can.</summary>
    public static string? NoEmailWay(LimiterConfig config, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(config.ParentEmail)) return "No parent email is set.";
        if (config.MemorableWord is null) return "No memorable word is set.";
        if (config.ParentAccount is not { } account) return null;
        foreach (var (what, since) in new[] { ("parent email", config.EmailChangedAt), ("memorable word", config.WordChangedAt) })
            if (since == NotKnown) return $"The {what} was changed while the PC couldn't check the time. It can be used 7 days after the PC is next online.";
            else if (!IsSettled(account, since, now)) return $"The {what} was changed less than 7 days ago. It can be used from {(since!.Value + Settled).ToLocalTime().ToString("dddd HH:mm", System.Globalization.CultureInfo.InvariantCulture)}.";
        return null;
    }

    /// <summary>A parent has to have a way to set a new password before there is one to forget.</summary>
    public static bool HasWayBack(LimiterConfig config, int phones, DateTimeOffset now) => phones > 0 || NoEmailWay(config, now) is null;

    public const string NoWayBack = "First connect a phone, or set a parent email and a memorable word. Then you can always choose a new password if you forget this one.";
    public const string WorkPc = "This PC belongs to a work or school, which looks after its accounts.";

    /// <summary>The administrators FocusGuard limits, who would get an ordinary account, and the ones it doesn't.</summary>
    public static (List<WindowsAccount> Children, List<WindowsAccount> Others) Sort(LimiterConfig config, IEnumerable<WindowsAccount> administrators)
    {
        var children = new List<WindowsAccount>();
        var others = new List<WindowsAccount>();
        foreach (var a in administrators) (IsLimited(config, a) ? children : others).Add(a);
        return (children, others);
    }

    private static bool IsLimited(LimiterConfig config, WindowsAccount a) => config.ExemptUserSids is { } exempt ? !exempt.Contains(a.Sid)
        : config.EnforcedUsers.Count == 0 || config.EnforcedUsers.Contains(a.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>Windows' own Administrator account, which Windows won't let anyone make ordinary.</summary>
    public static bool IsBuiltIn(string sid) => sid.EndsWith("-500", StringComparison.Ordinal);
    public static bool IsWorkAccount(string sid) => sid.StartsWith("S-1-12-1-", StringComparison.Ordinal);

    /// <summary>Why this PC's accounts can't be separated, or null.</summary>
    public static string? Cannot(LimiterConfig config, IReadOnlyList<WindowsAccount> administrators)
    {
        if (administrators.Any(a => IsWorkAccount(a.Sid))) return WorkPc;
        var (children, _) = Sort(config, administrators);
        if (children.FirstOrDefault(c => IsBuiltIn(c.Sid)) is { } own) return $"{own.Name} is Windows' own administrator account, which can't be made an ordinary one.";
        return children.Count == 0 ? "The accounts FocusGuard limits are already ordinary ones, so there is nothing to change." : null;
    }

    /// <summary>
    /// Looks at a name before anything is changed. Gives the account when it is a parent's own administrator already, which
    /// is then used as it is with the password it has.
    /// </summary>
    public static WindowsAccount? Existing(IWindowsAccounts windows, LimiterConfig config, string name)
    {
        var administrators = windows.Administrators();
        if (config.ParentAccount is not null) throw new AccountException("This PC already has a separate parent account.");
        if (Cannot(config, administrators) is { } why) throw new AccountException(why);
        if (windows.SidOf(name.Trim()) is not { } sid) return null;
        return Sort(config, administrators).Others.FirstOrDefault(o => o.Sid == sid) ?? throw new AccountException($"There is already an account called {name.Trim()}. Choose another name.");
    }

    /// <summary>
    /// Makes the parent's account, tries its password, and only then makes the children's accounts ordinary. If anything
    /// goes wrong, everything is put back as it was. If Windows won't put a child back, the new account stays, because it may be
    /// the PC's only administrator. A name that is already a parent's own administrator account is used as
    /// it is, once its password is shown to work.
    /// </summary>
    /// <param name="save">Changes the settings. Called before the children's accounts change, so a power cut can't leave a parent who isn't known.</param>
    public static ParentAccount Separate(IWindowsAccounts windows, LimiterConfig config, string name, string password, DateTimeOffset now, Action<Func<LimiterConfig, LimiterConfig>> save)
    {
        name = name.Trim();
        var existing = Existing(windows, config, name);
        var (children, others) = Sort(config, windows.Administrators());
        var made = existing is null;
        var sid = existing?.Sid ?? windows.Create(name, password);
        var changed = new List<WindowsAccount>();
        var saved = false;
        try
        {
            if (made) windows.MakeAdministrator(sid);
            if (!windows.PasswordWorks(sid, password))
                throw new AccountException(made ? "Windows didn't accept the new account's password, so nothing was changed. Try a different password."
                    : $"{name} is already a parent's account on this PC, and that isn't its password. Type its password, or choose another name.");
            if (windows.Administrators().All(a => a.Sid != sid)) throw new AccountException("Windows didn't make the new account an administrator, so nothing was changed.");
            var account = new ParentAccount
            {
                Sid = sid, Name = name, Children = children, MadeAt = now, PasswordSetAt = windows.Find(sid)?.PasswordSetAt ?? now,
                Administrators = others.Select(o => o.Sid).Append(sid).Distinct().ToList(),
            };
            saved = true;
            save(c => c with
            {
                ParentAccount = account,
                // Everyone was limited until now. The children still are, by name for the parent's screens and by not being on the list.
                ExemptUserSids = (c.ExemptUserSids ?? new()).Append(sid).Distinct().ToList(),
                EnforcedUsers = c.EnforcedUsers.Count > 0 ? c.EnforcedUsers : children.Select(x => x.Name).ToList(),
            });
            foreach (var child in children)
            {
                changed.Add(child);
                windows.MakeOrdinary(child.Sid);
            }
            var still = windows.Administrators();
            if (children.FirstOrDefault(c => still.Any(a => a.Sid == c.Sid)) is { } left) throw new AccountException($"Windows kept {left.Name} as an administrator, so everything was put back.");
            return account;
        }
        catch (Exception)
        {
            foreach (var child in changed) Try(() => windows.MakeAdministrator(child.Sid));
            var back = new List<WindowsAccount>();
            if (changed.Count > 0) Try(() => back = windows.Administrators());
            if (changed.FirstOrDefault(c => back.All(a => a.Sid != c.Sid)) is { } stuck)
                throw new AccountException($"Windows changed {stuck.Name} but something went wrong, and it wouldn't change it back. Your account {name} is ready and works with the password you chose, so keep that safe. Restart the PC, then you can put {stuck.Name} back from Settings.");
            if (saved) save(c => c with { ParentAccount = null, ExemptUserSids = config.ExemptUserSids, EnforcedUsers = config.EnforcedUsers });
            if (made) Try(() => windows.Delete(sid));
            throw;
        }
    }

    private static void Try(Action act)
    {
        try { act(); }
        catch (Exception) { /* the rest is still put back */ }
    }

    /// <summary>
    /// Makes the children's accounts administrators again. The parent's account stays, because there may be files in it.
    /// Returns the ones that no longer exist.
    /// </summary>
    public static List<WindowsAccount> Undo(IWindowsAccounts windows, LimiterConfig config, Action<Func<LimiterConfig, LimiterConfig>> save)
    {
        if (config.ParentAccount is not { } account) throw new AccountException("This PC has no separate parent account.");
        var gone = new List<WindowsAccount>();
        foreach (var child in account.Children)
        {
            if (windows.Find(child.Sid) is null) gone.Add(child);
            else windows.MakeAdministrator(child.Sid);
        }
        save(c => c with { ParentAccount = null });
        return gone;
    }

    /// <summary>
    /// Gives the parent's account a new password, and puts right anything else that would keep them out: an account that was
    /// deleted, turned off, kept out at some hours or is no longer an administrator. Returns the account's name, which is a
    /// new one when somebody else has the old name.
    /// </summary>
    public static string SetPassword(IWindowsAccounts windows, LimiterConfig config, string password, DateTimeOffset now, Action<Func<LimiterConfig, LimiterConfig>> save)
    {
        if (config.ParentAccount is not { } account) throw new AccountException("This PC has no separate parent account.");
        if (windows.Find(account.Sid) is { } there)
        {
            windows.SetPassword(there.Sid, password);
            if (windows.Administrators().All(a => a.Sid != there.Sid)) windows.MakeAdministrator(there.Sid);
            Keep(there.Sid, account.Name);
            return there.Name;
        }
        // Another account with its name could be a child's, so that isn't taken over.
        var name = FreeName(windows, account.Name);
        var sid = windows.Create(name, password);
        try
        {
            windows.MakeAdministrator(sid);
            if (windows.Administrators().All(a => a.Sid != sid)) throw new AccountException("Windows didn't make the account an administrator. Restart the PC and try again.");
            Keep(sid, name);
        }
        catch (Exception)
        {
            Try(() => windows.Delete(sid)); // Or its name would be in the way next time.
            throw;
        }
        return name;

        void Keep(string sid, string name)
        {
            var setAt = windows.Find(sid)?.PasswordSetAt ?? now;
            save(c => c.ParentAccount is not { } a ? c : c with
            {
                ParentAccount = a with { Sid = sid, Name = name, PasswordSetAt = setAt, Reset = null, Administrators = a.Administrators.Where(s => s != a.Sid).Append(sid).ToList() },
                ExemptUserSids = (c.ExemptUserSids ?? new()).Where(s => s != a.Sid || s == sid).Append(sid).Distinct().ToList(),
            });
        }
    }

    /// <summary>The name, or with the first number after it that nobody has.</summary>
    private static string FreeName(IWindowsAccounts windows, string name)
    {
        for (var i = 1; i < 100; i++)
        {
            var end = i == 1 ? "" : $" {i}";
            var next = name[..Math.Min(name.Length, MaxName - end.Length)].TrimEnd() + end;
            if (windows.SidOf(next) is null) return next;
        }
        throw new AccountException($"The parent account is gone, and other accounts have the name {name}. Remove one in Windows first.");
    }

    /// <summary>Something a parent should hear about.</summary>
    /// <param name="Key">The same for the same thing, so it isn't told again every minute.</param>
    public sealed record News(string Key, string Words);

    /// <summary>Compares the accounts with how the parent left them, and gives what to remember from now on.</summary>
    public static (ParentAccount Account, List<News> News) Look(IWindowsAccounts windows, ParentAccount account)
    {
        var news = new List<News>();
        var administrators = windows.Administrators();
        if (administrators.Count == 0) return (account, news); // Windows always has one, so it didn't answer.
        var now = windows.Find(account.Sid);
        if (now is null) news.Add(new("gone", $"The parent account {account.Name} is no longer on this PC. You can make it again by choosing a new password for it on your phone."));
        else if (now.Disabled) news.Add(new("off", $"The parent account {account.Name} has been turned off. Choosing a new password for it on your phone turns it back on."));
        else if (administrators.All(a => a.Sid != account.Sid)) news.Add(new("lowered", $"The parent account {account.Name} is no longer an administrator. Choosing a new password for it on your phone puts that right."));
        if (now is not null && (now.PasswordSetAt - account.PasswordSetAt).Duration() > TimeSpan.FromSeconds(10))
        {
            news.Add(new("password", $"The password of the parent account {account.Name} was changed in Windows, not with FocusGuard. If that wasn't you, choose a new one on your phone."));
            account = account with { PasswordSetAt = now.PasswordSetAt };
        }
        foreach (var child in account.Children.Where(c => administrators.Any(a => a.Sid == c.Sid)))
            news.Add(new($"child {child.Sid}", $"{child.Name} is an administrator again, so that account can change FocusGuard and Windows' settings."));
        var known = account.Administrators.Concat(account.Children.Select(c => c.Sid)).ToHashSet();
        var added = administrators.Where(a => !known.Contains(a.Sid)).ToList();
        foreach (var a in added) news.Add(new($"new {a.Sid}", $"{a.Name} is now an administrator of this PC. If you didn't do that, check the accounts in Windows Settings."));
        if (added.Count > 0) account = account with { Administrators = account.Administrators.Concat(added.Select(a => a.Sid)).ToList() };
        return (account, news);
    }
}
