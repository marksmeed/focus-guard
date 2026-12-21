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
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan TrayCheckInterval = TimeSpan.FromSeconds(10);

    private readonly LimiterRuntime _runtime;
    private readonly ILogger<BrowserPolicyService> _log;
    private readonly string _trayPath = Path.Combine(AppContext.BaseDirectory, "FocusGuard.Tray.exe");
    private DateTimeOffset _trayCheckedAt = DateTimeOffset.Now;
    private bool _childAtPc = true;
    private readonly Dictionary<int, TrayWatch> _trays = new();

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

        var sessions = SessionLauncher.ActiveSessions(m => _log.LogDebug("{Message}", m))
            .Select(id => (Id: id, Limited: _runtime.IsSessionLimited(id))).Where(s => s.Limited is not null).ToList();
        var childSessions = sessions.Where(s => s.Limited == true).ToList();
        // With nobody at the PC, keep what was there: whoever comes back next decides.
        if (sessions.Count > 0) _childAtPc = childSessions.Count > 0;

        var policy = _childAtPc ? _runtime.CurrentSitePolicy(now) : SitePolicy.None;
        ApplyOrCloseBrowsers(policy, childSessions.Select(s => s.Id).ToList(), now);
        WatchTray(childSessions.Select(s => s.Id).ToList(), now);

        if (now - _trayCheckedAt < TrayCheckInterval && now >= _trayCheckedAt) return;
        _trayCheckedAt = now;
        if (_runtime.Config.Enabled) KeepTrayRunning(childSessions.Select(s => s.Id));
    }

    private DateTimeOffset? _failingSince;
    private DateTimeOffset _notedAt = DateTimeOffset.MinValue;

    /// <summary>If the rules can't be put in place, a browser would show everything, so it can't stay open.</summary>
    private void ApplyOrCloseBrowsers(SitePolicy policy, List<int> childSessions, DateTimeOffset now)
    {
        try
        {
            Apply(policy);
            _failingSince = null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            if (_failingSince is null) _log.LogWarning(ex, "Could not write the website rules");
            _failingSince ??= now;
            if (policy.IsNone || now - _failingSince < GiveUpAfter) return;
            CloseBrowsers(childSessions, "Website rules couldn't be put in place, so the browser was closed", now);
        }
    }

    /// <summary>Restarts a tray that has stopped answering, and closes the browsers if that doesn't help.</summary>
    private void WatchTray(List<int> childSessions, DateTimeOffset now)
    {
        if (!File.Exists(_trayPath)) return;
        var config = _runtime.Config;
        var open = config.Enabled && config.WebsitesOn && childSessions.Count > 0
            ? BrowserProcesses(childSessions).Select(p => { using (p) return p.SessionId; }).ToHashSet() : new HashSet<int>();
        foreach (var gone in _trays.Keys.Except(childSessions).ToList()) _trays.Remove(gone);
        foreach (var session in childSessions)
        {
            if (!_trays.TryGetValue(session, out var watch)) _trays[session] = watch = new TrayWatch();
            switch (watch.Check(open.Contains(session), _runtime.TrayLastHeard(session), now))
            {
                case TrayAction.Restart:
                    _log.LogWarning("The tray in session {Session} stopped answering; restarting it", session);
                    foreach (var p in Process.GetProcessesByName("FocusGuard.Tray"))
                        using (p)
                            if (p.SessionId == session) Kill(p);
                    SessionLauncher.Start(_trayPath, session, m => _log.LogInformation("{Message}", m));
                    break;
                case TrayAction.CloseBrowsers:
                    CloseBrowsers(new List<int> { session }, "FocusGuard's icon by the clock was stopped, so the browser was closed", now);
                    break;
            }
        }
    }

    private static IEnumerable<Process> BrowserProcesses(List<int> sessions)
    {
        foreach (var (exe, _) in Browsers.Controlled)
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
                if (sessions.Contains(p.SessionId)) yield return p;
                else p.Dispose();
    }

    private void CloseBrowsers(List<int> sessions, string why, DateTimeOffset now)
    {
        var closed = false;
        foreach (var p in BrowserProcesses(sessions))
            using (p) closed |= Kill(p);
        if (!closed) return;
        _log.LogWarning("{Why}", why);
        if (now - _notedAt < TimeSpan.FromMinutes(10) && now >= _notedAt) return;
        _notedAt = now;
        _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Protected, "Website rules", why));
    }

    private static bool Kill(Process process)
    {
        try
        {
            process.Kill();
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false; // Already closed.
        }
    }

    private void Apply(SitePolicy policy)
    {
        var changed = false;
        foreach (var browser in Browsers.PolicyKeys)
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
        try
        {
            return WriteList(path, wanted);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            // The permissions aren't the usual ones: put them right and try again.
            RegistryAccess.Restore($@"{PoliciesRoot}\{browserKey[(PoliciesRoot.Length + 1)..].Split('\\')[0]}", browserKey, path);
            return WriteList(path, wanted);
        }
    }

    private static bool WriteList(string path, IReadOnlyList<string> wanted)
    {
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
