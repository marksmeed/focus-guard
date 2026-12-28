using System.Diagnostics;
using FocusGuard.Core;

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
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan TrayCheckInterval = TimeSpan.FromSeconds(10);

    private readonly LimiterRuntime _runtime;
    private readonly ILogger<BrowserPolicyService> _log;
    private readonly string _trayPath = Path.Combine(AppContext.BaseDirectory, "FocusGuard.Tray.exe");
    private DateTimeOffset _trayCheckedAt = TrustedClock.Now;
    private bool _childAtPc = true;
    private readonly Dictionary<int, TrayWatch> _trays = new();
    private readonly Dictionary<int, StartTrouble> _trayTrouble = new();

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
                Check(TrustedClock.Now);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Could not apply the website rules");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private void Check(DateTimeOffset now)
    {
        // During an update or removal, leave things as they are. The uninstallers take the policies out themselves.
        if (_runtime.InMaintenance(now)) return;

        var sessions = SessionLauncher.ActiveSessions(m => _log.LogDebug("{Message}", m))
            .Select(id => (Id: id, Limited: _runtime.IsSessionLimited(id))).Where(s => s.Limited is not null).ToList();
        var childSessions = sessions.Where(s => s.Limited == true).ToList();
        // With nobody at the PC, keep what was there: whoever comes back next decides.
        if (sessions.Count > 0) _childAtPc = childSessions.Count > 0;

        var policy = _childAtPc ? _runtime.CurrentSitePolicy(now) : SitePolicy.None;
        policy = CheckExtension(policy, childSessions.Select(s => s.Id).ToList());
        var firefox = _childAtPc && FirefoxRules.Ready && _runtime.Config is { Enabled: true, WebsitesOn: true };
        policy = policy with { Firefox = firefox };
        ApplyOrCloseBrowsers(policy, childSessions.Select(s => s.Id).ToList(), now);
        WatchTray(childSessions.Select(s => s.Id).ToList(), now);
        WatchFirefox(firefox ? childSessions.Select(s => s.Id).ToList() : new());

        if (now - _trayCheckedAt < TrayCheckInterval && now >= _trayCheckedAt) return;
        _trayCheckedAt = now;
        _runtime.DropOldSiteVisits(now);
        if (_runtime.Config.Enabled) KeepTrayRunning(childSessions.Select(s => s.Id));
    }

    private readonly FirefoxWatch _firefox = new();
    private readonly Dictionary<int, (DateTime? At, List<string>? Parts)> _firefoxStarts = new();

    /// <summary>Closes a Firefox that opens websites without asking, because the extension isn't there or was stopped.</summary>
    private void WatchFirefox(List<int> sessions)
    {
        var open = FirefoxProcesses(sessions);
        var tick = Environment.TickCount64;
        if (open.Count == 0)
        {
            _firefox.Look(Array.Empty<(int, DateTime?, long?)>(), tick);
            _firefoxStarts.Clear();
            return;
        }
        var parents = NativeMethods.ParentIds();
        var processes = open.Select(id =>
        {
            var started = NativeMethods.GetProcessStart(id);
            // Kept from when it was first seen: the way it was started doesn't change.
            if (!_firefoxStarts.TryGetValue(id, out var known) || known.At != started || known.Parts is null) _firefoxStarts[id] = known = (started, NativeMethods.CommandLineParts(id));
            return new FirefoxProcess(id, parents.TryGetValue(id, out var parent) ? parent : null, started, known.Parts, _runtime.Firefox.HasWindow(id), _runtime.Firefox.HeardAt(id));
        }).ToList();
        foreach (var gone in _firefoxStarts.Keys.Except(open).ToList()) _firefoxStarts.Remove(gone);
        foreach (var id in _firefox.Look(FirefoxWatch.BrowsersIn(processes), tick))
            try
            {
                using var process = Process.GetProcessById(id);
                if (Kill(process)) _runtime.Alert("browsers-closed", "Website rules", "Firefox was closed because FocusCollie's website rules weren't working in it. They start when it's opened again. If this keeps happening, update Firefox");
            }
            catch (ArgumentException) { } // Already closed.
    }

    /// <summary>Mozilla's own Firefox. Something else with that file name is a browser of its own, with a rule of its own.</summary>
    private static HashSet<int> FirefoxProcesses(List<int> sessions)
    {
        var found = new HashSet<int>();
        if (sessions.Count == 0) return found;
        foreach (var p in Process.GetProcessesByName("firefox"))
            using (p)
                if (sessions.Contains(p.SessionId) && NativeMethods.GetProcessPath(p.Id) is { } path && Signers.IsBy(ProgramFiles.Publisher(path), "Mozilla Corporation")) found.Add(p.Id);
        return found;
    }

    private readonly ExtensionCheck _extension = new();
    /// <summary>Browsers seen running, with the folder each was told to keep its profiles in.</summary>
    private readonly Dictionary<int, (DateTime? At, string[] Browsers, string? Folder)> _started = new();

    /// <summary>Sees which browsers have the extension against AI answers, and closes one started so that it leaves extensions out.</summary>
    private SitePolicy CheckExtension(SitePolicy policy, List<int> childSessions)
    {
        if (policy.NoAiExtension is not { } id)
        {
            _runtime.NoAiAnswersWaiting = false;
            _started.Clear();
            return policy;
        }
        var running = new HashSet<int>();
        foreach (var p in BrowserProcesses(childSessions))
            using (p)
            {
                running.Add(p.Id);
                var at = NativeMethods.GetProcessStart(p.Id);
                if (_started.TryGetValue(p.Id, out var seen) && seen.At == at) continue; // The way it was started doesn't change.
                if (NativeMethods.CommandLineParts(p.Id) is not { } parts) continue;
                var folder = NoAiAnswers.OwnProfiles(parts);
                _started[p.Id] = (at, folder is null ? Array.Empty<string>() : RulesReadBy(p), folder);
                if (NoAiAnswers.LeavesExtensionsOut(parts) && Kill(p))
                    _runtime.Alert("browsers-closed", "Website rules", "A browser was started without its extensions, so it was closed");
            }
        foreach (var gone in _started.Keys.Except(running).ToList()) _started.Remove(gone);
        var (installed, waiting) = _extension.Look(id, childSessions, _started.Values.SelectMany(s => s.Browsers.Select(b => (b, s.Folder!))).Distinct().ToList());
        _runtime.NoAiAnswersWaiting = waiting;
        return policy with { NoAiInstalled = installed };
    }

    /// <summary>Which rules a running browser may read. Google's build for testing has the same file name as Chrome, so its folder counts for both.</summary>
    private static string[] RulesReadBy(Process p) =>
        Browsers.Controlled.FirstOrDefault(b => string.Equals(b.ExeName, p.ProcessName + ".exe", StringComparison.OrdinalIgnoreCase)).PolicyKey is not { } key ? Array.Empty<string>()
        : key == @"Google\Chrome" ? new[] { key, @"Google\Chrome for Testing" } : new[] { key };

    private DateTimeOffset? _failingSince;

    /// <summary>If the rules can't be put in place, a browser would show everything, so it can't stay open.</summary>
    private void ApplyOrCloseBrowsers(SitePolicy policy, List<int> childSessions, DateTimeOffset now)
    {
        try
        {
            BrowserPolicies.Apply(policy, _log);
            if (policy.Firefox && BrowserPolicies.RemoveOtherLinks(childSessions.Select(NativeMethods.GetSessionUserSid).OfType<string>()))
                _runtime.Alert("firefox-link", "Website rules", "Something on this PC was set up to answer Firefox in FocusCollie's place. It was taken out");
            _failingSince = null;
            _runtime.WebsiteRulesFailing = false;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException or System.ComponentModel.Win32Exception)
        {
            if (_failingSince is null) _log.LogWarning(ex, "Could not write the website rules");
            _failingSince ??= now;
            _runtime.WebsiteRulesFailing = now - _failingSince >= GiveUpAfter;
            if (policy.IsNone || now - _failingSince < GiveUpAfter) return;
            CloseBrowsers(childSessions, "Website rules couldn't be put in place, so the browser was closed");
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
                    CloseBrowsers(new List<int> { session }, TrayStopped);
                    break;
            }
        }
    }

    private const string TrayStopped = "FocusCollie's icon by the clock was stopped, so the browser was closed";

    private static IEnumerable<Process> BrowserProcesses(List<int> sessions)
    {
        foreach (var (exe, _) in Browsers.Controlled)
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
                if (sessions.Contains(p.SessionId)) yield return p;
                else p.Dispose();
        if (!FirefoxRules.Ready) yield break;
        foreach (var id in FirefoxProcesses(sessions))
        {
            Process p;
            try { p = Process.GetProcessById(id); }
            catch (ArgumentException) { continue; } // Already closed.
            yield return p;
        }
    }

    private void CloseBrowsers(List<int> sessions, string why)
    {
        var closed = false;
        foreach (var p in BrowserProcesses(sessions))
            using (p) closed |= Kill(p);
        if (!closed) return;
        _runtime.Alert("browsers-closed", "Website rules", why);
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

    private void KeepTrayRunning(IEnumerable<int> childSessions)
    {
        if (!File.Exists(_trayPath)) return;
        var running = new HashSet<int>();
        foreach (var p in Process.GetProcessesByName("FocusGuard.Tray"))
            using (p)
                running.Add(p.SessionId);
        foreach (var session in childSessions)
        {
            if (!_trayTrouble.TryGetValue(session, out var trouble)) _trayTrouble[session] = trouble = new StartTrouble();
            if (trouble.Look(running.Contains(session), TimeSpan.FromMilliseconds(Environment.TickCount64)))
                _runtime.Alert("tray-start", "FocusCollie", $"FocusCollie's icon by the clock and its windows can't open. {_runtime.MayBlock} may be stopping them: check its rules for FocusCollie.", TimeSpan.FromHours(6));
            if (running.Contains(session)) continue;
            if (_trays.TryGetValue(session, out var watch)) watch.WasMissing(TrustedClock.Now);
            SessionLauncher.Start(_trayPath, session, m => _log.LogInformation("{Message}", m));
        }
    }
}
