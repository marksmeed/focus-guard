using System.IO.Pipes;
using System.Security.Principal;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>What a parent can do about a Windows account of their own (<see cref="ParentAccounts"/>), from the PC and from a phone.</summary>
public sealed partial class PipeServer
{
    /// <summary>One change to accounts at a time.</summary>
    private object _accounts => _runtime.AccountsLock;
    private readonly PinReset _accountCode = new();
    /// <summary>Wrong tries at the parent account's password. Windows limits those too, and three here never reach its limit.</summary>
    private readonly PinAttemptLimiter _accountTries = new(maxFailures: 3, lockout: TimeSpan.FromMinutes(15));

    private IWindowsAccounts WindowsPeople => new WindowsAccounts(_log);

    private ParentAccountInfo ParentAccountInfo(DateTimeOffset now)
    {
        var config = _runtime.Config;
        var phones = Phones?.Phones ?? new List<PhoneSummary>();
        try
        {
            if (config.ParentAccount is { } account)
            {
                return new ParentAccountInfo
                {
                    Name = WindowsPeople.Find(account.Sid)?.Name ?? account.Name, Children = account.Children.Select(c => c.Name).ToList(),
                    RestartNeeded = RestartNeeded(account), Phones = phones.Where(p => ParentAccounts.PhoneWaitsUntil(account, p, now) is null).Select(p => p.Name).ToList(),
                    NoEmailWay = ParentAccounts.NoEmailWay(config, now), ResetAt = account.Reset?.ReadyAt, ResetReady = account.Reset?.IsOver(now) == true,
                };
            }
            var administrators = WindowsPeople.Administrators();
            var (children, others) = ParentAccounts.Sort(config, administrators);
            return new ParentAccountInfo
            {
                Children = children.Select(c => c.Name).ToList(), Others = others.Select(o => o.Name).ToList(), Phones = phones.Select(p => p.Name).ToList(),
                Cannot = LocalPolicy.PcIsInDomain() ? ParentAccounts.WorkPc : ParentAccounts.Cannot(config, administrators)
                    ?? (ParentAccounts.HasWayBack(config, phones.Count, now) ? ParentAccounts.WaitsAfterRemoval(config, phones, now) : ParentAccounts.NoWayBack),
                NoEmailWay = ParentAccounts.NoEmailWay(config, now),
            };
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Could not look at the accounts on this PC");
            return new ParentAccountInfo { Name = config.ParentAccount?.Name, Cannot = ex is AccountException ? ex.Message : "Windows wouldn't say which accounts are on this PC. Restart the PC and try again." };
        }
    }

    /// <summary>What someone could do when they signed in lasts until they sign out.</summary>
    private static bool RestartNeeded(ParentAccount account) => SessionLauncher.AllSessions().Any(id =>
        NativeMethods.GetSessionUserSid(id) is { } sid && account.Children.Any(c => c.Sid == sid) && NativeMethods.GetSignInTime(id) is { } since && new DateTimeOffset(since) < account.MadeAt);

    /// <param name="elevated">Running as administrator right now, rather than only able to.</param>
    private static (string? Sid, bool Elevated) Caller(NamedPipeServerStream pipe)
    {
        string? sid = null;
        var elevated = false;
        pipe.RunAsClient(() =>
        {
            using var who = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
            sid = who.User?.Value;
            elevated = new WindowsPrincipal(who).IsInRole(WindowsBuiltInRole.Administrator);
        });
        return (sid, elevated);
    }

    private async Task<IpcResponse> MakeParentAccountAsync(NamedPipeServerStream pipe, IpcRequest request, CancellationToken ct)
    {
        if (CheckPin(request.Pin, TrustedClock.Now, allowWhenUnset: false) is { } pinError) return IpcResponse.Fail(pinError);
        if (ParentAccounts.NameProblem(request.AccountName, Environment.MachineName) is { } badName) return IpcResponse.Fail(badName);
        if (LocalPolicy.PcIsInDomain()) return IpcResponse.Fail(ParentAccounts.WorkPc);
        if (!ParentAccounts.HasWayBack(_runtime.Config, Phones?.Phones.Count ?? 0, TrustedClock.Now)) return IpcResponse.Fail(ParentAccounts.NoWayBack);
        // What is added later is told from what was there by this date, so it has to be right.
        if (!TrustedClock.Confirmed && !await ClockSync.AskServerAsync(ResetHttp, PinResetUrl, ct)) return IpcResponse.Fail("FocusCollie's website couldn't be reached. Check the PC is online and try again.");
        var now = TrustedClock.Now;
        var (name, password) = (request.AccountName!.Trim(), request.Password ?? "");
        lock (_accounts)
        {
            try
            {
                // Knowing the PIN mustn't be a way for an ordinary account to get an administrator's.
                var caller = Caller(pipe).Sid;
                if (WindowsPeople.Administrators().All(a => a.Sid != caller)) return IpcResponse.Fail("Sign in to Windows with an administrator's account to do this.");
                _runtime.UpdateConfig(c => ParentAccounts.WithDates(Accounts.MigrateToSids(c, Accounts.LocalProfiles(), _log), now));
                if (ParentAccounts.Existing(WindowsPeople, _runtime.Config, name) is { } existing)
                {
                    if (CheckAccountPassword(existing, password, now) is { } wrong) return IpcResponse.Fail(wrong);
                }
                else if (ParentAccounts.PasswordProblem(password, name, IsParentPin) is { } bad) return IpcResponse.Fail(bad);

                if (ParentAccounts.WaitsAfterRemoval(_runtime.Config, Phones?.Phones ?? new(), now) is { } wait) return IpcResponse.Fail(wait);
                if (Phones?.Phones.Count > 0 && !_runtime.AccountApproval.Take(request.Code, name, password, now))
                {
                    if (request.Code is not null) return IpcResponse.Fail("That took too long, so nothing has changed. Try again.");
                    var id = _runtime.AccountApproval.Ask(name, password, now);
                    _runtime.Alert("parent-account-ask", "Parent account", $"Someone at the PC wants to make a Windows account called {name} that can change everything on the PC. Open FocusCollie to allow it, or to stop it if it wasn't you.", TimeSpan.Zero);
                    Phones.CheckNow();
                    return new IpcResponse { Ok = true, AccountAskId = id, Status = _runtime.BuildStatus(now) };
                }
                var account = ParentAccounts.Separate(WindowsPeople, _runtime.Config, name, password, now, _runtime.UpdateConfig);
                var names = string.Join(" and ", account.Children.Select(c => c.Name));
                _log.LogWarning("Made the parent account {Sid}; {Count} other accounts are ordinary ones now", account.Sid, account.Children.Count);
                NoteSetting("Parent account", $"{account.Name} made, and {names} made an ordinary account,", $"A parent account called {account.Name} was made. {names} can no longer change Windows' settings", now, null);
                TellByEmail();
            }
            catch (Exception ex)
            {
                if (_runtime.Config.ParentAccount is { } kept && kept.MadeAt == now) // It had to stay.
                {
                    NoteSetting("Parent account", $"{kept.Name} made, but something went wrong", $"A parent account called {kept.Name} was made, but something went wrong. Look in Settings on the PC", now, null);
                    TellByEmail();
                }
                return AccountProblem(ex);
            }
        }
        return new IpcResponse { Ok = true, ParentAccount = ParentAccountInfo(now), Status = _runtime.BuildStatus(now) };
    }

    /// <summary>The app asks for the phone PIN first. The PC then sends the name and password again.</summary>
    private IpcResponse AllowParentAccount(IpcRequest request, DateTimeOffset now, PhoneSummary phone)
    {
        if (ParentAccounts.MayAllowFrom(Phones?.Phones ?? new(), phone.Id, _runtime.Config.FirstPhoneRemovedAt, now) is { } from)
            return IpcResponse.Fail($"This phone is too new to allow this. Use one that has been connected for longer, or this one {FromTime(from)}.");
        if (!_runtime.AccountApproval.Allow(request.Code, now)) return IpcResponse.Fail("That took too long, so nothing has changed. Try again on the PC.");
        _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Setting, "Parent account", $"Allowed from {phone.Name}"));
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    private IpcResponse RefuseParentAccount(DateTimeOffset now, PhoneSummary? phone)
    {
        if (_runtime.AccountApproval.Refuse(now) && phone is not null) NoteSetting("Parent account", "Turned down", "The new parent account was turned down", now, phone);
        return IpcResponse.Success(_runtime.BuildStatus(now));
    }

    /// <summary>What's wrong with a password typed for an account that is there already, or null.</summary>
    private string? CheckAccountPassword(WindowsAccount account, string? password, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(password)) return $"Type the password of the Windows account {account.Name}.";
        var (ok, until) = _accountTries.Check(() => WindowsPeople.PasswordWorks(account.Sid, password), now);
        if (ok) return null;
        _runtime.Alert("parent-account-try", "Parent account", $"Someone at the PC typed a wrong password for {account.Name}.", TimeSpan.Zero);
        return until is { } next ? $"Too many wrong tries. Try again after {TimeText(next)}." : $"That isn't the password of {account.Name}.";
    }

    /// <summary>Whoever chose the password, the parent should hear of it, even without a phone.</summary>
    private void TellByEmail()
    {
        if (_runtime.Config.ParentEmail is { Length: > 0 } email) _ = Task.Run(() => EmailUntilSentAsync(email, "account-set", () => true));
    }

    private bool IsParentPin(string text) => PinHasher.Verify(text, _runtime.Config.ParentPin);

    private IpcResponse AccountProblem(Exception ex)
    {
        _log.LogError(ex, "Could not change the accounts on this PC");
        return IpcResponse.Fail(ex is AccountException ? ex.Message : "Windows couldn't do that. Restart the PC and try again.");
    }

    private IpcResponse UndoParentAccount(NamedPipeServerStream pipe, IpcRequest request)
    {
        var now = TrustedClock.Now;
        if (CheckPin(request.Pin, now, allowWhenUnset: false) is { } pinError) return IpcResponse.Fail(pinError);
        lock (_accounts)
        {
            if (_runtime.Config.ParentAccount is not { } account) return IpcResponse.Fail("This PC has no separate parent account.");
            try
            {
                // The PIN alone mustn't make a child an administrator again. Setup runs as one already.
                if (!Caller(pipe).Elevated && CheckAccountPassword(new WindowsAccount(account.Sid, account.Name), request.Password, now) is { } wrong) return IpcResponse.Fail(wrong);
                var gone = ParentAccounts.Undo(WindowsPeople, _runtime.Config, _runtime.UpdateConfig);
                lock (_accountCode) _accountCode.Forget();
                var names = string.Join(" and ", account.Children.Except(gone).Select(c => c.Name));
                _log.LogWarning("The accounts are as they were before the parent account was made");
                NoteSetting("Parent account", $"{names} made an administrator again", $"{names} is an administrator of the PC again", now, null);
            }
            catch (Exception ex) { return AccountProblem(ex); }
        }
        return new IpcResponse { Ok = true, ParentAccount = ParentAccountInfo(now), Status = _runtime.BuildStatus(now) };
    }

    /// <summary>
    /// From a phone that was connected before the account was made, or has been for a week. At the PC it takes the PIN, the
    /// memorable word and an emailed code, a day after asking.
    /// </summary>
    private IpcResponse SetParentPassword(IpcRequest request, DateTimeOffset now, PhoneSummary? phone)
    {
        lock (_accounts)
        {
            if (_runtime.Config.ParentAccount is not { } account) return IpcResponse.Fail("This PC has no separate parent account.");
            if (ParentAccounts.PasswordProblem(request.Password, account.Name, IsParentPin) is { } bad) return IpcResponse.Fail(bad); // Before the code is used up.
            if (phone is not null)
            {
                // A week can only be counted with the right time.
                if (phone.PairedAt > account.MadeAt && !TrustedClock.Confirmed) return IpcResponse.Fail("The PC couldn't check the time. Try again in a minute.");
                if (ParentAccounts.PhoneWaitsUntil(account, phone, now) is { } from)
                    return IpcResponse.Fail($"This phone was connected less than 7 days ago. It can set the password {FromTime(from)}.");
            }
            else
            {
                if (account.Reset?.IsOver(now) != true) return IpcResponse.Fail("Ask for a new password first.");
                if (ParentAccounts.NoEmailWay(_runtime.Config, now) is { } why) return IpcResponse.Fail(why);
                if (CheckWord(request.Word, now) is { } wrongWord) return IpcResponse.Fail(wrongWord);
                string? wrong;
                lock (_accountCode) wrong = _accountCode.Verify(request.Code, now);
                if (wrong is not null) return IpcResponse.Fail(wrong);
            }
            string name;
            try { name = ParentAccounts.SetPassword(WindowsPeople, _runtime.Config, request.Password!, now, _runtime.UpdateConfig); }
            catch (Exception ex) { return AccountProblem(ex); }
            lock (_accountCode) _accountCode.Forget();
            _accountTries.RecordResult(true, now);
            _log.LogWarning("The parent account has a new password");
            NoteSetting("Parent account", name == account.Name ? $"New password for {name} set" : $"{account.Name} was gone, so {name} was made with a new password",
                name == account.Name ? $"The parent account {name} has a new password" : $"The parent account {account.Name} was gone, so a new one called {name} was made", now, phone);
            TellByEmail();
        }
        return new IpcResponse { Ok = true, ParentAccount = phone is null ? ParentAccountInfo(now) : null, Status = _runtime.BuildStatus(now) };
    }

    /// <summary>What's wrong with the memorable word, or null. Every wrong one is told to the phones, as there can only be a few a day.</summary>
    private string? CheckWord(string? word, DateTimeOffset now)
    {
        if (_runtime.Config.MemorableWord is not { } stored) return "No memorable word has been set on this PC.";
        if (string.IsNullOrWhiteSpace(word)) return "Type your memorable word."; // Not a guess.
        var locked = _runtime.WordAttempts.IsLockedOut(now, out _);
        var (ok, until) = _runtime.WordAttempts.Check(() => MemorableWord.IsRight(word, stored), now);
        if (ok) return null;
        if (!locked) _runtime.Alert("wrong-word", "Parent account", $"Someone at the PC typed a wrong memorable word.{(until is { } at ? $" It can't be used until {TimeText(at)}." : "")}", TimeSpan.Zero);
        return until is { } next ? $"Too many wrong tries. Try again after {TimeText(next)}." : "That isn't the memorable word.";
    }

    /// <summary>For a parent without a phone. The first time starts the wait; once that is over, it emails a code.</summary>
    private async Task<IpcResponse> StartParentPasswordAsync(IpcRequest request, CancellationToken ct)
    {
        if (CheckPin(request.Pin, TrustedClock.Now, allowWhenUnset: false) is { } pinError) return IpcResponse.Fail(pinError);
        if (_runtime.Config.ParentAccount is not { } account) return IpcResponse.Fail("This PC has no separate parent account.");
        if (CheckWord(request.Word, TrustedClock.Now) is { } wrongWord) return IpcResponse.Fail(wrongWord);
        // Windows' clock can be changed, so the wait starts and ends by the website's.
        if (!await ClockSync.AskServerAsync(ResetHttp, PinResetUrl, ct)) return IpcResponse.Fail("FocusCollie's website couldn't be reached. Check the PC is online and try again.");
        var now = TrustedClock.Now;
        _runtime.UpdateConfig(c => ParentAccounts.WithDates(c, now));
        if (ParentAccounts.NoEmailWay(_runtime.Config, now) is { } why) return IpcResponse.Fail(why);
        var email = _runtime.Config.ParentEmail!;
        var reset = account.Reset is { } r && now <= r.Until ? r : null;
        if (reset is null)
        {
            if (!await EmailNoticeAsync(email, "account", ct)) return IpcResponse.Fail("The email couldn't be sent. Check the PC is online and try again.");
            _runtime.UpdateConfig(c => c.ParentAccount is { } a ? c with { ParentAccount = a with { Reset = new WaitingPinReset(now + WaitingPinReset.Wait) } } : c);
            TellAboutParentPassword(account, FromTime(now + WaitingPinReset.Wait));
        }
        else if (reset.IsOver(now))
        {
            string? code;
            lock (_accountCode) code = _accountCode.Issue(now, out _);
            if (code is null) return IpcResponse.Fail("A code was sent a moment ago. Check your email, or try again in a couple of minutes.");
            if (!await EmailNoticeAsync(email, "account-code", ct, code))
            {
                lock (_accountCode) _accountCode.Cancel();
                return IpcResponse.Fail("The code couldn't be sent. Check the PC is online and try again.");
            }
            return new IpcResponse { Ok = true, CodeSent = true, ParentAccount = ParentAccountInfo(now) };
        }
        return new IpcResponse { Ok = true, ParentAccount = ParentAccountInfo(now) };
    }

    private void TellAboutParentPassword(ParentAccount account, string from) => _runtime.Alert("parent-password", "Parent account",
        $"Someone at the PC asked for a new password for the Windows account {account.Name}, with your PIN and memorable word. They can set it with an emailed code {from}. If that wasn't you, open FocusCollie and stop it.", TimeSpan.Zero);

    /// <summary>Tells the phones again halfway through the wait and when it is over, in case the first alert was missed.</summary>
    public void RemindAboutParentPassword(DateTimeOffset now)
    {
        if (_runtime.Config.ParentAccount is not { Reset: { } waiting } account) return;
        void Change(WaitingPinReset? to) => _runtime.UpdateConfig(c => c.ParentAccount is { } a && a.Reset == waiting ? c with { ParentAccount = a with { Reset = to } } : c);
        if (now > waiting.Until) { Change(null); return; }
        var due = waiting.Due(now);
        if (due <= waiting.Told) return;
        Change(waiting with { Told = due });
        TellAboutParentPassword(account, due == 2 ? "now" : FromTime(waiting.ReadyAt));
    }

    private IpcResponse CancelParentPassword(DateTimeOffset now, PhoneSummary? phone)
    {
        lock (_accountCode) _accountCode.Forget();
        if (_runtime.Config.ParentAccount is { Reset: not null })
        {
            _runtime.UpdateConfig(c => c.ParentAccount is { } a ? c with { ParentAccount = a with { Reset = null } } : c);
            NoteSetting("Parent account", "New password stopped", "The new password for the parent account was stopped", now, phone);
        }
        return new IpcResponse { Ok = true, ParentAccount = phone is null ? ParentAccountInfo(now) : null, Status = _runtime.BuildStatus(now) };
    }
}
