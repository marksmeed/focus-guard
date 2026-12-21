using System.Diagnostics;
using FocusGuard.Core;
using Microsoft.Win32;

namespace FocusGuard.Service;

/// <summary>
/// Keeps Chrome, Edge and Brave's website policies matching the rules. Every second it works out what should be
/// blocked, compares that with the registry, and puts right any difference, so an administrator who deletes the
/// policies only gets a second or two. Also brings the tray back if the child closes it, because the tray is what
/// closes pages that are already open.
/// </summary>
/// <remarks>
/// The policies are per PC, not per user: machine policies win over user ones, so a user-level copy could be
/// overridden. They are removed while someone the rules don't cover is using the PC.
/// </remarks>
public sealed class BrowserPolicyService : BackgroundService
{
    private const string PoliciesRoot = @"SOFTWARE\Policies";
    private const string BlockKey = "URLBlocklist";
    private const string AllowKey = "URLAllowlist";
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan TrayCheckInterval = TimeSpan.FromSeconds(10);

    private readonly LimiterRuntime _runtime;
    private readonly ILogger<BrowserPolicyService> _log;
    private readonly string _trayPath = Path.Combine(AppContext.BaseDirectory, "FocusGuard.Tray.exe");
    private DateTimeOffset _trayCheckedAt = DateTimeOffset.Now;
    private bool _childAtPc = true;

    public BrowserPolicyService(LimiterRuntime runtime, ILogger<BrowserPolicyService> log)
    {
        _runtime = runtime;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                Check(DateTimeOffset.Now);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Could not apply the website rules");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private void Check(DateTimeOffset now)
    {
        // During an update or removal, leave things as they are; stopping (below) takes the policies out.
        if (_runtime.InMaintenance(now)) return;

        var enforced = _runtime.Config.EnforcedUsers;
        var sessions = SessionLauncher.ActiveSessions(m => _log.LogDebug("{Message}", m))
            .Select(id => (Id: id, User: NativeMethods.GetSessionUserName(id))).Where(s => s.User is not null).ToList();
        var childSessions = sessions.Where(s => enforced.Count == 0 || enforced.Contains(s.User!, StringComparer.OrdinalIgnoreCase)).ToList();
        // With nobody at the PC, keep what was there: whoever comes back next decides.
        if (sessions.Count > 0) _childAtPc = childSessions.Count > 0;

        Apply(_childAtPc ? _runtime.CurrentSitePolicy(now) : SitePolicy.None);

        if (now - _trayCheckedAt < TrayCheckInterval && now >= _trayCheckedAt) return;
        _trayCheckedAt = now;
        if (_runtime.Config.Enabled) KeepTrayRunning(childSessions.Select(s => s.Id));
    }

    private void Apply(SitePolicy policy)
    {
        var changed = false;
        foreach (var (_, browser) in Browsers.Controlled)
        {
            changed |= SetList($@"{PoliciesRoot}\{browser}", BlockKey, policy.Blocklist);
            changed |= SetList($@"{PoliciesRoot}\{browser}", AllowKey, policy.Allowlist);
        }
        if (!changed) return;
        _log.LogInformation("Website rules updated: {Blocked} blocked, {Allowed} allowed", policy.Blocklist.Count, policy.Allowlist.Count);
        if (!NativeMethods.AnnouncePolicyChange()) _log.LogWarning("Windows did not announce the policy change; browsers may take 15 minutes to notice");
    }

    /// <summary>Makes a list policy (values named 1, 2, 3...) match exactly. Returns true if it had to change anything.</summary>
    private static bool SetList(string browserKey, string name, IReadOnlyList<string> wanted)
    {
        var path = $@"{browserKey}\{name}";
        using (var existing = Registry.LocalMachine.OpenSubKey(path))
        {
            if (existing is null && wanted.Count == 0) return false;
            if (existing is not null && wanted.Count > 0 && existing.ValueCount == wanted.Count &&
                wanted.Select((w, i) => (w, i)).All(x => existing.GetValue((x.i + 1).ToString()) as string == x.w)) return false;
        }
        if (wanted.Count == 0)
        {
            Registry.LocalMachine.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
            return true;
        }
        using var key = Registry.LocalMachine.CreateSubKey(path);
        for (var i = 0; i < wanted.Count; i++) key.SetValue((i + 1).ToString(), wanted[i], RegistryValueKind.String);
        var names = Enumerable.Range(1, wanted.Count).Select(i => i.ToString()).ToHashSet();
        foreach (var extra in key.GetValueNames().Where(n => !names.Contains(n)).ToList()) key.DeleteValue(extra, throwOnMissingValue: false);
        return true;
    }

    private void KeepTrayRunning(IEnumerable<int> childSessions)
    {
        if (!File.Exists(_trayPath)) return;
        var running = new HashSet<int>();
        foreach (var p in Process.GetProcessesByName("FocusGuard.Tray"))
            using (p)
                running.Add(p.SessionId);
        foreach (var session in childSessions.Where(s => !running.Contains(s)))
            SessionLauncher.Start(_trayPath, session, m => _log.LogInformation("{Message}", m));
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        // Stopping in maintenance means FocusGuard is being removed or updated (then the new version puts them back).
        // Any other stop leaves the rules in place, so stopping the service is no way round them.
        if (!_runtime.InMaintenance(DateTimeOffset.Now)) return;
        try { Apply(SitePolicy.None); }
        catch (Exception ex) { _log.LogWarning(ex, "Could not take the website rules out of the browsers"); }
    }
}
