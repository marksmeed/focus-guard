using System.Runtime.Versioning;
using FocusGuard.Core;
using Microsoft.Win32;

namespace FocusGuard.Service;

/// <summary>
/// Locks a limited account's session outside the hours a parent has set, or once a parent has locked it by hand (see <see cref="PcLockTracker"/>). The session
/// is disconnected, which puts Windows' sign-in screen up and leaves every program running. Accounts that
/// aren't limited can sign in there as usual.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class PcHoursService : BackgroundService
{
    private static readonly string TrayPath = Path.Combine(AppContext.BaseDirectory, "FocusGuard.Tray.exe");
    private const int TriesBeforeSecondWay = 5;
    private const int TriesBeforeClosing = 15;
    private const int InsideTime = 4000;

    /// <summary>After a stuck-app warning, a reopen of the same app within this skips straight past the next warning (PD8).</summary>
    private static readonly long StuckWarnAgain = (long)TimeSpan.FromMinutes(30).TotalMilliseconds;

    private readonly LimiterRuntime _runtime;
    private readonly ILogger<PcHoursService> _log;
    private readonly PcLockTracker _tracker = new();
    private readonly LockTries _tries = new();
    private readonly Dictionary<int, long> _lockingInside = new();
    private readonly PcHoursWatch _watch = new();
    /// <summary>When each person last got a stuck-app warning, so a quick reopen doesn't warn again (PD8).</summary>
    private readonly Dictionary<string, long> _stuckWarnedAt = new();
    /// <summary>A stuck-app cover was up last scan, so when it clears we still clear the told set once.</summary>
    private bool _coveredStuckLast;

    public PcHoursService(LimiterRuntime runtime, ILogger<PcHoursService> log)
    {
        _runtime = runtime;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { Check(); }
            catch (Exception ex) { _log.LogError(ex, "Could not check the PC's hours"); }
        }
    }

    private void Check()
    {
        var now = TrustedClock.Now;
        var config = _runtime.Config;
        var tick = Environment.TickCount64;
        if (config.ParentLock is { Until: { } end } && end <= now)
        {
            _runtime.UpdateConfig(c => c.ParentLock?.Holds(now) == false ? c with { ParentLock = null } : c);
            _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Setting, "PC lock", $"Ended at {TimeZoneInfo.ConvertTime(end, TimeZoneInfo.Local):HH:mm}, the time a parent chose"));
            config = _runtime.Config;
        }
        var byParent = config.ParentLock is not null;
        var off = !byParent && (!config.Enabled || config.PcHours is not { On: true });
        var maint = _runtime.InMaintenance(now);
        var hoursActive = !byParent ? !off && !maint : !maint;
        // A blocked app that keeps refusing to close (an antivirus is stopping FocusGuard) covers that person's screen, even
        // when the hours themselves allow it now. Empty in maintenance and when blocking is off, so this never fires then.
        var anyStuck = !maint && _runtime.AnyStuck(tick);
        if (!hoursActive)
        {
            var firstOff = _watch.NotInForce(paused: maint);
            if (!anyStuck)
            {
                if (!firstOff && !_coveredStuckLast) return;
                _tracker.Clear();
                _tries.Clear();
                _stuckWarnedAt.Clear();
                _runtime.SetPcTime(new());
                _runtime.SetCannotLock(new());
                _coveredStuckLast = false;
                return;
            }
            // Hours are off but an app is stuck: carry on, treating the hours as allowing the PC, to cover just that person.
        }
        var start = hoursActive ? _watch.Start : PcHoursStart.Running;

        bool allowed;
        TimeSpan? endsIn;
        DateTimeOffset? opens;
        if (hoursActive)
        {
            var engine = _runtime.CreateEngine(now);
            allowed = engine.PcAllowed(now);
            var ends = engine.PcAllowedUntil(now, PcLockTracker.WarnTime);
            endsIn = ends is { } over ? over - now : null;
            opens = allowed && ends is null ? null : engine.PcOpensAt(ends ?? now);
        }
        else
        {
            allowed = true; // Hours off: only the stuck app governs.
            endsIn = null;
            opens = null;
        }
        var pinOff = _runtime.PinOff;
        var told = new Dictionary<int, PcTimeLeft>();
        // One person can have two sessions (at the PC and over Remote Desktop), so each account is looked at once.
        var people = new Dictionary<string, List<int>>();
        var stuckByWho = new Dictionary<string, LimiterRuntime.StuckSession>();
        foreach (var session in Sessions())
        {
            if (_runtime.IsSessionLimited(session.Id) != true) continue;
            var who = NativeMethods.GetSessionUserSid(session.Id) ?? NativeMethods.GetSessionUserName(session.Id) ?? "";
            if (!people.TryGetValue(who, out var mine)) people[who] = mine = new();
            if (!session.InUse) continue;
            mine.Add(session.Id);
            // Only a session on the screen is covered (CR5). Any one of the person's stuck apps names the cover.
            if (_runtime.StuckFor(session.Id, tick) is { } s && !stuckByWho.ContainsKey(who)) stuckByWho[who] = s;
        }
        if (start != PcHoursStart.Running) StartFrom(people, start, now, tick);
        _tracker.SignedIn(people.Keys);
        var covered = false;
        var coveredStuck = false;
        foreach (var (who, sessions) in people)
        {
            var reprieved = _runtime.StuckReprieved(who, tick);
            var stuckHere = stuckByWho.TryGetValue(who, out var stuck) && !reprieved;
            var effAllowed = allowed && !stuckHere;
            // Hours and a parent lock always win; the stuck app only adds a cover where the hours would otherwise allow it.
            var reason = !allowed ? (byParent ? PcLockReason.Parent : PcLockReason.Hours) : PcLockReason.Stuck;
            var stuckLocks = reason == PcLockReason.Stuck && !effAllowed;
            var warnedRecently = stuckLocks && _stuckWarnedAt.TryGetValue(who, out var w) && tick - w < StuckWarnAgain;
            // With two sessions, both have to be covered.
            var seen = sessions.Count > 0 ? sessions.Min(id => _runtime.CoverSeen(id) ?? long.MinValue) : long.MinValue;
            var state = _tracker.Check(who, sessions.Count > 0, effAllowed, endsIn, tick, seen == long.MinValue ? null : seen, atOnce: byParent || warnedRecently);
            if (stuckLocks && state.Step is PcLockStep.Warn or PcLockStep.Cover) _stuckWarnedAt[who] = tick;
            covered |= state is { Step: PcLockStep.Cover, Changed: true };
            var left = 0;
            foreach (var session in sessions)
            {
                if (state.Step == PcLockStep.Lock) left += Lock(session, state, opens, now, config, reason, stuck.App) ? 0 : 1;
                else if (effAllowed) _tries.Forget(session);
                if (state.Step is PcLockStep.Warn or PcLockStep.Cover && state.Left is { } time)
                {
                    // A stuck app covers the screen at the warning too, so the child sees which app to close.
                    var showCover = reason == PcLockReason.Stuck || state.Step == PcLockStep.Cover;
                    if (reason == PcLockReason.Stuck) coveredStuck = true;
                    told[session] = new PcTimeLeft(Math.Max(0, (int)Math.Ceiling(time.TotalSeconds)), showCover, opens, byParent, pinOff,
                        reason, reason == PcLockReason.Stuck ? stuck.App : null, reason == PcLockReason.Stuck ? stuck.RuleId : null);
                }
            }
            // Every screen is locked now. Say so at once: someone could be back before the next look, and would then find no cover.
            if (state.Step == PcLockStep.Lock && left == 0 && sessions.Count > 0)
                _tracker.Check(who, false, false, null, tick);
        }
        _runtime.SetPcTime(told);
        _runtime.SetCannotLock(_tries.AtLeast(TriesBeforeClosing, tick));
        if (covered) _runtime.UpdateState(s => s with { PcCovers = _tracker.CoverAges(tick).ToDictionary(p => p.Key, p => p.Value.Select(age => now - age).ToList()) });
        _coveredStuckLast = coveredStuck;
        if (hoursActive) _watch.InForce();
    }

    private void StartFrom(Dictionary<string, List<int>> people, PcHoursStart start, DateTimeOffset now, long tick)
    {
        foreach (var (who, covers) in _runtime.State.PcCovers) _tracker.RestoreCovers(who, covers.Select(c => now - c), tick);
        foreach (var (who, sessions) in people)
        {
            if (sessions.Count == 0) continue;
            if (start == PcHoursStart.Started) _tracker.AlreadyHere(who, tick);
            else _tracker.Check(who, true, true, null, tick); // So the hours seem to end now, which gives notice.
        }
    }

    /// <summary>Everyone signed in, and whether each one's screen is showing and unlocked.</summary>
    private List<(int Id, bool InUse)> Sessions()
    {
        var active = SessionLauncher.ActiveSessions(m => _log.LogWarning("{Message}", m));
        return SessionLauncher.AllSessions().Select(id => (id, active.Contains(id) && !NativeMethods.IsSessionLocked(id))).ToList();
    }

    /// <summary>Locks one session. True when its screen really is locked afterwards.</summary>
    private bool Lock(int session, PcLockState state, DateTimeOffset? opens, DateTimeOffset now, LimiterConfig config, PcLockReason reason, string? stuckApp)
    {
        var tick = Environment.TickCount64;
        // Locking from inside takes a moment, and disconnecting meanwhile would stop it.
        if (_lockingInside.TryGetValue(session, out var since) && tick - since < InsideTime) return false;
        var name = NativeMethods.GetSessionUserName(session) ?? "The account";
        var byParent = config.ParentLock is not null;
        var app = string.IsNullOrWhiteSpace(stuckApp) ? "a blocked app" : stuckApp;
        var tries = _tries.Add(session, tick);
        if (state.Changed && tries == 1)
        {
            var until = opens is { } o ? $" until {(o.Date == now.Date ? o.ToString("HH:mm") : o.ToString("ddd HH:mm"))}" : "";
            var why = reason switch
            {
                PcLockReason.Parent => "A parent has locked it",
                PcLockReason.Stuck => $"{app} wouldn't close, so the screen was covered",
                _ => $"Outside the account hours{until}",
            };
            _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Locked, $"{name}'s account", why));
            _log.LogInformation("Locking session {Session}: {Why}", session, reason);
        }
        if (state is { Changed: true, TooMany: true } && tries < TriesBeforeSecondWay)
            _runtime.Alert("pc-hours-tries", PcHours.Name, reason switch
            {
                PcLockReason.Parent => $"Someone keeps signing in to {name}'s account while it is locked. It is locked again each time.",
                PcLockReason.Stuck => $"Someone keeps signing back in to {name}'s account while {app} is stuck open. The screen is covered again each time.",
                _ => $"Someone keeps signing in to {name}'s account outside the hours you set. It is locked again each time.",
            }, TimeSpan.FromHours(1));
        if (tries == TriesBeforeClosing)
            _runtime.Alert("pc-hours-failed", PcHours.Name, reason == PcLockReason.Stuck
                ? $"Windows didn't let FocusGuard cover {name}'s screen while {app} is stuck open. FocusGuard keeps trying."
                : $"Windows didn't let FocusGuard lock {name}'s account{(config.Enabled ? ", so apps that aren't always allowed are closed instead" : "")}. FocusGuard keeps trying.", TimeSpan.FromHours(1));
        // Still on the screen after a few seconds, or back again each time (Windows can sign in by itself): lock it from
        // inside the session instead, which Windows doesn't undo.
        if (tries % TriesBeforeSecondWay == 0)
        {
            AllowLocking(session);
            _lockingInside[session] = tick;
            SessionLauncher.Start(TrayPath, session, m => _log.LogWarning("Locking from inside the session: {Message}", m), "--lock");
            return false;
        }
        var disconnected = NativeMethods.DisconnectSession(session);
        var locked = Sessions() is { Count: > 0 } all && all.All(s => s.Id != session || !s.InUse);
        if (!locked && tries is (1 or 2 or 3 or 11)) _log.LogWarning("Session {Session} is still on the screen after {Tries} tries to disconnect it. Windows said {Said}, locked: {Locked}", session, tries, disconnected ? "yes" : "no", NativeMethods.IsSessionLocked(session));
        return locked;
    }

    /// <summary>Takes out the Windows settings that turn off switching users and locking the screen, which would stop both ways.</summary>
    private void AllowLocking(int session)
    {
        const string policies = @"Software\Microsoft\Windows\CurrentVersion\Policies\System";
        var places = new List<(RegistryKey Root, string Path)> { (Registry.LocalMachine, policies) };
        if (NativeMethods.GetSessionUserSid(session) is { } sid) places.Add((Registry.Users, sid + "\\" + policies));
        foreach (var (root, path) in places)
        {
            try
            {
                using var key = root.OpenSubKey(path, writable: true);
                foreach (var name in new[] { "HideFastUserSwitching", "DisableLockWorkstation" })
                {
                    if (key?.GetValue(name) is null or 0) continue;
                    key.DeleteValue(name, throwOnMissingValue: false);
                    _runtime.Alert("pc-hours-setting|" + name, PcHours.Name, "A Windows setting that stops this PC from being locked was on. It was turned off.", TimeSpan.FromHours(1));
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                _log.LogWarning(ex, "Could not change the settings for locking");
            }
        }
    }
}
