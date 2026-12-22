using System.Runtime.Versioning;
using FocusGuard.Core;
using Microsoft.Win32;

namespace FocusGuard.Service;

/// <summary>
/// Locks a limited account's session outside the hours a parent has set (see <see cref="PcLockTracker"/>). The session
/// is disconnected, which puts Windows' sign-in screen up and leaves every program running. Accounts that
/// aren't limited can sign in there as usual.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class PcHoursService : BackgroundService
{
    private static readonly string TrayPath = Path.Combine(AppContext.BaseDirectory, "FocusGuard.Tray.exe");
    private const int TriesBeforeSecondWay = 5;
    private const int TriesBeforeClosing = 15;

    private readonly LimiterRuntime _runtime;
    private readonly ILogger<PcHoursService> _log;
    private readonly PcLockTracker _tracker = new();
    private readonly Dictionary<int, int> _tries = new();
    private bool _idle = true;
    private bool _checked;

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
        var justStarted = !_checked;
        // A parent has just turned the hours on: whoever is using the PC gets notice first.
        var justTurnedOn = _idle && !justStarted;
        _checked = true;
        if (!config.Enabled || config.PcHours is not { On: true } || _runtime.InMaintenance(now))
        {
            if (_idle) return;
            _idle = true;
            _tracker.Clear();
            _tries.Clear();
            _runtime.SetPcTime(new());
            _runtime.SetCannotLock(new());
            return;
        }
        _idle = false;

        var engine = _runtime.CreateEngine(now);
        var allowed = engine.PcAllowed(now);
        var ends = engine.PcAllowedUntil(now, PcLockTracker.WarnTime);
        var opens = allowed && ends is null ? null : engine.PcOpensAt(ends ?? now);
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
        if (justStarted) StartFrom(people, now, tick);
        _tracker.SignedIn(people.Keys);
        var covered = false;
        foreach (var (who, sessions) in people)
        {
            if (justTurnedOn && sessions.Count > 0) _tracker.Check(who, true, true, null, tick);
            // With two sessions, both have to be covered.
            var seen = sessions.Count > 0 ? sessions.Min(id => _runtime.CoverSeen(id) ?? long.MinValue) : long.MinValue;
            var state = _tracker.Check(who, sessions.Count > 0, allowed, ends is { } end ? end - now : null, tick, seen == long.MinValue ? null : seen);
            covered |= state is { Step: PcLockStep.Cover, Changed: true };
            foreach (var session in sessions)
            {
                if (state.Step == PcLockStep.Lock) Lock(session, state, opens, now);
                else _tries.Remove(session);
                if (state.Step is PcLockStep.Warn or PcLockStep.Cover && state.Left is { } left)
                    told[session] = new PcTimeLeft(Math.Max(0, (int)Math.Ceiling(left.TotalSeconds)), state.Step == PcLockStep.Cover, opens);
            }
        }
        foreach (var gone in _tries.Keys.Except(people.Values.SelectMany(s => s)).ToList()) _tries.Remove(gone);
        _runtime.SetPcTime(told);
        _runtime.SetCannotLock(_tries.Where(t => t.Value >= TriesBeforeClosing).Select(t => t.Key).ToHashSet());
        if (covered) _runtime.UpdateState(s => s with { PcCovers = _tracker.CoverAges(tick).ToDictionary(p => p.Key, p => p.Value.Select(age => now - age).ToList()) });
    }

    private void StartFrom(Dictionary<string, List<int>> people, DateTimeOffset now, long tick)
    {
        foreach (var (who, covers) in _runtime.State.PcCovers) _tracker.RestoreCovers(who, covers.Select(c => now - c), tick);
        foreach (var (who, sessions) in people)
            if (sessions.Count > 0) _tracker.AlreadyHere(who, tick);
    }

    /// <summary>Everyone signed in, and whether each one's screen is showing and unlocked.</summary>
    private List<(int Id, bool InUse)> Sessions()
    {
        var active = SessionLauncher.ActiveSessions(m => _log.LogWarning("{Message}", m));
        return SessionLauncher.AllSessions().Select(id => (id, active.Contains(id) && !NativeMethods.IsSessionLocked(id))).ToList();
    }

    private void Lock(int session, PcLockState state, DateTimeOffset? opens, DateTimeOffset now)
    {
        var name = NativeMethods.GetSessionUserName(session) ?? "The account";
        if (state.Changed)
        {
            var until = opens is { } o ? $" until {(o.Date == now.Date ? o.ToString("HH:mm") : o.ToString("ddd HH:mm"))}" : "";
            _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Locked, $"{name}'s account", $"Outside the PC's hours{until}"));
            _log.LogInformation("Locking session {Session}: outside the PC's hours", session);
            if (state.TooMany)
                _runtime.Alert("pc-hours-tries", PcHours.Name, $"Someone keeps signing in to {name}'s account outside the hours you set. It is locked again each time.", TimeSpan.FromHours(1));
        }
        var tries = _tries[session] = _tries.GetValueOrDefault(session) + 1;
        if (!NativeMethods.DisconnectSession(session) && tries == 1) _log.LogWarning("Windows wouldn't disconnect session {Session}", session);
        else if (tries is 2 or 3 or 10) _log.LogWarning("Session {Session} is still on the screen after {Tries} tries to disconnect it", session, tries - 1);
        // Still on the screen after a few seconds: ask Windows to lock it from inside the session as well.
        if (tries >= TriesBeforeSecondWay && tries % TriesBeforeSecondWay == 0)
        {
            AllowLocking(session);
            SessionLauncher.Start(TrayPath, session, m => _log.LogWarning("Locking from inside the session: {Message}", m), "--lock");
        }
        if (tries == 30)
            _runtime.Alert("pc-hours-failed", PcHours.Name, $"Windows didn't let FocusGuard lock {name}'s account, so apps that aren't always allowed are closed instead. FocusGuard keeps trying.", TimeSpan.FromHours(1));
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
