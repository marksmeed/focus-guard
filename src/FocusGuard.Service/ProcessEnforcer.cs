using System.Diagnostics;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Once a second, checks every program running in a signed-in user's session and closes the ones the rules
/// don't allow right now. Re-checking running programs (not just new ones) means a game closes when its
/// allowed time ends or homework mode starts.
/// </summary>
public sealed class ProcessEnforcer : BackgroundService
{
    private static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RepeatLogWindow = TimeSpan.FromSeconds(30);
    /// <summary>An app allowed this recently was open when its time ended. One opened when it isn't allowed never was.</summary>
    private static readonly TimeSpan JustAllowed = TimeSpan.FromSeconds(10);

    private readonly LimiterRuntime _runtime;
    private readonly ILogger<ProcessEnforcer> _log;
    private readonly SystemFolders _folders = ProgramFiles.Folders;

    /// <summary>
    /// A program in the Windows folder that a person put there. The parent hears about it.
    /// </summary>
    private void NoteIfPlacedInWindows(string path)
    {
        if (!InWindowsFolder(path)) return;
        if (!ProgramFiles.PlacedByPerson(path) || PcHelpers.IsDriverPart(ProgramFiles.FactsFor(path))) return;
        // Told about once per file (as it is now), not again after every restart.
        if (!_runtime.FirstTimeFor("windows-folder", path)) return;
        _runtime.Alert("windows-folder|" + path, GetDisplayName(path) ?? Path.GetFileNameWithoutExtension(path),
                $"Running from the Windows folder, where it was put by a person, not by Windows: {path}", TimeSpan.FromDays(30));
    }

    private static bool InWindowsFolder(string path) =>
        path.StartsWith(ProgramFiles.Folders.Windows.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether to leave a program on no list open: one the PC needs, or a WebView2 (a web browser other programs show
    /// inside themselves) that belongs to a program that may be open.
    /// </summary>
    private bool LeaveOpen(int processId, string path, RuleEngine engine, LimiterConfig config, DateTimeOffset now)
    {
        if (!PcHelpers.IsWebView(path)) return ProgramFiles.StaysOpen(processId, path);
        // Some apps bring their own copy, so it can be in any folder, but Microsoft must have signed it. Files that are part
        // of Windows can be signed in a separate catalogue instead, so there it must be one that no person put there.
        if (InWindowsFolder(path) ? ProgramFiles.PlacedByPerson(path)
                : !Signers.IsBy(ProgramFiles.Publisher(path), "Microsoft Corporation")) return false;
        return ProgramFiles.AllowedWebViewHost(processId, host =>
        {
            // FocusGuard's own window for signing in to a homework website, which opens nothing else, and the hidden one that
            // takes a picture of a website for a parent. Only while they are in use.
            if (PcHelpers.IsOwnWebViewHost(host, ProgramFiles.Folders))
            {
                var words = NativeMethods.CommandLineParts(ProgramFiles.FirstPart(processId, PcHelpers.IsWebView));
                return ChildHomework.IsOwnBrowser(words, ChildHomework.ReadStamps(config, HomeworkProviders.Current)) || SitePreviews.IsOwnBrowser(words, _runtime.Previews.InUse(now));
            }
            var app = ProgramFiles.AppFor(host, config);
            return engine.MatchApp(app) is not null ? engine.EvaluateApp(app, now).Allowed : config.Learning is not null && KnownToBeNeeded(host);
        }) is not null;
    }

    private readonly Dictionary<int, (DateTime Started, long At)> _webViews = new();

    private bool NoteWebView(int processId, string path)
    {
        if (PcHelpers.IsWebView(path) && NativeMethods.GetProcessStart(processId) is { } started) _webViews[processId] = (started, Environment.TickCount64);
        return true;
    }

    /// <summary>
    /// A WebView2 that could be open until a moment ago. The program it belongs to closes it by itself, and its parts can go a
    /// little later than the first one, or than the program: closing them then would only show the child a message about it.
    /// </summary>
    private bool IsClosingWebView(int processId) =>
        _webViews.TryGetValue(processId, out var known) && Environment.TickCount64 - known.At < 15_000 && NativeMethods.GetProcessStart(processId) == known.Started;

    /// <summary>Remembered for a while for this very file, because it's asked at every look.</summary>
    private bool KnownToBeNeeded(string path)
    {
        var stamp = ProgramFiles.KeyFor(path);
        if (_needed.TryGetValue(path, out var known) && Equals(known.Stamp, stamp) && Environment.TickCount64 - known.At < 60_000) return known.Needed;
        var needed = _runtime.GuideLeavesOpen(path, ProgramFiles.OwnName(path));
        _needed[path] = (stamp, Environment.TickCount64, needed);
        return needed;
    }

    private readonly Dictionary<string, (object? Stamp, long At, bool Needed)> _needed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// True when a web part of an app was started by that app. Remembered, because the app can close first and its parts
    /// a moment later.
    /// </summary>
    private bool StartedByItsApp(int processId, Rule rule, RuleEngine engine, LimiterConfig config)
    {
        if (NativeMethods.GetProcessStart(processId) is not { } started) return false;
        if (_webParts.TryGetValue(processId, out var known) && known == started) return true;
        if (ProgramFiles.Starter(processId, IsWebPart) is not var (_, starter) || engine.MatchApp(ProgramFiles.AppFor(starter, config))?.Id != rule.Id) return false;
        _webParts[processId] = started;
        return true;
    }

    /// <summary>The rule of the app a crash helper or updater goes with. Remembered for a minute, because it's asked at every look.</summary>
    private Rule? AppRuleFor(string path, RuleEngine engine, LimiterConfig config)
    {
        var stamp = ProgramFiles.KeyFor(path);
        if (_partOf.TryGetValue(path, out var known) && Equals(known.Stamp, stamp) && ReferenceEquals(known.Config, config) && Environment.TickCount64 - known.At < 60_000) return known.App;
        var app = ProgramFiles.AppRuleForPart(path, engine, config);
        if (!ProgramFiles.Unchanged(path)) return null; // Another file took its place: judged at the next look.
        if (_partOf.Count > 1000) _partOf.Clear();
        _partOf[path] = (stamp, config, Environment.TickCount64, app);
        return app;
    }

    private readonly Dictionary<string, (object? Stamp, LimiterConfig Config, long At, Rule? App)> _partOf = new(StringComparer.OrdinalIgnoreCase);

    private static bool IsWebPart(string path) => PcHelpers.IsWebPart(path, ProgramFiles.FactsFor(path).Details);

    private readonly Dictionary<int, DateTime> _webParts = new();
    private readonly Dictionary<string, string?> _nameCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _lastLogged = new(StringComparer.OrdinalIgnoreCase);
    private readonly RunningFiles _files = new();
    private readonly GraceTracker _grace = new();
    /// <summary>When each running app was last seen allowed, by its rule.</summary>
    private readonly Dictionary<string, DateTimeOffset> _allowedAt = new(StringComparer.OrdinalIgnoreCase);
    private readonly QuietStart _quiet = new();
    private static readonly string Desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
    /// <summary>Runs Windows' own services, the Task Scheduler among them.</summary>
    private static readonly string ServiceHost = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "svchost.exe");
    private DateTimeOffset _lastScan = DateTimeOffset.MinValue;

    /// <summary>Has Windows refuse to start again what is closed here. Null where there is no such thing.</summary>
    private readonly AppRulesService? _appRules;

    public ProcessEnforcer(LimiterRuntime runtime, ILogger<ProcessEnforcer> log, IServiceProvider services)
    {
        _runtime = runtime;
        _log = log;
        _appRules = OperatingSystem.IsWindows() ? services.GetService<AppRulesService>() : null;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _log.LogInformation("FocusCollie enforcer started");
        try { _runtime.TellDevelopersApart(); }
        catch (Exception ex) { _log.LogError(ex, "Could not check who made the programs that are left open"); }
        using var timer = new PeriodicTimer(ScanInterval);
        do
        {
            try
            {
                Scan();
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Scan failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private void Scan()
    {
        _runtime.ReloadIfChanged();
        var now = TrustedClock.Now;
        _grace.NoGraceUntil = _runtime.NoGraceUntil;
        if (_runtime.InMaintenance(now)) { _lastScan = DateTimeOffset.MinValue; _runtime.SetStuckSessions(Empty, EmptyClose); return; }
        _refusedNow.Clear();
        _stuckNow.Clear();
        _closeNow.Clear();

        using var look = ProgramFiles.StartLook();
        var engine = _runtime.CreateEngine(now);
        var config = _runtime.Config;
        _blockingOn = config.Enabled; // Blocking off: nothing is closed, so nothing is stuck (PD5).
        var sessionLimited = new Dictionary<int, bool>();
        var signedInAt = new Dictionary<int, DateTime?>();
        var parents = new Lazy<Dictionary<int, int>>(ProgramFiles.ParentIds);
        var self = Environment.ProcessId;
        var running = new HashSet<int>();
        var closingSoon = new Dictionary<string, ClosingSoon>(StringComparer.OrdinalIgnoreCase);
        var untilCache = new Dictionary<string, (DateTimeOffset At, bool Limit)?>();
        var notice = ClosingNotice.Time(config);
        var groupsInUse = new HashSet<string>();
        var groupsOpen = new HashSet<string>();

        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                running.Add(process.Id);
                if (process.SessionId == 0 || process.Id == self) continue; // Session 0 is services, not people.

                if (!sessionLimited.TryGetValue(process.SessionId, out var limited))
                {
                    limited = _runtime.IsSessionLimited(process.SessionId) == true;
                    sessionLimited[process.SessionId] = limited;
                }
                if (!limited) continue;

                var path = NativeMethods.GetProcessPath(process.Id);
                if (path is null) continue;
                var app = new AppInfo(path);
                Rule? rule = null;
                var leftOpen = false;
                ProgramFiles.KeyFor(path); // Noted before looking at whose file it is, so a change after this shows.
                var answer = NativeMethods.RunsFrom(process.Id, path, out var stamp);
                if (answer == OwnFile.Yes)
                {
                    app = ProgramFiles.AppFor(path, config);
                    var essential = Essentials.IsEssential(path, _folders, ProgramFiles.IsOneDrive);
                    if (essential) NoteIfPlacedInWindows(path);
                    // Before any rule or mode: closing antivirus would leave the PC unprotected. Setup asks for the parent PIN itself.
                    leftOpen = essential || ProgramFiles.IsSecuritySoftware(path) || ProgramFiles.IsOwnSetup(path);
                    rule = leftOpen ? null : engine.MatchApp(app);
                    leftOpen = leftOpen || (rule is null && (LeaveOpen(process.Id, path, engine, config, now) ? NoteWebView(process.Id, path) : IsClosingWebView(process.Id)));
                    // While learning, the ones that are never closed are listed too, so a parent can see what they do.
                    if (leftOpen && !essential && config.Learning is not null && !PcHelpers.IsWebView(path) && !ProgramFiles.IsOwnSetup(path))
                        _runtime.ObserveApp(process.Id, path, null, Group.Always, now, ProgramFiles.OwnName(path), keptOpen: true);
                    // What was read only counts if it was read from this program's own file.
                    if (!ProgramFiles.IsWhatWasRead(path, stamp)) answer = OwnFile.NotConfirmed;
                }
                if (answer == OwnFile.NotConfirmed && _files.Wait(process.Id)) continue; // Perhaps in the middle of an update.
                var ownFile = answer == OwnFile.Yes;
                if (ownFile)
                {
                    _files.Note(process.Id, app, leftOpen, NativeMethods.GetProcessStart);
                    if (leftOpen)
                    {
                        _quiet.NoteOpen(process.Id);
                        continue;
                    }
                }
                else
                {
                    var judged = _files.Judge(process.Id, path, NativeMethods.GetProcessStart(process.Id));
                    if (judged.Unknown)
                        _runtime.Alert("moved-file|" + path, Path.GetFileNameWithoutExtension(path),
                            $"It is running, but its file was moved or can't be read, so FocusCollie can't tell what it is: {path}");
                    if (judged.LeftOpen)
                    {
                        _quiet.NoteOpen(process.Id);
                        continue;
                    }
                    app = judged.App;
                    rule = RunningFiles.RuleFor(judged, engine);
                }
                if (rule is null && ownFile && _runtime.TryAutoSort(path, ProgramFiles.OwnName(path), now))
                {
                    // A new game, video or social app was just put in its group: use the new rules straight away.
                    engine = _runtime.CreateEngine(now);
                    config = _runtime.Config;
                    untilCache.Clear();
                    // The new rule may ask for the maker or fingerprint, which weren't needed before.
                    app = ProgramFiles.AppFor(path, config);
                    if (!ProgramFiles.Unchanged(path)) continue; // Another file took its place: judged at the next look.
                    _files.Note(process.Id, app, false, NativeMethods.GetProcessStart);
                    rule = engine.MatchApp(app);
                }
                // A parent is uninstalling an app: closing its uninstaller would leave that half done.
                if (_runtime.Uninstalling.On && _runtime.Uninstalling.Covers(process.Id, path, rule is null, NativeMethods.GetProcessStart(process.Id),
                        () => parents.Value.TryGetValue(process.Id, out var parent) ? parent : null, NativeMethods.GetProcessStart, now))
                {
                    _quiet.NoteOpen(process.Id);
                    continue;
                }
                var appRuleOfPart = rule is null && ownFile ? AppRuleFor(path, engine, config) : null;
                _runtime.ObserveApp(process.Id, path, rule, rule?.Group ?? config.DefaultGroup, now, ProgramFiles.OwnName(path), partOf: appRuleOfPart?.Id);

                var outsideHours = _runtime.CannotLock(process.SessionId);
                var judge = outsideHours ? _runtime.CreateStrictEngine(now) : engine;
                Decision decision;
                var judgedAsPart = false;
                if (rule is { WithHelpers: true } appRule && IsWebPart(path))
                {
                    (rule, decision) = judge.EvaluatePart(appRule, now, RuleEngine.UnlistedAppId(path), () => StartedByItsApp(process.Id, appRule, engine, config));
                    judgedAsPart = true;
                }
                else decision = judge.Evaluate(rule, now, rule is null ? RuleEngine.UnlistedAppId(path) : null);
                // Windows is asked not to start it again only when its own rule, judged the usual way, is what closes it:
                // that is the same question that takes it off Windows' list again.
                var refuse = ownFile && !outsideHours && !judgedAsPart ? rule?.Id : null;
                // A crash helper or updater may be open whenever its app may. It doesn't use up the app's daily time.
                if (!decision.Allowed && appRuleOfPart is not null && judge.Evaluate(appRuleOfPart, now).Allowed)
                {
                    _quiet.NoteOpen(process.Id);
                    continue;
                }
                if (outsideHours) decision = decision with { Reason = "Outside the account hours" };
                var unlistedId = rule is null ? RuleEngine.UnlistedAppId(path) : null;
                var toAllow = outsideHours ? PcHours.RuleId : judgedAsPart && rule is null ? ClosedItems.NotSure : null;
                if (!config.Enabled)
                {
                    _quiet.NoteOpen(process.Id);
                    // While blocking is off nothing closes. For apps the parent has listed, say what would happen, so it is
                    // clear why a blocked app still opens. Unlisted apps stay quiet or this would never stop.
                    if (!decision.Allowed && rule is not null) NoteWouldBlock(rule, decision, now);
                    continue;
                }
                // While learning, homework mode closes apps on no list, but not the ones FocusGuard knows the PC needs. No warning either.
                if (rule is null && ownFile && !outsideHours && config.Learning is not null && KnownToBeNeeded(path))
                {
                    _quiet.NoteOpen(process.Id);
                    continue;
                }
                if (decision.Allowed)
                {
                    _quiet.NoteOpen(process.Id);
                    if (engine.GroupUsingTime(rule, now) is { } usingGroup) groupsInUse.Add(usingGroup.Id);
                    if (engine.GroupOpen(rule) is { } openGroup) groupsOpen.Add(openGroup.Id);
                    _allowedAt[rule?.Id ?? unlistedId!] = now;
                    NoteClosingSoon(engine, rule, path, now, notice, untilCache, closingSoon);
                    continue;
                }

                // Nobody opens these themselves, so there is nothing to explain.
                if (ownFile && ProgramFiles.IsAppPart(path) && _quiet.AppliesToPart(OriginOf(process.Id, parents.Value)))
                {
                    Close(process, app, decision, now, quiet: true, toAllow: toAllow);
                    continue;
                }

                // Programs that start by themselves are closed without a countdown or a message.
                if (!signedInAt.TryGetValue(process.SessionId, out var signedIn))
                    signedInAt[process.SessionId] = signedIn = NativeMethods.GetSignInTime(process.SessionId);
                if (_quiet.Applies(process.Id, p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase) ? rule is not null : engine.MatchApp(ProgramFiles.AppFor(p, config)) is not null,
                        signedIn, DateTime.UtcNow, () => OriginOf(process.Id, parents.Value)))
                {
                    Close(process, app, decision, now, quiet: true, refuse: refuse, toAllow: toAllow);
                    continue;
                }

                // Warn first: a short on-screen countdown in which the child can ask for more time, then close.
                var ruleId = rule?.Id ?? unlistedId!;
                // Apps on no list share one countdown allowance, so copies of a program under new names or folders get no extra time.
                var graceKey = rule is null ? RuleEngine.UnlistedRuleId : ruleId;
                var name = rule?.Name is { Length: > 0 } n ? n : GetDisplayName(path) ?? Path.GetFileNameWithoutExtension(path);
                if (_runtime.WantsCloseNow(ruleId, name, now)) _grace.EndNow(graceKey, now);
                // A program already being refused its close mustn't get a fresh countdown, or the count (and the cover) would
                // drop for those seconds and start over (SC4). Keep trying to close it.
                var wasAllowed = _allowedAt.TryGetValue(ruleId, out var allowedAt) && now - allowedAt <= JustAllowed;
                if (!_refusedLast.Contains(process.Id) && _grace.Check(graceKey, now, _runtime.LatestRequestAt(ruleId), wasAllowed ? notice : null) is { } closeAt)
                {
                    closingSoon[ruleId + "|" + name] = new ClosingSoon(ruleId, name, closeAt, decision.Reason, Grace: true);
                    continue;
                }
                Close(process, app, decision, now, refuse: refuse, toAllow: toAllow);
            }
        }
        // Count the time since the last scan (capped, so sleep or a paused service doesn't count) towards each
        // group with an app open in its allowed time. Several apps in one group count once.
        var elapsed = _lastScan == DateTimeOffset.MinValue ? 0 : (int)Math.Round(Math.Clamp((now - _lastScan).TotalSeconds, 0, 5));
        _lastScan = now;
        groupsInUse.UnionWith(_runtime.SiteGroupsInUse(now)); // A website and an app in one group share its daily limit.
        groupsOpen.UnionWith(_runtime.SiteGroupsOpen(now));
        if (config.Enabled) _runtime.AddUsage(groupsInUse, groupsOpen, elapsed, now);
        _grace.EndScan(now);
        foreach (var id in _allowedAt.Where(a => now - a.Value > JustAllowed).Select(a => a.Key).ToList()) _allowedAt.Remove(id);
        _files.KeepOnly(running);
        _quiet.KeepOnly(running);
        _refusals.KeepOnly(_refusedNow); // Anything not refused this scan (allowed, closed, or gone) starts afresh.
        TellRefused();
        _refusedLast.Clear();
        _refusedLast.UnionWith(_refusedNow); // Remember for next scan, so a refusing app skips the grace countdown.
        // Fresh snapshots: the runtime keeps these until the next scan, so they mustn't be the dictionaries we reuse.
        _runtime.SetStuckSessions(new Dictionary<int, LimiterRuntime.StuckSession>(_stuckNow),
            _closeNow.ToDictionary(p => p.Key, p => p.Value.ToList()));
        foreach (var id in _webParts.Keys.Where(k => !running.Contains(k)).ToList()) _webParts.Remove(id);
        foreach (var id in _webViews.Keys.Where(k => !running.Contains(k)).ToList()) _webViews.Remove(id);
        _runtime.EndScan(running, now);
        _runtime.SetClosingSoon(closingSoon.Values.OrderBy(c => c.At).ToList());
        NoteOpeners(running, parents);
    }

    private readonly HashSet<int> _openerNoted = new();

    /// <summary>Looks once at what started each program, services too. A few at a time, so that closing apps never waits for it.</summary>
    private void NoteOpeners(HashSet<int> running, Lazy<Dictionary<int, int>> parents)
    {
        _openerNoted.IntersectWith(running);
        foreach (var id in running.Where(id => !_openerNoted.Contains(id)).Take(20).ToList())
        {
            _openerNoted.Add(id);
            try { ProgramFiles.NoteOpener(id, parents.Value); }
            catch (Exception ex) { _log.LogDebug(ex, "Could not see what started a program"); }
        }
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        _runtime.FlushUsage();
        return base.StopAsync(cancellationToken);
    }

    /// <summary>If this running app's permission ends within the warning time, note it so the tray can warn.</summary>
    private void NoteClosingSoon(RuleEngine engine, Rule? rule, string path, DateTimeOffset now, TimeSpan notice,
        Dictionary<string, (DateTimeOffset At, bool Limit)?> cache, Dictionary<string, ClosingSoon> closingSoon)
    {
        var ruleId = rule?.Id ?? RuleEngine.UnlistedAppId(path);
        if (!cache.TryGetValue(ruleId, out var until))
            cache[ruleId] = until = engine.EndsSoon(rule, now, notice, rule is null ? ruleId : null);
        if (until is not var (at, limit)) return;

        var name = rule?.Name is { Length: > 0 } n ? n : GetDisplayName(path) ?? Path.GetFileNameWithoutExtension(path);
        closingSoon[ruleId + "|" + name] = new ClosingSoon(ruleId, name, at, Limit: limit);
    }

    private readonly CloseRefusals _refusals = new();
    /// <summary>Apps that couldn't be closed in this scan, for one look at why.</summary>
    private readonly List<(string Name, string RuleId, int Error)> _toTell = new();

    /// <summary>Tells the parent about them together. In the background: Windows' logs can take a while to read, and other apps still need closing.</summary>
    private void TellRefused()
    {
        if (_toTell.Count == 0) return;
        var apps = _toTell.ToList();
        _toTell.Clear();
        _ = Task.Run(() =>
        {
            var why = _runtime.WhyStopped();
            foreach (var (name, ruleId, error) in apps) _runtime.Alert("cant-close|" + name, name, AppReport.CannotCloseAlert(why, error), TimeSpan.FromHours(1), ruleId);
        });
    }

    /// <summary>Process ids whose close was refused this scan, so the count only grows while refusals come in a row.</summary>
    private readonly HashSet<int> _refusedNow = new();
    /// <summary>Last scan's refused ids: a program already being refused skips the grace countdown (SC4).</summary>
    private readonly HashSet<int> _refusedLast = new();

    /// <summary>
    /// Notes a program FocusGuard was stopped from closing: in Activity after a few refused tries, and on the parent's phone
    /// if the tries keep coming, because another program is stopping the close. For a program nobody could close (one Windows
    /// protects, or one already ending) the Activity note still goes, but not the phone alert, since that is nobody's doing.
    /// </summary>
    private CloseRefusals.Refusal NoteRefused(int processId, string name, string ruleId, DateTimeOffset now, bool canAlert, int error)
    {
        var refusal = _refusals.Refused(processId, name, now, canAlert);
        if (refusal.Note) _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Blocked, name, AppReport.CouldNotClose) { RuleId = ruleId });
        if (refusal.Alert) _toTell.Add((name, ruleId, error));
        return refusal;
    }

    /// <summary>Sessions with a blocked app stuck open this scan, and the apps to ask the tray to close normally. Rebuilt each scan.</summary>
    private readonly Dictionary<int, LimiterRuntime.StuckSession> _stuckNow = new();
    private readonly Dictionary<int, List<CloseNormally>> _closeNow = new();
    private bool _blockingOn;
    private static readonly Dictionary<int, LimiterRuntime.StuckSession> Empty = new();
    private static readonly Dictionary<int, List<CloseNormally>> EmptyClose = new();

#if DEBUG
    /// <summary>DEBUG only: an app named here has its close counted as refused, so a test PC can exercise the cover. Never in a released build.</summary>
    private static readonly string? FakeUnclosable = Environment.GetEnvironmentVariable("FOCUSGUARD_TEST_UNCLOSABLE");
#endif

    /// <summary>The app a program belongs to and what started it, from this scan's list of what started what.</summary>
    private static Origin? OriginOf(int processId, IReadOnlyDictionary<int, int> parents) =>
        Origin.Of(processId, id => parents.TryGetValue(id, out var parent) && NativeMethods.GetProcessStart(id) is { } started
            ? new RunningProgram(parent, started, NativeMethods.GetProcessPath(id)) : null, Desktop, ServiceHost);

    /// <param name="toAllow">What a parent would have to allow, when that isn't the app's own rule.</param>
    private void Close(Process process, AppInfo app, Decision decision, DateTimeOffset now, bool quiet = false, string? refuse = null, string? toAllow = null)
    {
        var name = decision.Rule?.Name is { Length: > 0 } n ? n : Path.GetFileNameWithoutExtension(app.ExeName);
        var ruleId = decision.Rule?.Id ?? RuleEngine.UnlistedAppId(app.FullPath);
        // Before closing, so it counts even when something stops the close.
        // A program that runs as part of a package from the Store is judged by Windows another way, wherever its file is,
        // so it isn't handed over.
        if (refuse is not null && _appRules is not null && OperatingSystem.IsWindows() && NativeMethods.PackageOfProcess(process.Id) is null)
            _appRules.Closed(app.FullPath, refuse, name, NativeMethods.GetSessionUserSid(process.SessionId), process.Id, NativeMethods.GetProcessStart(process.Id)?.ToUniversalTime());
        try
        {
#if DEBUG
            if (!quiet && FakeUnclosable is { Length: > 0 } fake && name.Equals(fake, StringComparison.OrdinalIgnoreCase))
                throw new System.ComponentModel.Win32Exception(5); // Pretend Windows refused, so a test PC can exercise the cover.
#endif
            process.Kill();
        }
        catch (InvalidOperationException)
        {
            return; // Already exited.
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            // Still noted in Activity, but only alert the parent when it's something that could be closed: not one Windows
            // protects, nor one already ending, since a refused close for those is nobody getting round FocusGuard.
            _refusedNow.Add(process.Id);
            var canClose = !NativeMethods.CannotBeClosedByAnyone(process.Id);
            var refusal = NoteRefused(process.Id, name, toAllow ?? ruleId, now, canAlert: canClose, ex.NativeErrorCode);
            // Asking the app to close its own window can work even while something else is stopping FocusGuard from closing
            // it, so have the tray in that session try it. Only for an app that could be closed, and never a quiet helper.
            if (!quiet && canClose && _blockingOn)
            {
                if (NativeMethods.GetProcessStart(process.Id) is { } started)
                    (_closeNow.TryGetValue(process.SessionId, out var list) ? list : _closeNow[process.SessionId] = new())
                        .Add(new CloseNormally(process.Id, started.ToFileTimeUtc(), name, _refusals.ClosePhase(process.Id)));
                // Once it has refused long enough, cover that person's screen so the blocked app can't just be kept open.
                if (refusal.Cover && !_stuckNow.ContainsKey(process.SessionId))
                    _stuckNow[process.SessionId] = new LimiterRuntime.StuckSession(name, ruleId, Environment.TickCount64);
            }
            return; // Windows refused; try again next scan.
        }

        if (_lastLogged.TryGetValue(name, out var last) && now - last < RepeatLogWindow) return;
        _lastLogged[name] = now;

        _runtime.RecordBlock(new BlockEvent(now, name, decision.Reason, decision.NextAllowedAt, ruleId) { Quiet = quiet });
        _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Blocked, name, decision.Reason) { RuleId = toAllow ?? ruleId });
        _log.LogInformation("Closed {Name} ({Path}): {Reason}", name, app.FullPath, decision.Reason);
    }

    /// <summary>The name a program gives itself in its file details, e.g. "Google Chrome" for chrome.exe.</summary>
    private void NoteWouldBlock(Rule rule, Decision decision, DateTimeOffset now)
    {
        var key = "setup:" + rule.Id;
        if (_lastLogged.TryGetValue(key, out var last) && now - last < TimeSpan.FromMinutes(10)) return;
        _lastLogged[key] = now;
        _runtime.RecordBlock(new BlockEvent(now, rule.Name,
            $"Blocking is off, so it was left open. Once blocking is on it will be closed ({decision.Reason.ToLowerInvariant()})", null));
    }

    /// <summary>Only to show. The last one is kept for a program whose file was moved while it runs.</summary>
    private string? GetDisplayName(string path) =>
        ProgramFiles.ShownName(path) is { } name ? _nameCache[path] = name : _nameCache.GetValueOrDefault(path);
}
