using System.Runtime.Versioning;
using FocusGuard.Core;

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
        // A parent has just turned the hours on: whoever is using the PC gets notice first. Not when the service has only
        // just started, or ending it would be a way to get a minute at the PC.
        var justTurnedOn = _idle && _checked;
        _checked = true;
        if (!config.Enabled || config.PcHours is not { On: true } || _runtime.InMaintenance(now))
        {
            if (_idle) return;
            _idle = true;
            _tracker.Clear();
            _tries.Clear();
            _runtime.SetPcTime(new());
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
        _tracker.SignedIn(people.Keys);
        foreach (var (who, sessions) in people)
        {
            if (justTurnedOn && sessions.Count > 0) _tracker.Check(who, true, true, null, now);
            var state = _tracker.Check(who, sessions.Count > 0, allowed, ends, now);
            foreach (var session in sessions)
            {
                if (state.Step == PcLockStep.Lock) Lock(session, state, opens, now);
                else _tries.Remove(session);
                if (state.Step is PcLockStep.Warn or PcLockStep.Cover && state.At is { } at)
                    told[session] = new PcTimeLeft(Math.Max(0, (int)Math.Ceiling((at - now).TotalSeconds)), state.Step == PcLockStep.Cover, opens);
            }
        }
        _runtime.SetPcTime(told);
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
        // Still on the screen after a few seconds: ask Windows to lock it from inside the session as well.
        if (tries >= TriesBeforeSecondWay && tries % TriesBeforeSecondWay == 0)
            SessionLauncher.Start(TrayPath, session, m => _log.LogWarning("Locking from inside the session: {Message}", m), "--lock");
        if (tries == 30)
            _runtime.Alert("pc-hours-failed", PcHours.Name, $"Windows didn't let FocusGuard lock {name}'s account. FocusGuard keeps trying.", TimeSpan.FromHours(1));
    }
}
