using System.Diagnostics;
using System.Security.Cryptography.X509Certificates;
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
    private static readonly TimeSpan WarningTime = TimeSpan.FromMinutes(5);

    private readonly LimiterRuntime _runtime;
    private readonly ILogger<ProcessEnforcer> _log;
    private readonly SystemFolders _folders = ProgramFiles.Folders;
    private readonly Dictionary<string, bool> _microsoftCache = new(StringComparer.OrdinalIgnoreCase);

    private bool IsSignedByMicrosoftCached(string path)
    {
        var key = FileKey(path);
        if (_microsoftCache.Count > 5000) _microsoftCache.Clear();
        if (!_microsoftCache.TryGetValue(key, out var ok)) _microsoftCache[key] = ok = NativeMethods.IsSignedByMicrosoft(path);
        return ok;
    }

    /// <summary>
    /// A program in the Windows folder that a person put there. The parent hears about it.
    /// </summary>
    private void NoteIfPlacedInWindows(string path)
    {
        if (!InWindowsFolder(path)) return;
        if (ProgramFiles.PlacedByPerson(path))
            _runtime.Alert("windows-folder|" + path, GetDisplayName(path) ?? Path.GetFileNameWithoutExtension(path),
                $"Running from the Windows folder, where it was put by a person, not by Windows: {path}", TimeSpan.FromDays(30));
    }

    private static bool InWindowsFolder(string path) =>
        path.StartsWith(ProgramFiles.Folders.Windows.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether to leave a program on no list open: one the PC needs, or a WebView2 (a web browser other programs show
    /// inside themselves) that belongs to a program that may be open.
    /// </summary>
    private static bool LeaveOpen(int processId, string path, RuleEngine engine, DateTimeOffset now)
    {
        if (!PcHelpers.IsWebView(path)) return ProgramFiles.IsHelper(processId, path);
        // Some apps bring their own copy, so it can be in any folder, but Microsoft must have signed it. Files that are part
        // of Windows can be signed in a separate catalogue instead, so there it must be one that no person put there.
        if (InWindowsFolder(path) ? ProgramFiles.PlacedByPerson(path)
                : !Signers.IsBy(ProgramFiles.FactsFor(path).Publisher, "Microsoft Corporation")) return false;
        return ProgramFiles.AllowedWebViewHost(processId, host =>
        {
            var app = new AppInfo(host, ProgramFiles.FactsFor(host).Publisher);
            return engine.MatchApp(app) is not null && engine.EvaluateApp(app, now).Allowed;
        }) is not null;
    }

    /// <summary>A cache key that changes when the file is replaced: its path, size and last change time.</summary>
    private static string FileKey(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return $"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{info.CreationTimeUtc.Ticks}";
        }
        catch
        {
            return path + "|?";
        }
    }
    private readonly Dictionary<string, string?> _publisherCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _nameCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _lastLogged = new(StringComparer.OrdinalIgnoreCase);
    private readonly GraceTracker _grace = new();
    private DateTimeOffset _lastScan = DateTimeOffset.MinValue;

    public ProcessEnforcer(LimiterRuntime runtime, ILogger<ProcessEnforcer> log)
    {
        _runtime = runtime;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _log.LogInformation("FocusGuard enforcer started");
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
        if (_runtime.InMaintenance(now)) { _lastScan = DateTimeOffset.MinValue; return; }

        var engine = _runtime.CreateEngine(now);
        var config = _runtime.Config;
        var needPublisher = config.Rules.Any(r => r.Publishers.Count > 0 || r.SignedBy.Count > 0);
        var sessionLimited = new Dictionary<int, bool>();
        var self = Environment.ProcessId;
        var running = new HashSet<int>();
        var closingSoon = new Dictionary<string, ClosingSoon>(StringComparer.OrdinalIgnoreCase);
        var untilCache = new Dictionary<string, DateTimeOffset?>();
        var groupsInUse = new HashSet<string>();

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
                if (Essentials.IsEssential(path, _folders, IsSignedByMicrosoftCached))
                {
                    NoteIfPlacedInWindows(path);
                    continue;
                }

                // Before any rule or mode: closing antivirus would leave the PC unprotected.
                if (ProgramFiles.IsSecuritySoftware(path)) continue;

                var app = new AppInfo(path, needPublisher ? GetPublisher(path) : null);
                var rule = engine.MatchApp(app);
                if (rule is null)
                {
                    if (LeaveOpen(process.Id, path, engine, now)) continue;
                }
                if (rule is null && _runtime.TryAutoSort(path, GetDisplayName(path), now))
                {
                    // A new game, video or social app was just put in its group: use the new rules straight away.
                    engine = _runtime.CreateEngine(now);
                    config = _runtime.Config;
                    untilCache.Clear();
                    rule = engine.MatchApp(app);
                }
                _runtime.ObserveApp(process.Id, path, rule, rule?.Group ?? config.DefaultGroup, now, GetDisplayName(path));

                var unlistedId = rule is null ? RuleEngine.UnlistedAppId(path) : null;
                var decision = engine.Evaluate(rule, now, unlistedId);
                if (!config.Enabled)
                {
                    // Setup mode closes nothing. For apps the parent has listed, say what would happen, so it is
                    // clear why a blocked app still opens. Unlisted apps stay quiet or this would never stop.
                    if (!decision.Allowed && rule is not null) NoteWouldBlock(rule, decision, now);
                    continue;
                }
                if (decision.Allowed)
                {
                    if (engine.GroupUsingTime(rule, now) is { } usingGroup) groupsInUse.Add(usingGroup.Id);
                    NoteClosingSoon(engine, rule, path, now, untilCache, closingSoon);
                    continue;
                }

                // Warn first: a short on-screen countdown in which the child can ask for more time, then close.
                var ruleId = rule?.Id ?? unlistedId!;
                // Apps on no list share one countdown allowance, so copies of a program under new names or folders get no extra time.
                var graceKey = rule is null ? RuleEngine.UnlistedRuleId : ruleId;
                var name = rule?.Name is { Length: > 0 } n ? n : GetDisplayName(path) ?? Path.GetFileNameWithoutExtension(path);
                if (_runtime.WantsCloseNow(ruleId, name, now)) _grace.EndNow(graceKey, now);
                if (_grace.Check(graceKey, now, _runtime.LatestRequestAt(ruleId)) is { } closeAt)
                {
                    closingSoon[ruleId + "|" + name] = new ClosingSoon(ruleId, name, closeAt, decision.Reason, Grace: true);
                    continue;
                }
                Close(process, app, decision, now);
            }
        }
        // Count the time since the last scan (capped, so sleep or a paused service doesn't count) towards each
        // group with an app open in its allowed time. Several apps in one group count once.
        var elapsed = _lastScan == DateTimeOffset.MinValue ? 0 : (int)Math.Round(Math.Clamp((now - _lastScan).TotalSeconds, 0, 5));
        _lastScan = now;
        groupsInUse.UnionWith(_runtime.SiteGroupsInUse(now)); // A website and an app in one group share its daily limit.
        if (config.Enabled) _runtime.AddUsage(groupsInUse, elapsed, now);
        _grace.EndScan(now);
        _runtime.EndScan(running, now);
        _runtime.SetClosingSoon(closingSoon.Values.OrderBy(c => c.At).ToList());
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        _runtime.FlushUsage();
        return base.StopAsync(cancellationToken);
    }

    /// <summary>If this running app's permission ends within the warning time, note it so the tray can warn.</summary>
    private void NoteClosingSoon(RuleEngine engine, Rule? rule, string path, DateTimeOffset now,
        Dictionary<string, DateTimeOffset?> cache, Dictionary<string, ClosingSoon> closingSoon)
    {
        var ruleId = rule?.Id ?? RuleEngine.UnlistedAppId(path);
        if (!cache.TryGetValue(ruleId, out var until))
            cache[ruleId] = until = engine.AllowedUntil(rule, now, WarningTime, rule is null ? ruleId : null);
        if (until is not { } at) return;

        var name = rule?.Name is { Length: > 0 } n ? n : GetDisplayName(path) ?? Path.GetFileNameWithoutExtension(path);
        closingSoon[ruleId + "|" + name] = new ClosingSoon(ruleId, name, at);
    }

    private void Close(Process process, AppInfo app, Decision decision, DateTimeOffset now)
    {
        try
        {
            process.Kill();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return; // Already exited, or Windows refused; try again next scan.
        }

        var name = decision.Rule?.Name is { Length: > 0 } n ? n : Path.GetFileNameWithoutExtension(app.ExeName);
        if (_lastLogged.TryGetValue(name, out var last) && now - last < RepeatLogWindow) return;
        _lastLogged[name] = now;

        _runtime.RecordBlock(new BlockEvent(now, name, decision.Reason, decision.NextAllowedAt,
            decision.Rule?.Id ?? RuleEngine.UnlistedAppId(app.FullPath)));
        _runtime.RecordActivity(new ActivityEntry(now, ActivityType.Blocked, name, decision.Reason));
        _log.LogInformation("Closed {Name} ({Path}): {Reason}", name, app.FullPath, decision.Reason);
    }

    /// <summary>The name a program gives itself in its file details, e.g. "Google Chrome" for chrome.exe.</summary>
    private void NoteWouldBlock(Rule rule, Decision decision, DateTimeOffset now)
    {
        var key = "setup:" + rule.Id;
        if (_lastLogged.TryGetValue(key, out var last) && now - last < TimeSpan.FromMinutes(10)) return;
        _lastLogged[key] = now;
        _runtime.RecordBlock(new BlockEvent(now, rule.Name,
            $"Setup mode is on, so it was left open. Once blocking is on it will be closed ({decision.Reason.ToLowerInvariant()})", null));
    }

    private string? GetDisplayName(string path)
    {
        if (_nameCache.TryGetValue(path, out var cached)) return cached;
        string? name = null;
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            name = !string.IsNullOrWhiteSpace(info.FileDescription) ? info.FileDescription
                : !string.IsNullOrWhiteSpace(info.ProductName) ? info.ProductName
                : null;
        }
        catch
        {
            // Unreadable file details: fall back to the file name.
        }
        return _nameCache[path] = name?.Trim();
    }

    private string? GetPublisher(string path)
    {
        var key = FileKey(path);
        if (_publisherCache.TryGetValue(key, out var cached)) return cached;
        string? subject = null;
        try
        {
            // Only a valid, trusted signature counts: a copied certificate on an unsigned file must not match a publisher rule.
            subject = NativeMethods.TrustedPublisher(path);
        }
        catch
        {
            // Unsigned program: no publisher to match.
        }
        if (_publisherCache.Count > 5000) _publisherCache.Clear();
        return _publisherCache[key] = subject;
    }
}
