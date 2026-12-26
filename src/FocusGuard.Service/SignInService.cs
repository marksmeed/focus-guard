using System.Runtime.Versioning;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Notes in Activity when someone signs in to Windows or signs out, and when their screen is locked or
/// unlocked, whether or not FocusGuard limits their account.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SignInService : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(2);
    /// <summary>After a power cut, nobody is put down as signed out more than this much too early.</summary>
    private static readonly TimeSpan SaveEvery = TimeSpan.FromMinutes(1);

    /// <summary>For this long after the PC started, a locked screen may be Windows signing someone in by itself. Installing an update can take a while.</summary>
    private static readonly TimeSpan JustStarted = TimeSpan.FromMinutes(30);

    private readonly LimiterRuntime _runtime;
    private readonly ILogger<SignInService> _log;
    private readonly string _path;
    private readonly SignInTracker _tracker;
    private long? _savedAt;

    public SignInService(LimiterRuntime runtime, ILogger<SignInService> log)
    {
        _runtime = runtime;
        _log = log;
        _path = Path.Combine(runtime.DataDirectory, "signed-in.json");
        _tracker = new SignInTracker(SignInNotes.Load(_path));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try { Look(); }
                catch (Exception ex) { _log.LogError(ex, "Could not check who is signed in"); }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping, usually because the PC is being turned off: keep the time of the last look.
            if (_savedAt is not null) Save();
        }
    }

    private void Look()
    {
        var sessions = SessionLauncher.AllSessions();
        if (sessions.Count == 0) return; // Windows always has one of its own, so it didn't answer.
        var active = SessionLauncher.ActiveSessions(m => _log.LogWarning("{Message}", m));
        var people = new List<SignedInPerson>();
        foreach (var id in sessions)
            if (NativeMethods.GetSessionUserName(id) is { } name && NativeMethods.GetSignInTime(id) is { } since)
                people.Add(new SignedInPerson(id, name, new DateTimeOffset(since), Locked: !active.Contains(id) || NativeMethods.IsSessionLocked(id)));
        var news = _tracker.Look(people, TrustedClock.Now, DateTimeOffset.Now, justStarted: Environment.TickCount64 < JustStarted.TotalMilliseconds);
        foreach (var entry in news) _runtime.RecordActivity(entry);
        if (news.Count > 0 || _savedAt is not { } saved || Environment.TickCount64 - saved >= SaveEvery.TotalMilliseconds) Save();
    }

    private void Save()
    {
        _savedAt = Environment.TickCount64;
        try { _tracker.Notes.Save(_path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.LogWarning(ex, "Could not save who is signed in"); }
    }
}
