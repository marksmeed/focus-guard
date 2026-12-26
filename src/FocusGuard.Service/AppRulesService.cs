using System.Runtime.Versioning;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Keeps Windows' own app rules in step with what FocusGuard has closed: an app that was closed because its rule doesn't
/// allow it now is refused by Windows until the rule allows it again. Closing apps goes on exactly as before; this is a
/// second layer, for when something stops FocusGuard closing an app. Off unless a parent turns it on.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class AppRulesService : BackgroundService
{
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(60);
    /// <summary>How long after the list was written a start of a listed app still proves nothing: Windows needs a moment.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(20);
    private const int MostPutBacksAnHour = 3;

    private readonly LimiterRuntime _runtime;
    private readonly RefusedApps _apps;
    private readonly ILogger<AppRulesService> _log;
    private readonly string _saved = Path.Combine(Store.DefaultDirectory, "app-rules.json");

    private string? _written;            // What Windows was last given. Null: nothing of ours is there.
    private bool _knowWritten;           // False until Windows has been asked once what is there.
    private long _savedVersion = -1;
    private long _lastCheck = long.MinValue / 2, _lastOthersLook = long.MinValue / 2, _lastSids = long.MinValue / 2;
    private bool _others;
    private List<string> _sids = new();
    private readonly List<long> _putBacks = new();
    private long _troubleUntil;
    private volatile bool _notObeyed;
    private int _startedAnyway;
    private readonly object _gate = new();
    private Dictionary<string, DateTime> _inForce = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _inForceFor = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _told = new(StringComparer.OrdinalIgnoreCase);

    public AppRulesService(LimiterRuntime runtime, RefusedApps apps, ILogger<AppRulesService> log)
    {
        _runtime = runtime;
        _apps = apps;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { if (File.Exists(_saved)) _apps.Load(File.ReadAllText(_saved)); }
        catch (Exception ex) { _log.LogWarning(ex, "Could not read the saved list of apps not to start"); }
        using var watch = AppRulesWindows.WatchRefusals(Refused, ex => _log.LogDebug(ex, "Could not read Windows' record of refused programs"));
        using var timer = new PeriodicTimer(Step);
        var failures = 0;
        do
        {
            try
            {
                Look();
                failures = 0;
            }
            catch (Exception ex)
            {
                // Closing apps doesn't depend on this, so wait and try again, longer each time.
                _log.LogWarning(ex, "App rules: a look failed");
                _runtime.AppRulesNote = AppRulesWords.Trouble;
                _knowWritten = false;
                var wait = TimeSpan.FromSeconds(Math.Min(900, 30 * Math.Pow(2, failures++)));
                try { await Task.Delay(wait, stoppingToken); }
                catch (OperationCanceledException) { return; }
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>
    /// Called when FocusGuard closes, or tries to close, an app because its rule doesn't allow it now. If Windows was
    /// already told not to start it for this account and it started all the same, Windows isn't following the rules here.
    /// </summary>
    public void Closed(string path, string ruleId, string name, string? accountSid, DateTime? startedUtc)
    {
        if (!_runtime.Config.StopAppsOpening) return;
        lock (_gate)
        {
            if (startedUtc is { } started && accountSid is not null && _inForceFor.Contains(accountSid) &&
                _inForce.TryGetValue(path, out var since) && started > since + Settle && ++_startedAnyway >= 2)
                _notObeyed = true;
        }
        _apps.Refuse(path, ruleId, name);
    }

    private void Look()
    {
        var now = TrustedClock.Now;
        var ticks = Environment.TickCount64;
        var config = _runtime.Config;
        if (!config.Enabled || !config.StopAppsOpening || _runtime.InMaintenance(now))
        {
            // Off, or FocusGuard is being updated or removed: nothing of ours stays behind in Windows.
            // The list itself is kept through an update, so it is back in force when the update is done.
            if (!config.Enabled || !config.StopAppsOpening) _apps.Clear();
            Save();
            TakeAway();
            if (!config.StopAppsOpening) { _notObeyed = false; _startedAnyway = 0; }
            _runtime.AppRulesNote = "";
            return;
        }

        if (_apps.Count > 0)
        {
            var engine = _runtime.CreateEngine(now);
            _apps.Review(id => config.Rules.FirstOrDefault(r => r.Id == id) is { Kind: RuleKind.App } rule && !engine.Evaluate(rule, now).Allowed);
        }
        Save();

        if (_notObeyed)
        {
            if (TakeAway())
                _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Setting, AppRulesWords.Title, AppRulesWords.NotObeyed));
            _runtime.AppRulesNote = AppRulesWords.NotObeyed;
            return;
        }
        if (ticks < _troubleUntil) { _runtime.AppRulesNote = AppRulesWords.Trouble; return; }

        if (ticks - _lastSids > 60_000)
        {
            _lastSids = ticks;
            var limited = Accounts.Limited(Accounts.LocalProfiles(), config).Select(p => p.Sid);
            var signedIn = SessionLauncher.AllSessions().Where(id => _runtime.IsSessionLimited(id) == true).Select(NativeMethods.GetSessionUserSid).OfType<string>();
            _sids = limited.Concat(signedIn).Where(AppRules.IsPersonSid).Distinct().ToList();
        }
        var wanted = AppRules.Build(_apps.All.Select(a => a.Path), _sids, Never, out var problem);
        if (problem is not null) _log.LogWarning("App rules: the list wasn't built: {Problem}", problem);

        if (!_knowWritten)
        {
            _written = AppRulesWindows.Read();
            _knowWritten = true;
        }
        var change = !string.Equals(wanted, _written, StringComparison.Ordinal);
        // Someone else's rules can arrive at any time, so look before every change and now and then.
        if ((change && wanted is not null && ticks - _lastOthersLook > 5_000) || ticks - _lastOthersLook > CheckEvery.TotalMilliseconds)
        {
            _lastOthersLook = ticks;
            var others = AppRulesWindows.HasOthersRules();
            if (others && !_others)
                _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Setting, AppRulesWords.Title, AppRulesWords.Others));
            _others = others;
        }
        if (_others)
        {
            TakeAway();
            _runtime.AppRulesNote = AppRulesWords.Others;
            return;
        }

        if (change) Give(wanted);
        else if (_written is not null && ticks - _lastCheck > CheckEvery.TotalMilliseconds) CheckStillThere(now, ticks);
        _runtime.AppRulesNote = AppRulesWords.Working(_apps.All.Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    private static bool Never(string path) =>
        AppRules.NeverRefuse(path, ProgramFiles.Folders) || ProgramFiles.IsSecuritySoftware(path) || ProgramFiles.IsAnyOwnSetup(path);

    private void Give(string? wanted)
    {
        if (wanted is null) { TakeAway(); return; }
        if (!AppRulesWindows.StartIdentityService()) throw new InvalidOperationException("Windows' Application Identity service didn't start");
        AppRulesWindows.Write(wanted);
        var there = AppRulesWindows.Read();
        if (!string.Equals(there, wanted, StringComparison.Ordinal))
        {
            // Windows holds something other than what was asked for: nothing of ours stays.
            AppRulesWindows.Remove();
            _written = null;
            NoteInForce(null);
            throw new InvalidOperationException("Windows didn't keep the list as it was written");
        }
        _written = wanted;
        _lastCheck = Environment.TickCount64;
        NoteInForce(wanted);
    }

    /// <summary>Remembers since when each file has been on the list, to tell whether Windows follows it (see <see cref="Closed"/>).</summary>
    private void NoteInForce(string? rules)
    {
        var paths = _apps.All.Select(a => a.Path).ToList();
        lock (_gate)
        {
            var next = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            if (rules is not null)
                foreach (var path in paths)
                    if (rules.Contains(System.Security.SecurityElement.Escape(path)!, StringComparison.Ordinal) || rules.Contains(path, StringComparison.Ordinal))
                        next[path] = _inForce.TryGetValue(path, out var since) ? since : DateTime.UtcNow;
            _inForce = next;
            _inForceFor = rules is null ? new() : _sids.Where(s => rules.Contains(s, StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
        }
    }

    /// <summary>Takes FocusGuard's list out of Windows. True if one was there.</summary>
    private bool TakeAway()
    {
        if (_knowWritten && _written is null) return false;
        var was = AppRulesWindows.Remove();
        _written = null;
        _knowWritten = true;
        NoteInForce(null);
        return was;
    }

    /// <summary>About once a minute: is the list still as it was written, and is Windows still applying rules?</summary>
    private void CheckStillThere(DateTimeOffset now, long ticks)
    {
        _lastCheck = ticks;
        var there = AppRulesWindows.Read();
        var runs = AppRulesWindows.IdentityServiceRuns();
        if (string.Equals(there, _written, StringComparison.Ordinal) && runs) return;
        _runtime.Alert("app-rules", AppRulesWords.Title, runs ? AppRulesWords.Changed : AppRulesWords.ServiceStopped, TimeSpan.FromHours(24));
        _putBacks.RemoveAll(t => ticks - t > 3_600_000);
        if (_putBacks.Count >= MostPutBacksAnHour)
        {
            // Not a fight: closing apps goes on working, and the list is tried again later.
            _troubleUntil = ticks + 3_600_000;
            TakeAway();
            return;
        }
        _putBacks.Add(ticks);
        if (!runs) AppRulesWindows.StartIdentityService();
        _written = there; // The next look sees the difference and writes the list again.
    }

    private void Save()
    {
        var version = _apps.Version;
        if (version == _savedVersion) return;
        try
        {
            if (_apps.Count == 0) File.Delete(_saved); else File.WriteAllText(_saved, _apps.ToJson());
            _savedVersion = version;
        }
        catch (Exception ex) { _log.LogDebug(ex, "Could not save the list of apps not to start"); }
    }

    /// <summary>Windows refused to start a program. If it is one of ours, the child gets FocusGuard's usual message.</summary>
    private void Refused(string path, string? accountSid)
    {
        if (_apps.Find(path) is not { } app) return;
        var ticks = Environment.TickCount64;
        lock (_told)
        {
            if (_told.TryGetValue(path, out var last) && ticks - last < 20_000) return;
            _told[path] = ticks;
        }
        var now = TrustedClock.Now;
        var config = _runtime.Config;
        var rule = config.Rules.FirstOrDefault(r => r.Id == app.RuleId);
        var decision = rule is null ? null : _runtime.CreateEngine(now).Evaluate(rule, now);
        if (decision is null || decision.Allowed) return; // Allowed a moment ago: the list is on its way out.
        // Someone who signed in a moment ago didn't open it themselves: it starts with the PC.
        var quiet = SessionLauncher.AllSessions().Any(id => NativeMethods.GetSessionUserSid(id) == accountSid &&
            NativeMethods.GetSignInTime(id) is { } at && DateTime.UtcNow - at.ToUniversalTime() < TimeSpan.FromMinutes(2));
        _runtime.RecordBlock(new BlockEvent(now, app.Name, decision.Reason, decision.NextAllowedAt, app.RuleId) { Quiet = quiet });
        _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Blocked, app.Name, $"{decision.Reason}. Windows didn't let it open"));
    }
}
