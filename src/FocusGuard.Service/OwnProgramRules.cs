using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Windows' own app rules can be set to refuse FocusGuard's programs. This spots such rules, takes them out again where
/// that is FocusGuard's to do, and tells the parent. The main service uses it; while the main service isn't running, the
/// guard service does, so the rules don't stay just because they were set at such a moment.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class OwnProgramRules
{
    private const long Minute = 60_000, Day = 24 * 60 * Minute;
    private const int MostRemovalsADay = 12;

    private readonly LimiterRuntime _runtime;
    private readonly ILogger _log;
    private readonly Queue<long> _removals = new();
    private volatile bool _policyChanged = true;   // Windows' policy keys changed since the last look at them.
    private long _lastLook = long.MinValue / 2;
    private bool _ownRefused;
    private bool? _inDomain;
    private int _watching;

    public OwnProgramRules(LimiterRuntime runtime, ILogger log)
    {
        _runtime = runtime;
        _log = log;
    }

    /// <summary>Starts the watch on Windows' policy keys. Once is enough.</summary>
    public void Watch()
    {
        if (Interlocked.Exchange(ref _watching, 1) == 0) new Thread(WatchPolicy) { IsBackground = true, Name = "policy watch" }.Start();
    }

    /// <summary>Called often. Looks when Windows' policy keys changed and once a minute, not while FocusGuard is being updated or removed.</summary>
    public void Look(DateTimeOffset now, long ticks)
    {
        if ((!_policyChanged && ticks - _lastLook <= Minute) || _runtime.InMaintenance(now)) return;
        _policyChanged = false;
        _lastLook = ticks;
        LookNow(ticks);
    }

    /// <summary>Windows says it refused to start this program. If it is one of FocusGuard's own, the parent is told, whatever the rules look like.</summary>
    public void StartRefused(string path)
    {
        if (!IsOwn(path)) return;
        _policyChanged = true;
        _runtime.Alert("own-programs-start-refused", AppRulesWords.OwnRefusedTitle, AppRulesWords.OwnStartRefused(Path.GetFileName(path)), TimeSpan.FromHours(24));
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
    private void LookNow(long ticks)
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
            if (!_ownRefused) _log.LogWarning("App rules on this PC refuse FocusCollie's own programs ({Count} rules)", refusing.Count);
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
                else _log.LogWarning("App rules that refused FocusCollie's own programs were removed: {Count} found, {InPolicy} of them in the PC's own policy", refusing.Count, fromPolicy);
                // Said only once they are seen to be gone. Windows may be writing its rules afresh at this moment: a read then
                // can come back empty, or still show them for a moment. So they are read up to five times, a second apart,
                // until two reads in a row are without them.
                bool StillThere(List<(string Kind, string Id, string Xml)> read) => read.Any(r => refusing.Any(gone => gone.Kind == r.Kind && gone.Id == r.Id));
                var without = 0;
                var othersSeen = false;
                for (var read = 0; read < 5 && without < 2; read++)
                {
                    if (read > 0) Thread.Sleep(1000);
                    var after = AppRulesWindows.LocalRules(out _);
                    without = StillThere(after) ? 0 : without + 1;
                    othersSeen |= after.Any(r => !refusing.Any(gone => gone.Kind == r.Kind && gone.Id == r.Id));
                }
                if (without >= 2)
                {
                    _ownRefused = false;
                    // The other rules were never touched: they count as left if they were there before or are there now.
                    var othersLeft = rules.Count > refusing.Count || othersSeen;
                    var words = AppRulesWords.OwnRemoved(refusing.Count, forGood, othersLeft);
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
}

/// <summary>
/// In the guard service: does the main service's looking for it while the main service isn't running.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class OwnProgramRulesStandIn : BackgroundService
{
    private readonly OwnProgramRules _own;
    private readonly ServiceRoles _role;
    private readonly ILogger<OwnProgramRulesStandIn> _log;

    public OwnProgramRulesStandIn(LimiterRuntime runtime, ServiceRoles role, ILogger<OwnProgramRulesStandIn> log)
    {
        _own = new OwnProgramRules(runtime, log);
        _role = role;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _own.Watch();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        var lastLogged = long.MinValue / 2;
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var main = new System.ServiceProcess.ServiceController(_role.PartnerServiceName);
                if (main.Status != System.ServiceProcess.ServiceControllerStatus.Running) _own.Look(TrustedClock.Now, Environment.TickCount64);
            }
            catch (Exception ex)
            {
                // Whatever it is, the guard service must stay up: this is when it is alone.
                if (Environment.TickCount64 - lastLogged > 60_000)
                {
                    lastLogged = Environment.TickCount64;
                    _log.LogWarning(ex, "A look at this PC's app rules failed");
                }
            }
        }
    }
}
