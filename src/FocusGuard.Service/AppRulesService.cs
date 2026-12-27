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
    private const long Minute = 60_000, Day = 24 * 60 * Minute;
    /// <summary>How long after the list was written a start of a listed app still proves nothing: a slow PC needs a while.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromMinutes(2);
    private const int MostPutBacksAnHour = 3;
    /// <summary>How soon a removal that failed is tried again. Letting an app go never waits longer than this.</summary>
    private const long RemoveAgain = 3_000;

    private readonly LimiterRuntime _runtime;
    private readonly RefusedApps _apps;
    private readonly ILogger<AppRulesService> _log;
    private readonly string _saved = Path.Combine(Store.DefaultDirectory, "app-rules.json");

    private string? _written;            // What Windows was last given. Null: nothing of ours is there.
    private bool _knowWritten;           // False until Windows has been asked once what is there.
    private string? _wanted;             // The list as it should be, from the last time it was worked out.
    private long _builtVersion = -1, _lastBuild = long.MinValue / 2, _lastGone = long.MinValue / 2, _lastOwnLook = long.MinValue / 2;
    private bool _ownRefused;
    private volatile bool _policyChanged = true;   // Windows' policy keys changed since the last look at them.
    private bool? _inDomain;
    private const int MostRemovalsADay = 12;
    private readonly Queue<long> _removals = new();
    private long _savedVersion = -1;
    private long _lastCheck = long.MinValue / 2, _lastOthersLook = long.MinValue / 2, _lastSids = long.MinValue / 2;
    private long _removeAfter, _readAfter;
    private bool _others;
    private bool _everOn;                // The setting has been on since this service started, or a list was saved from before.
    private int _removeFailures;
    private long _quietUntil;            // Until then a service that isn't running yet after a restart of the PC is nobody's doing.
    private bool _identityDown;          // Windows' service can't be started, so nothing is being refused.
    private bool _seenRunning;           // Windows' Application Identity service has been seen running since this service started.
    private List<string> _sids = new();
    private readonly List<long> _putBacks = new();
    private long _troubleUntil, _notObeyedUntil;
    private int _failures;
    private volatile bool _suspect;      // Enough listed apps started anyway: find out why at the next look.
    private readonly StartedAnyway _startedAnyway = new();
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
        try { if (File.Exists(_saved)) { _apps.Load(File.ReadAllText(_saved)); _everOn = true; } }
        catch (Exception ex) { _log.LogWarning(ex, "Could not read the saved list of apps not to start"); }
        using var watch = AppRulesWindows.WatchRefusals(Refused, ex => _log.LogDebug(ex, "Could not read Windows' record of refused programs"));
        new Thread(WatchPolicy) { IsBackground = true, Name = "policy watch" }.Start();
        using var timer = new PeriodicTimer(Step);
        var lastLogged = long.MinValue / 2;
        do
        {
            try { Look(); }
            catch (Exception ex)
            {
                // Closing apps doesn't depend on this. Each part of a look deals with its own failures and never holds up
                // letting an app go, so this is only for what nobody expected.
                if (Environment.TickCount64 - lastLogged > Minute)
                {
                    lastLogged = Environment.TickCount64;
                    _log.LogWarning(ex, "App rules: a look failed");
                }
                _runtime.AppRulesNote = AppRulesWords.Trouble;
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>
    /// Called when FocusGuard closes, or tries to close, an app because its rule doesn't allow it now. If Windows was
    /// already told not to start it for this account and it started all the same, that is counted: one app that can't be
    /// closed is one start however often it is seen, and only different ones raise the question.
    /// </summary>
    public void Closed(string path, string ruleId, string name, string? accountSid, int processId, DateTime? startedUtc)
    {
        if (!_runtime.Config.StopsAppsOpening) return;
        lock (_gate)
        {
            if (startedUtc is { } started && accountSid is not null && _inForceFor.Contains(accountSid) &&
                _inForce.TryGetValue(path, out var since) && started > since + Settle && _startedAnyway.Note(processId, started))
                _suspect = true;
        }
        // What can never go to Windows isn't kept either, so the Parent panel doesn't name it as refused.
        if (!Never(path)) _apps.Refuse(path, ruleId, name);
    }

    private void Look()
    {
        var now = TrustedClock.Now;
        var ticks = Environment.TickCount64;
        var config = _runtime.Config;
        // When Windows' policy keys change, and once a minute. Not while FocusGuard is being updated or removed.
        if ((_policyChanged || ticks - _lastOwnLook > Minute) && !_runtime.InMaintenance(now))
        {
            _policyChanged = false;
            _lastOwnLook = ticks;
            LookForRulesOnOwnFiles(ticks);
        }
        if (AppRules.TurnsOnWithBeta(config))
        {
            // Said in Activity, and saved as a choice, so turning beta versions off later doesn't change it unseen.
            _runtime.UpdateConfig(c => AppRules.TurnsOnWithBeta(c) ? c with { StopAppsOpening = true } : c);
            _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Setting, AppRulesWords.Title, AppRulesWords.OnWithBeta));
            config = _runtime.Config;
        }
        if (!config.Enabled || !config.StopsAppsOpening || _runtime.InMaintenance(now))
        {
            // Off, or FocusGuard is being updated or removed: nothing of ours stays behind in Windows.
            // The list itself is kept through an update, so it is back in force when the update is done.
            if (!config.Enabled || !config.StopsAppsOpening) _apps.Clear();
            Save();
            TakeAway(ticks, quiet: !config.StopsAppsOpening && !_everOn);
            if (!config.StopsAppsOpening) { _notObeyedUntil = 0; _troubleUntil = 0; _failures = 0; _suspect = false; _startedAnyway.Reset(); }
            _runtime.AppRulesNote = "";
            return;
        }

        _everOn = true;
        if (_apps.Count > 0)
        {
            var engine = _runtime.CreateEngine(now);
            _apps.Review(id => config.Rules.FirstOrDefault(r => r.Id == id) is { Kind: RuleKind.App } rule && !engine.Evaluate(rule, now).Allowed);
        }
        if (ticks - _lastGone > Minute)
        {
            _lastGone = ticks;
            _apps.DropGone(File.Exists);
        }
        Save();

        if (!_knowWritten)
        {
            if (ticks < _readAfter) { _runtime.AppRulesNote = AppRulesWords.Trouble; return; }
            try { _written = AppRulesWindows.Read(); }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "App rules: could not ask Windows for the list");
                _readAfter = ticks + RemoveAgain;
                _runtime.AppRulesNote = AppRulesWords.Trouble;
                return;
            }
            _knowWritten = true;
            // A list from before the PC restarted only counts once Windows' own service runs again.
            if (_written is not null)
            {
                _quietUntil = ticks + 5 * Minute;
                StartQuietly();
                NoteInForce(_written);
            }
        }

        // The list is worked out when something changed and once a minute, not at every look: it looks at files.
        if (ticks - _lastSids > Minute)
        {
            _lastSids = ticks;
            var limited = Accounts.Limited(Accounts.LocalProfiles(), config).Select(p => p.Sid);
            var signedIn = SessionLauncher.AllSessions().Where(id => _runtime.IsSessionLimited(id) == true).Select(NativeMethods.GetSessionUserSid).OfType<string>();
            var sids = limited.Concat(signedIn).Where(AppRules.IsPersonSid).Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList();
            if (!sids.SequenceEqual(_sids)) { _sids = sids; _builtVersion = -1; }
        }
        var version = _apps.Version;
        if (version != _builtVersion || ticks - _lastBuild > Minute)
        {
            _wanted = AppRules.Build(_apps.All.Select(a => a.Path), _sids, Never, out var problem);
            if (problem is not null) _log.LogWarning("App rules: the list wasn't built: {Problem}", problem);
            _builtVersion = version;
            _lastBuild = ticks;
        }
        var wanted = _wanted;
        var change = !string.Equals(wanted, _written, StringComparison.Ordinal);

        // Letting go comes first and waits for nothing: not for Windows' service, not for a look at others' rules, and not
        // for a pause after a failure.
        if (change && _written is not null && (wanted is null || AppRules.OnlyShorter(_written, wanted)))
        {
            LetGo(wanted, ticks);
            change = !string.Equals(wanted, _written, StringComparison.Ordinal);
        }

        if (_suspect)
        {
            _suspect = false;
            _startedAnyway.Reset();
            if (_written is not null)
            {
                // If the list has gone or Windows' service has stopped, that is the reason, and the check below says so.
                if (!string.Equals(SafeRead(), _written, StringComparison.Ordinal) || !AppRulesWindows.IdentityServiceRuns()) _lastCheck = long.MinValue / 2;
                else
                {
                    _notObeyedUntil = ticks + Day;
                    _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Setting, AppRulesWords.Title, AppRulesWords.NotObeyed));
                    _runtime.Alert("app-rules-not-obeyed", AppRulesWords.Title, AppRulesWords.NotObeyed, TimeSpan.FromHours(24));
                }
            }
        }
        if (ticks < _notObeyedUntil)
        {
            TakeAway(ticks);
            _runtime.AppRulesNote = AppRulesWords.NotObeyed;
            return;
        }
        if (ticks < _troubleUntil)
        {
            // Nothing can be added for now. A list that is no longer the wanted one goes, so nothing stays refused by mistake.
            if (change) TakeAway(ticks);
            _runtime.AppRulesNote = AppRulesWords.Trouble;
            return;
        }

        try
        {
            // Someone else's rules can arrive at any time, so look before every addition and now and then.
            if ((change && wanted is not null && ticks - _lastOthersLook > 5_000) || ticks - _lastOthersLook > Minute)
            {
                _lastOthersLook = ticks;
                var others = AppRulesWindows.HasOthersRules();
                if (others && !_others)
                {
                    _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Setting, AppRulesWords.Title, AppRulesWords.Others));
                    // Arriving while FocusGuard's list was in force is worth a word to the parent.
                    if (_written is not null) _runtime.Alert("app-rules-others", AppRulesWords.Title, AppRulesWords.OthersAppeared, TimeSpan.FromHours(24));
                }
                _others = others;
            }
            if (_others)
            {
                _runtime.AppRulesNote = AppRulesWords.Others; // Said before the list goes, so nobody sees it gone without a reason.
                TakeAway(ticks);
                return;
            }

            if (change && wanted is not null) Give(wanted);
            else if (_written is not null && ticks - _lastCheck > Minute) CheckStillThere(ticks);
            _failures = 0;
        }
        catch (Exception ex)
        {
            // Closing apps doesn't depend on this, so nothing of ours stays, and adding is tried again later, longer each time.
            _log.LogWarning(ex, "App rules: could not give Windows the list");
            _troubleUntil = ticks + (long)Math.Min(900_000, 30_000 * Math.Pow(2, _failures++));
            TakeAway(ticks);
            _runtime.AppRulesNote = AppRulesWords.Trouble;
            return;
        }
        _runtime.AppRulesNote = _identityDown && _written is not null ? AppRulesWords.ServiceDown : AppRulesWords.Working(_apps.All.Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    /// <summary>
    /// Has a look made whenever something changes under Windows' policy keys. The rules' own key may not exist yet, so its
    /// parent is watched. Windows is asked for the next change before the look for this one is called for, so nothing
    /// written in between is missed.
    /// </summary>
    private void WatchPolicy()
    {
        using var changed = new AutoResetEvent(false);
        while (true)
        {
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows",
                    Microsoft.Win32.RegistryKeyPermissionCheck.ReadSubTree, System.Security.AccessControl.RegistryRights.Notify | System.Security.AccessControl.RegistryRights.ReadKey);
                if (key is null) { Thread.Sleep(5000); continue; }
                while (AppRulesWindows.TellOfNextChange(key, changed) == 0)
                {
                    Thread.Sleep(500); // Rules are written one after another: one look for the lot.
                    _policyChanged = true;
                    changed.WaitOne();
                }
                Thread.Sleep(5000);
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "The watch on Windows' policy keys stopped for a moment");
                Thread.Sleep(5000);
            }
        }
    }

    /// <summary>
    /// Windows' own app rules can be set to refuse FocusGuard's programs. Rules that do are taken out again where this PC
    /// is its own (not one of a work or school network), a limited number of times a day, and the parent is told either
    /// way. Nothing here stands in the way of closing apps: every failure ends in telling, or in the log.
    /// </summary>
    private void LookForRulesOnOwnFiles(long ticks)
    {
        try
        {
            var rules = AppRulesWindows.LocalRules(out var notRead);
            // What can't be read can't be judged: the parent hears that, and the rest is still dealt with.
            if (notRead > 0)
            {
                _log.LogWarning("{Count} of this PC's app rules couldn't be read", notRead);
                _runtime.Alert("own-programs-cannot-tell", AppRulesWords.OwnRefusedTitle, AppRulesWords.OwnCannotTell, TimeSpan.FromHours(24));
            }
            if (rules.Count == 0) { _ownRefused = false; return; }
            // Fingerprints are only worked out when a rule goes by one.
            var withFingerprints = rules.Any(r => r.Xml.Contains("FileHash", StringComparison.OrdinalIgnoreCase));
            var programs = OwnFiles("*.exe", withFingerprints);
            var parts = rules.Any(r => IsKind(r, "Dll")) ? OwnFiles("*.dll", withFingerprints) : new List<ProgramFile>();
            // Each kind of rule is for one kind of file. The other kinds (scripts, installers, Store apps) aren't ours.
            List<ProgramFile> For((string Kind, string Id, string Xml) rule) => IsKind(rule, "Exe") ? programs : IsKind(rule, "Dll") ? parts : new List<ProgramFile>();

            var refusing = rules.Where(r => RulesOnFiles.Refuses(r.Xml, For(r), ProgramFiles.Folders)).ToList();
            if (refusing.Count == 0)
            {
                _ownRefused = false;
                // No rule refuses them, but the rules may allow only other programs. That is told, and left as it is.
                var leftOut = RulesOnFiles.LeavesOut(rules.Where(r => IsKind(r, "Exe")).Select(r => r.Xml).ToList(), programs, ProgramFiles.Folders) ||
                    RulesOnFiles.LeavesOut(rules.Where(r => IsKind(r, "Dll")).Select(r => r.Xml).ToList(), parts, ProgramFiles.Folders);
                if (leftOut) _runtime.Alert("own-programs-left-out", AppRulesWords.OwnRefusedTitle, AppRulesWords.OwnLeftOut, TimeSpan.FromHours(24));
                return;
            }
            if (!_ownRefused) _log.LogWarning("App rules on this PC refuse FocusGuard's own programs ({Count} rules)", refusing.Count);
            _ownRefused = true;

            _inDomain ??= LocalPolicy.PcIsInDomain();
            if (_inDomain == true)
            {
                _runtime.Alert("own-programs-refused", AppRulesWords.OwnRefusedTitle, AppRulesWords.OwnRefusedByNetwork, TimeSpan.FromHours(24));
                return;
            }
            while (_removals.Count > 0 && ticks - _removals.Peek() > Day) _removals.Dequeue();
            if (_removals.Count < MostRemovalsADay)
            {
                _removals.Enqueue(ticks);
                var forGood = LocalPolicy.Remove(refusing.Select(r => (r.Kind, r.Id)).ToList(), out var fromPolicy, out var failure);
                if (failure is not null) _log.LogWarning(failure, "This PC's own policy couldn't be changed");
                else _log.LogWarning("App rules that refused FocusGuard's own programs were removed: {Count} found, {InPolicy} of them in the PC's own policy", refusing.Count, fromPolicy);
                // Said only once they are seen to be gone.
                var after = AppRulesWindows.LocalRules(out _);
                if (!after.Any(r => refusing.Any(gone => gone.Kind == r.Kind && gone.Id == r.Id)))
                {
                    _ownRefused = false;
                    var words = AppRulesWords.OwnRemoved(refusing.Count, forGood, othersLeft: after.Count > 0);
                    // The phone hears of it once a day; Activity has every time.
                    if (!_runtime.Alert("own-programs-removed", AppRulesWords.OwnRefusedTitle, words, TimeSpan.FromHours(24)))
                        _runtime.RecordActivity(new ActivityEntry(TrustedClock.Now, ActivityType.Alert, AppRulesWords.OwnRefusedTitle, words));
                    return;
                }
            }
            // Not removed, or put back too often: said once a day for as long as it lasts.
            _runtime.Alert("own-programs-refused", AppRulesWords.OwnRefusedTitle, AppRulesWords.OwnRefusedStill, TimeSpan.FromHours(24));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException or ObjectDisposedException)
        {
            _log.LogWarning(ex, "Could not look at this PC's app rules, or change them");
        }
    }

    private static bool IsOwn(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            return new[] { AppContext.BaseDirectory, RecoveryCopy.Folder }.Any(folder => full.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return false; }
    }

    private static bool IsKind((string Kind, string Id, string Xml) rule, string kind) => string.Equals(rule.Kind, kind, StringComparison.OrdinalIgnoreCase);

    private static List<ProgramFile> OwnFiles(string pattern, bool withFingerprints)
    {
        var found = new List<ProgramFile>();
        foreach (var folder in new[] { AppContext.BaseDirectory, RecoveryCopy.Folder })
        {
            if (!Directory.Exists(folder)) continue;
            foreach (var file in Directory.EnumerateFiles(folder, pattern, SearchOption.TopDirectoryOnly).Take(600))
                found.Add(new ProgramFile(Path.GetFullPath(file), withFingerprints ? FileFingerprints.Of(file) : null));
        }
        return found;
    }

    private static bool Never(string path) =>
        AppRules.NeverRefuse(path, ProgramFiles.Folders) || ProgramFiles.IsSecuritySoftware(path) || ProgramFiles.IsAnyOwnSetup(path);

    /// <summary>Puts a list in place that refuses more than the one before. Throws when Windows doesn't take it.</summary>
    private void Give(string wanted)
    {
        if (!AppRulesWindows.StartIdentityService()) throw new InvalidOperationException("Windows' Application Identity service didn't start");
        _seenRunning = true;
        _identityDown = false;
        AppRulesWindows.Write(wanted);
        var there = AppRulesWindows.Read();
        if (!string.Equals(there, wanted, StringComparison.Ordinal))
        {
            _written = there;
            throw new InvalidOperationException("Windows didn't keep the list as it was written");
        }
        _written = wanted;
        _lastCheck = Environment.TickCount64;
        NoteInForce(wanted);
    }

    /// <summary>Puts a list in place that only refuses less. If that can't be written, the whole list goes.</summary>
    private void LetGo(string? wanted, long ticks)
    {
        if (wanted is null) { TakeAway(ticks); return; }
        try
        {
            AppRulesWindows.Write(wanted);
            _written = wanted;
            NoteInForce(wanted);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "App rules: could not shorten the list, so it goes");
            TakeAway(ticks);
        }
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

    /// <summary>
    /// Takes FocusGuard's list out of Windows. Never throws: a removal that fails is tried again every few seconds, at
    /// each look that still wants it gone.
    /// </summary>
    private void TakeAway(long ticks, bool quiet = false)
    {
        if (_knowWritten && _written is null) return;
        if (ticks < _removeAfter) return;
        try
        {
            AppRulesWindows.Remove();
            _written = null;
            _knowWritten = true;
            _removeFailures = 0;
            NoteInForce(null);
        }
        catch (Exception ex)
        {
            if (!quiet)
            {
                _log.LogWarning(ex, "App rules: could not take the list away; trying again");
                _removeAfter = ticks + RemoveAgain;
                return;
            }
            // The setting has never been on here, so there is very probably nothing to take away: look again ever more
            // rarely, up to once an hour, and say nothing about it.
            _log.LogDebug(ex, "App rules: could not look for a list to take away");
            _removeAfter = ticks + (long)Math.Min(60 * Minute, 30_000 * Math.Pow(2, _removeFailures++));
        }
    }

    private string? SafeRead()
    {
        try { return AppRulesWindows.Read(); }
        catch (Exception ex) { _log.LogDebug(ex, "App rules: could not ask Windows for the list"); return null; }
    }

    /// <summary>Starts Windows' Application Identity service without a word to anyone: after a restart of the PC it is simply not running yet.</summary>
    private bool StartQuietly()
    {
        try
        {
            if (!AppRulesWindows.StartIdentityService()) return false;
            _seenRunning = true;
            return true;
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "App rules: Windows' Application Identity service didn't start");
            return false;
        }
    }

    /// <summary>About once a minute: is the list still as it was written, and is Windows still applying rules?</summary>
    private void CheckStillThere(long ticks)
    {
        _lastCheck = ticks;
        var there = AppRulesWindows.Read();
        var runs = AppRulesWindows.IdentityServiceRuns();
        var same = string.Equals(there, _written, StringComparison.Ordinal);
        if (runs) { _seenRunning = true; _identityDown = false; }
        else if (!_seenRunning && same && ticks < _quietUntil)
        {
            // Not seen running since this service started: nobody stopped it, it hasn't been started yet.
            StartQuietly();
            return;
        }
        if (same && runs) return;
        if (!runs)
        {
            // Try first, then say what is true.
            var started = StartQuietly();
            _identityDown = !started;
            _runtime.Alert("app-rules", AppRulesWords.Title, started ? AppRulesWords.ServiceStopped : AppRulesWords.ServiceCantStart, TimeSpan.FromHours(24));
            if (same) return;
        }
        else _runtime.Alert("app-rules", AppRulesWords.Title, AppRulesWords.Changed, TimeSpan.FromHours(24));
        _putBacks.RemoveAll(t => ticks - t > 60 * Minute);
        if (_putBacks.Count >= MostPutBacksAnHour)
        {
            // Not a fight: closing apps goes on working, and the list is tried again later.
            _troubleUntil = ticks + 60 * Minute;
            TakeAway(ticks);
            return;
        }
        _putBacks.Add(ticks);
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
        if (_apps.Find(path) is not { } app)
        {
            // One of FocusGuard's own: whatever the rules look like, Windows has just said it refuses it.
            if (IsOwn(path))
            {
                _policyChanged = true;
                _runtime.Alert("own-programs-start-refused", AppRulesWords.OwnRefusedTitle, AppRulesWords.OwnStartRefused(Path.GetFileName(path)), TimeSpan.FromHours(24));
            }
            return;
        }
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
        _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Blocked, app.Name, $"{decision.Reason}. Windows didn't let it open") { RuleId = app.RuleId });
    }
}
