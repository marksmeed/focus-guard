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

    private readonly LimiterRuntime _runtime;
    private readonly ILogger<PcHoursService> _log;
    private readonly PcLockTracker _tracker = new();
    private readonly LockTries _tries = new();
    private readonly Dictionary<int, long> _lockingInside = new();
    private readonly PcHoursWatch _watch = new();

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
        if (off || _runtime.InMaintenance(now))
        {
            if (!_watch.NotInForce(paused: !off)) return;
            _tracker.Clear();
            _tries.Clear();
            _runtime.SetPcTime(new());
            _runtime.SetCannotLock(new());
            return;
        }
        var start = _watch.Start;

        var engine = _runtime.CreateEngine(now);
        var allowed = engine.PcAllowed(now);
        var ends = engine.PcAllowedUntil(now, PcLockTracker.WarnTime);
        var opens = allowed && ends is null ? null : engine.PcOpensAt(ends ?? now);
        var pinOff = _runtime.PinOff;
        var told = new Dictionary<int, PcTimeLeft>();
        // One person can have two sessions (at the PC and over Remote Desktop), so each account is looked at once.
        var people = new Dictionary<string, List<int>>();
        foreach (var session in Sessions())
        {
            if (_runtime.IsSessionLimited(session.Id) != true) continue;
            var who = NativeMethods.GetSessionUserSid(session.Id) ?? NativeMethods.GetSessionUserName(session.Id) ?? "";
            if (!people.TryGetValue(who, out var mine)) people[who] = mine = new();
            if (session.InUse) mine.Add(session.Id);
        }
        if (start != PcHoursStart.Running) StartFrom(people, start, now, tick);
        _tracker.SignedIn(people.Keys);
        var covered = false;
        foreach (var (who, sessions) in people)
        {
            // With two sessions, both have to be covered.
            var seen = sessions.Count > 0 ? sessions.Min(id => _runtime.CoverSeen(id) ?? long.MinValue) : long.MinValue;
            var state = _tracker.Check(who, sessions.Count > 0, allowed, ends is { } over ? over - now : null, tick, seen == long.MinValue ? null : seen, atOnce: byParent);
            covered |= state is { Step: PcLockStep.Cover, Changed: true };
            var left = 0;
            foreach (var session in sessions)
            {
                if (state.Step == PcLockStep.Lock) left += Lock(session, state, opens, now, config) ? 0 : 1;
                else if (allowed) _tries.Forget(session);
                if (state.Step is PcLockStep.Warn or PcLockStep.Cover && state.Left is { } time)
                    told[session] = new PcTimeLeft(Math.Max(0, (int)Math.Ceiling(time.TotalSeconds)), state.Step == PcLockStep.Cover, opens, byParent, pinOff);
            }
            // Every screen is locked now. Say so at once: someone could be back before the next look, and would then find no cover.
            if (state.Step == PcLockStep.Lock && left == 0 && sessions.Count > 0)
                _tracker.Check(who, false, false, null, tick);
        }
        _runtime.SetPcTime(told);
        _runtime.SetCannotLock(_tries.AtLeast(TriesBeforeClosing, tick));
        if (covered) _runtime.UpdateState(s => s with { PcCovers = _tracker.CoverAges(tick).ToDictionary(p => p.Key, p => p.Value.Select(age => now - age).ToList()) });
        _watch.InForce();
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
    private bool Lock(int session, PcLockState state, DateTimeOffset? opens, DateTimeOffset now, LimiterConfig config)
    {
        var tick = Environment.TickCount64;
        // Locking from inside takes a moment, and disconnecting meanwhile would stop it.
        if (_lockingInside.TryGetValue(session, out var since) && tick - since < InsideTime) return false;
        var name = NativeMethods.GetSessionUserName(session) ?? "The account";
        var byParent = config.ParentLock is not null;
        var tries = _tries.Add(session, tick);
        if (state.Changed && tries == 1)
        {
            var until = opens is { } o ? $" until {(o.Date == now.Date ? o.ToString("HH:mm") : o.ToString("ddd HH:mm"))}" : "";
            _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Locked, $"{name}'s account", byParent ? "A parent has locked it" : $"Outside the account hours{until}"));
            _log.LogInformation("Locking session {Session}: {Why}", session, byParent ? "a parent locked it" : "outside the PC's hours");
        }
        if (state is { Changed: true, TooMany: true } && tries < TriesBeforeSecondWay)
            _runtime.Alert("pc-hours-tries", PcHours.Name, $"Someone keeps signing in to {name}'s account {(byParent ? "while it is locked" : "outside the hours you set")}. It is locked again each time.", TimeSpan.FromHours(1));
        if (tries == TriesBeforeClosing)
            _runtime.Alert("pc-hours-failed", PcHours.Name, $"Windows didn't let FocusGuard lock {name}'s account{(config.Enabled ? ", so apps that aren't always allowed are closed instead" : "")}. FocusGuard keeps trying.", TimeSpan.FromHours(1));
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
