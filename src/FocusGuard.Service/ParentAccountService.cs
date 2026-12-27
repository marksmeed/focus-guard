using System.Runtime.Versioning;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// While the parent has a Windows account of their own, tells their phones when something about the PC's administrators
/// changes, and when someone signs in to it. It changes nothing by itself.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ParentAccountService(LimiterRuntime runtime, ILogger<ParentAccountService> log) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(30);
    /// <summary>Something that stays wrong is told again after this long.</summary>
    private static readonly TimeSpan Again = TimeSpan.FromHours(24);

    /// <summary>Sign-ins to it that were already there, or have been told.</summary>
    private HashSet<(int, DateTime)>? _signIns;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try { Look(); }
                catch (Exception ex) { log.LogWarning(ex, "Could not check the parent account"); }
            }
        }
        catch (OperationCanceledException) { /* stopping */ }
    }

    private void Look()
    {
        if (TrustedClock.Confirmed && ParentAccounts.WithDates(runtime.Config, TrustedClock.Now) != runtime.Config) runtime.UpdateConfig(c => ParentAccounts.WithDates(c, TrustedClock.Now));
        ParentAccount account, after;
        List<ParentAccounts.News> news;
        lock (runtime.AccountsLock)
        {
            if (runtime.Config.ParentAccount is not { } there) { _signIns = null; return; }
            account = there;
            (after, news) = ParentAccounts.Look(new WindowsAccounts(), account);
        }
        // A change made with FocusGuard since is newer than this look, so that look doesn't count.
        var stale = false;
        if (after != account || news.Count > 0)
            runtime.UpdateConfig(c =>
            {
                stale = c.ParentAccount != account;
                return stale ? c : c with { ParentAccount = after };
            });
        if (!stale) foreach (var item in news) runtime.Alert($"parent-account {item.Key}", "Parent account", item.Words, item.Key == "password" ? TimeSpan.Zero : Again);

        var now = SessionLauncher.AllSessions().Where(id => NativeMethods.GetSessionUserSid(id) == account.Sid)
            .Select(id => (id, At: NativeMethods.GetSignInTime(id))).Where(s => s.At is not null).Select(s => (s.id, s.At!.Value)).ToHashSet();
        // After FocusGuard or the PC starts, one from the last few minutes is news too.
        var known = _signIns ?? now.Where(s => DateTimeOffset.Now - new DateTimeOffset(s.Value) > TimeSpan.FromMinutes(3)).ToHashSet();
        foreach (var _ in now.Except(known))
            runtime.Alert("parent-account signed-in", "Parent account", $"Someone signed in to Windows as {account.Name}. If that wasn't you, choose a new password for it on your phone.", TimeSpan.FromMinutes(1));
        _signIns = now;
    }
}
