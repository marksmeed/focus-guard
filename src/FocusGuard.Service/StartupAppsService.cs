using System.Diagnostics;
using System.Runtime.Versioning;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Stops apps the rules don't allow from opening by themselves when the PC starts, so the child isn't met by a row of
/// apps closing. An app that becomes allowed, or everything if a parent turns this off, is put back as it was.
/// </summary>
/// <remarks>
/// Some entries are shared by every account. Those are turned back on while only a parent is using the PC, so an app
/// blocked for the child still starts for the parent, and off again as soon as the parent signs out.
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class StartupAppsService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    /// <summary>How often to look again when nothing FocusGuard knows about has changed, for apps that add themselves.</summary>
    private static readonly TimeSpan LookAgain = TimeSpan.FromSeconds(60);

    private readonly LimiterRuntime _runtime;
    private readonly ILogger<StartupAppsService> _log;
    private (LimiterConfig Config, string People)? _done;
    private long _doneAt;

    public StartupAppsService(LimiterRuntime runtime, ILogger<StartupAppsService> log)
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
                Check();
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Could not check which apps start with the PC");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private void Check()
    {
        // While the running programs are being checked, the ones to leave alone aren't known yet.
        if (_runtime.InMaintenance(TrustedClock.Now) || _runtime.CheckingPrograms) return;
        var people = SessionLauncher.ActiveSessions(m => _log.LogDebug("{Message}", m))
            .Select(id => (Sid: NativeMethods.GetSessionUserSid(id), Limited: _runtime.IsSessionLimited(id)))
            .Where(p => p.Sid is not null && p.Limited is not null).ToList();
        var config = _runtime.Config;
        var now = (config, string.Join(" ", people.Select(p => $"{p.Sid}:{p.Limited}")));
        if (_done is { } done && ReferenceEquals(done.Config, now.config) && done.People == now.Item2 &&
            Environment.TickCount64 - _doneAt < LookAgain.TotalMilliseconds) return;
        _done = now;
        _doneAt = Environment.TickCount64;

        var children = people.Where(p => p.Limited == true).Select(p => p.Sid!).Distinct().ToList();
        Apply(config, children, parentHere: children.Count == 0 && people.Count > 0);
        var notes = StartupItems.Notes().Values;
        _runtime.StartupStopped = notes.Select(n => n.ShownName).Distinct().ToList();
        _runtime.StartupStoppedPrograms = notes.Select(n => n.Program).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private void Apply(LimiterConfig config, List<string> children, bool parentHere)
    {
        var on = config.Enabled && config.StopStartupApps;
        var before = StartupItems.Notes();
        void Failed(Exception ex) => _log.LogDebug(ex, "Could not read or change an app that starts with the PC");
        // Accounts that aren't limited any more, or all of them when this is off. One that isn't signed in waits until it is.
        foreach (var place in before.Keys.Select(id => StartupItems.Split(id).Place).Distinct().ToList())
            if (!on || config.ExemptUserSids?.Contains(place) == true) StartupItems.PutBackAll(place, Failed);
        if (!on) return;

        var items = new List<StartupItem>();
        foreach (var place in children.Append(StartupItems.Machine))
        {
            var complete = true;
            void Missed(Exception ex) { complete = false; Failed(ex); }
            var found = place == StartupItems.Machine ? StartupItems.ForMachine(Missed) : StartupItems.ForUser(place, Missed);
            items.AddRange(found);
            if (!complete) continue;
            // An app that has been removed, or no longer starts with the PC, isn't "stopped" any more.
            var ids = found.Select(f => f.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var id in before.Keys.Where(id => StartupItems.Split(id).Place == place && !ids.Contains(id)))
            {
                try { StartupItems.PutBack(id); }
                catch (Exception ex) { Failed(ex); }
            }
        }

        var engine = new RuleEngine(config, new LimiterState());
        var stopped = new List<string>();
        var putBack = new List<string>();
        foreach (var item in items)
        {
            try
            {
                var (off, ours) = StartupItems.State(item.Id);
                switch (StartupApps.Decide(ShouldStop(engine, item.Program, config), parentHere, before.ContainsKey(item.Id), off, ours))
                {
                    case StartupStep.Stop:
                        var name = NameOf(item.Program);
                        StartupItems.Stop(item.Id, name, item.Program);
                        if (!before.ContainsKey(item.Id)) stopped.Add(name);
                        _log.LogInformation("Stopped {Name} from starting with the PC ({Program})", name, item.Program);
                        break;
                    case StartupStep.Lend:
                        StartupItems.TurnBackOn(item.Id);
                        break;
                    case StartupStep.PutBack:
                        StartupItems.TurnBackOn(item.Id);
                        StartupItems.Forget(item.Id);
                        putBack.Add(before[item.Id].ShownName);
                        break;
                    case StartupStep.Forget:
                        StartupItems.Forget(item.Id);
                        break;
                }
                if (before.TryGetValue(item.Id, out var note) && note.Program != item.Program) StartupItems.NoteProgram(item.Id, item.Program);
            }
            catch (Exception ex)
            {
                Failed(ex);
            }
        }
        if (stopped.Count > 0)
            _runtime.RecordActivity(new ActivityEntry(TrustedClock.Now, ActivityType.Changed, $"{StartupApps.Names(stopped)} won't start with the PC",
                "Your rules don't always allow " + (stopped.Distinct().Count() == 1 ? "it" : "them") + ". There is a switch for this on the Apps page, under How apps are handled"));
        if (putBack.Count > 0) Note($"{StartupApps.Names(putBack, 10)} can start with the PC again");
    }

    private void Note(string what) =>
        _runtime.RecordActivity(new ActivityEntry(TrustedClock.Now, ActivityType.Setting, "Apps that start with the PC", what));

    /// <summary>The same programs the enforcer never closes are left alone here.</summary>
    private static bool ShouldStop(RuleEngine engine, string program, LimiterConfig config)
    {
        if (Essentials.IsEssential(program, ProgramFiles.Folders, ProgramFiles.IsOneDrive) || ProgramFiles.IsSecuritySoftware(program) ||
            ProgramFiles.IsOwnSetup(program) || PcHelpers.IsWebView(program)) return false;
        // The rules for programs waiting to be checked go by the file's fingerprint. They are saved together with the change
        // that starts closing apps on no list, so there is never a moment with that on and those rules missing.
        var app = ProgramFiles.AppFor(program, config);
        return StartupApps.ShouldStop(engine, app) && (engine.MatchApp(app) is not null || !ProgramFiles.IsHelper(program));
    }

    /// <summary>The name on the Apps page, or the one the program gives itself.</summary>
    private string NameOf(string program)
    {
        if (_runtime.FindSeen(program)?.DisplayName is { Length: > 0 } seen) return seen;
        try
        {
            var info = FileVersionInfo.GetVersionInfo(program);
            var own = !string.IsNullOrWhiteSpace(info.FileDescription) ? info.FileDescription : info.ProductName;
            if (!string.IsNullOrWhiteSpace(own)) return own.Trim();
        }
        catch (IOException)
        {
            // Unreadable file details: the file name will do.
        }
        return Path.GetFileNameWithoutExtension(program);
    }
}
