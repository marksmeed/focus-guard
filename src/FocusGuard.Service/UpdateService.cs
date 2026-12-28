using System.Diagnostics;
using System.IO.Compression;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Checks the parent's update feed a few minutes after start-up and then every 6 hours (or when the parent
/// presses "Check now"). A newer release is downloaded, checked against the signed feed, unpacked, and then
/// installed by the new version itself (see <see cref="UpdateApplier"/>), which stops and restarts both services.
/// A PC that takes beta versions also looks at their feed every 5 minutes.
/// </summary>
public sealed class UpdateService : BackgroundService
{
    private static readonly TimeSpan FirstCheck = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);
    private static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan BetaInterval = TimeSpan.FromMinutes(5);
    private const long MaxDownloadBytes = 300L * 1024 * 1024;

    private readonly LimiterRuntime _runtime;
    private readonly Store _store;
    private readonly ILogger<UpdateService> _log;
    private readonly SemaphoreSlim _wake = new(0, 1);

    public UpdateService(LimiterRuntime runtime, Store store, ILogger<UpdateService> log)
    {
        _runtime = runtime;
        _store = store;
        _log = log;
    }

    public string UpdatesDirectory => Path.Combine(_store.Directory, "updates");

    private volatile bool _reopenParent;
    private volatile bool _checkAsked;

    /// <summary>Asks for a check straight away. Returns at once; the result shows in the status.</summary>
    /// <param name="reopenParent">The parent asked from the Parent panel, so if an update installs, the panel opens again afterwards.</param>
    public void CheckNow(bool reopenParent = true)
    {
        if (reopenParent) _reopenParent = true;
        _checkAsked = true;
        _runtime.UpdateStatus = "Checking for updates…";
        try { _wake.Release(); } catch (SemaphoreFullException) { }
    }

    private int _listsAsked;

    /// <summary>Looks for newer lists straight away, and nothing else. Returns at once; the result shows in the status.</summary>
    public void CheckListsNow()
    {
        _runtime.ListsChecking = true;
        Interlocked.Exchange(ref _listsAsked, 1);
        try { _wake.Release(); } catch (SemaphoreFullException) { }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var due = Environment.TickCount64 + (long)FirstCheck.TotalMilliseconds;
        var betaDue = due;
        while (!stoppingToken.IsCancellationRequested)
        {
            // A wait doesn't count the time a PC sleeps, but the check is due by the clock. So it looks again every few minutes.
            try { await _wake.WaitAsync(TimeSpan.FromMilliseconds(Math.Clamp(due - Environment.TickCount64, 0, (long)LongestWait.TotalMilliseconds)), stoppingToken); }
            catch (OperationCanceledException) { break; }

            var reopenParent = _reopenParent;
            _reopenParent = false;
            var checkAsked = _checkAsked;
            _checkAsked = false;
            var asked = Interlocked.Exchange(ref _listsAsked, 0) == 1;
            // The full check keeps its own time, whatever else is asked for.
            var full = checkAsked || Environment.TickCount64 >= due;
            if (full) due = Environment.TickCount64 + (long)CheckInterval.TotalMilliseconds;
            var beta = !full && _runtime.Config is { BetaUpdates: true, AutoUpdate: true } && Environment.TickCount64 >= betaDue;
            if (full || beta) betaDue = Environment.TickCount64 + (long)BetaInterval.TotalMilliseconds;
            if (!full && !asked && !beta) continue;
            if (!_runtime.Config.AutoUpdate)
            {
                // A parent can still ask for newer lists when automatic updates are off.
                if (asked) await RefreshListsAsync(asked: true, stoppingToken);
                _runtime.SettleChecked(); // The lists inside a version the parent installed can know more too.
                continue;
            }
            if (full || asked) await RefreshListsAsync(asked || checkAsked, stoppingToken);
            if (!full && !(beta && await BetaWaitsAsync(stoppingToken))) continue;
            try
            {
                await CheckAndInstallAsync(stoppingToken, checkAsked, reopenParent);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Update check failed");
                if (ex is HttpRequestException or TaskCanceledException) _runtime.NoteUpdatesReached(false);
                _runtime.UpdateStatus = $"Couldn't check for updates at {DateTime.Now:HH:mm}; will try again later";
                due = Environment.TickCount64 + (long)TimeSpan.FromHours(1).TotalMilliseconds;
            }
        }
    }

    /// <summary>Looks for a newer version of each list. One that can't be fetched keeps its last good version.</summary>
    /// <param name="asked">A parent pressed a button, so the About page says what was found.</param>
    private async Task RefreshListsAsync(bool asked, CancellationToken ct)
    {
        var before = _runtime.ListsInUse();
        var missed = new List<string>();
        // Someone is waiting for the answer, so a list that fails its check is tried again sooner.
        _retryWait = TimeSpan.FromSeconds(asked ? 5 : 20);

        async Task LookAsync(string name, Func<CancellationToken, Task<bool>> refresh)
        {
            try
            {
                if (!await refresh(ct)) missed.Add(name);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                missed.Add(name);
                _log.LogWarning(ex, "Could not refresh the list {Name}; keeping the last good one", name);
            }
        }

        try
        {
            // The names are the ones on the About page.
            await LookAsync("App groups", RefreshAppListAsync);
            await LookAsync("Known programs", RefreshKnownProgramsAsync);
            _runtime.SettleChecked();
            await LookAsync("School websites", RefreshSchoolSitesAsync);
            await LookAsync("AI helpers", RefreshAiSitesAsync);
            await LookAsync("Homework websites", RefreshHomeworkProvidersAsync);
            _runtime.NoteUpdatesReached(missed.Count < 5);
            _runtime.ListsResult = asked ? ListCheck.Result(before, _runtime.ListsInUse(), missed) : null;
        }
        finally
        {
            _retryWait = TimeSpan.FromSeconds(20);
            if (Volatile.Read(ref _listsAsked) == 0) _runtime.ListsChecking = false; // Asked again meanwhile: still checking.
        }
    }

    private TimeSpan _retryWait = TimeSpan.FromSeconds(20);

    /// <summary>Downloads a newer signed list of games, video and social apps, if there is one. False if it couldn't look.</summary>
    private async Task<bool> RefreshAppListAsync(CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(1) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"FocusGuard/{LimiterRuntime.AppVersion}");
        var signed = await FetchSignedAsync(http, Updates.CategoriesUrl, Updates.CategoriesUrl + ".sig", "app list", ct);
        if (signed is null) return false; // Not published yet, or not valid: the built-in list is used.
        _runtime.ListsCheckedAt = TrustedClock.Now;
        var (data, sig, _) = signed.Value;
        if (data.Length > 1024 * 1024) return false;
        var list = AppCategories.Parse(data);
        if (list.Version <= _runtime.CategoriesVersion) return true;
        _store.SaveDownloadedCategories(data, sig);
        _runtime.SetCategories(list);
        _log.LogInformation("Using app list version {Version}", list.Version);
        return true;
    }

    /// <summary>Downloads a newer signed list of the programs a PC needs and antivirus makers, if there is one.</summary>
    private async Task<bool> RefreshKnownProgramsAsync(CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(1), MaxResponseContentBufferSize = KnownPrograms.MaxBytes };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"FocusGuard/{LimiterRuntime.AppVersion}");
        var signed = await FetchSignedAsync(http, Updates.KnownProgramsUrl, Updates.KnownProgramsUrl + ".sig", "list of known programs", ct);
        if (signed is null) return false;
        _runtime.ListsCheckedAt = TrustedClock.Now;
        var (data, sig, _) = signed.Value;
        var list = KnownPrograms.Parse(data);
        var lastUsed = ConfigVault.LoadKnownProgramsVersion();
        if (list.Version <= KnownPrograms.Current.Version || list.Version < lastUsed) return true;
        _store.SaveDownloadedKnownPrograms(data, sig);
        var (before, open) = (KnownPrograms.Current, _runtime.OpenByOurList());
        if (KnownPrograms.Use(list, lastUsed) == list.Version) ConfigVault.SaveKnownProgramsVersion(list.Version, _log);
        _log.LogInformation("Using version {Version} of the list of known programs", list.Version);
        _runtime.RecordActivity(OwnChanges.NewList(before, KnownPrograms.Current, TrustedClock.Now));
        _runtime.NoteNowOpen(open);
        return true;
    }

    /// <summary>Downloads a newer signed list of the websites schools use, if there is one.</summary>
    private async Task<bool> RefreshSchoolSitesAsync(CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(1), MaxResponseContentBufferSize = SchoolSites.MaxBytes };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"FocusGuard/{LimiterRuntime.AppVersion}");
        var signed = await FetchSignedAsync(http, Updates.SchoolSitesUrl, Updates.SchoolSitesUrl + ".sig", "list of school sites", ct);
        if (signed is null) return false;
        _runtime.ListsCheckedAt = TrustedClock.Now;
        var (data, sig, _) = signed.Value;
        var list = SchoolSites.Parse(data);
        if (list.Version <= SchoolSites.Current.Version) return true;
        _store.SaveDownloadedSchoolSites(data, sig);
        var before = SchoolSites.Current;
        SchoolSites.Use(list);
        _runtime.RecordActivity(OwnChanges.NewList(before, list, TrustedClock.Now));
        _log.LogInformation("Using version {Version} of the list of school sites", list.Version);
        return true;
    }

    /// <summary>Downloads a newer signed list of AI helpers, if there is one.</summary>
    private async Task<bool> RefreshAiSitesAsync(CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(1), MaxResponseContentBufferSize = AiSites.MaxBytes };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"FocusGuard/{LimiterRuntime.AppVersion}");
        var signed = await FetchSignedAsync(http, Updates.AiSitesUrl, Updates.AiSitesUrl + ".sig", "list of AI helpers", ct);
        if (signed is null) return false;
        _runtime.ListsCheckedAt = TrustedClock.Now;
        var (data, sig, _) = signed.Value;
        var list = AiSites.Parse(data);
        if (list.Version <= AiSites.Current.Version) return true;
        _store.SaveDownloadedAiSites(data, sig);
        var before = AiSites.Current;
        AiSites.Use(list);
        _runtime.RecordActivity(OwnChanges.NewList(before, list, TrustedClock.Now));
        _log.LogInformation("Using version {Version} of the list of AI helpers", list.Version);
        return true;
    }

    /// <summary>Downloads a newer signed list of homework websites, if there is one.</summary>
    private async Task<bool> RefreshHomeworkProvidersAsync(CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(1), MaxResponseContentBufferSize = HomeworkProviders.MaxBytes };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"FocusGuard/{LimiterRuntime.AppVersion}");
        var signed = await FetchSignedAsync(http, Updates.HomeworkProvidersUrl, Updates.HomeworkProvidersUrl + ".sig", "list of homework websites", ct);
        if (signed is null) return false;
        _runtime.ListsCheckedAt = TrustedClock.Now;
        var (data, sig, _) = signed.Value;
        var list = HomeworkProviders.Parse(data);
        if (list.Version <= HomeworkProviders.Current.Version) return true;
        _store.SaveDownloadedHomeworkProviders(data, sig);
        var before = HomeworkProviders.Current;
        HomeworkProviders.Use(list);
        _runtime.RecordActivity(OwnChanges.NewList(before, list, TrustedClock.Now));
        _log.LogInformation("Using version {Version} of the list of homework websites", list.Version);
        return true;
    }

#if DEBUG
    // For testing with feeds on the same PC. Not in released versions, where neither may be changeable.
    private static readonly string TestFeeds = Environment.GetEnvironmentVariable("FOCUSGUARD_UPDATES") ?? "";
    private static readonly string FeedUrl = TestFeeds.Length > 0 ? TestFeeds + "latest.json" : Updates.FeedUrl;
    private static readonly string BetaFeedUrl = TestFeeds.Length > 0 ? TestFeeds + "beta.json" : Updates.BetaFeedUrl;
    private static readonly string FeedKey = Environment.GetEnvironmentVariable("FOCUSGUARD_UPDATES_KEY") ?? Updates.PublicKey;
#else
    private const string FeedUrl = Updates.FeedUrl;
    private const string BetaFeedUrl = Updates.BetaFeedUrl;
    private const string FeedKey = Updates.PublicKey;
#endif

    private readonly BetaWatch _betaWatch = new();

    /// <summary>The fingerprint of a beta whose download didn't match its feed. It isn't downloaded again until the feed changes or a parent asks.</summary>
    private string? _wrongBeta;

    /// <summary>
    /// Whether the beta feed has a version newer than this one. Fetches one small file, and changes nothing on the About page:
    /// being offline or having no beta isn't worth a word there.
    /// </summary>
    private async Task<bool> BetaWaitsAsync(CancellationToken ct)
    {
        // While paused or being replaced, nothing could be installed.
        if (_runtime.UpdatingTo is not null || _runtime.InMaintenance(TrustedClock.Now)) return false;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(1), MaxResponseContentBufferSize = 64 * 1024 };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"FocusGuard/{LimiterRuntime.AppVersion}");
            using var response = await http.GetAsync(BetaFeedUrl + "?t=" + DateTime.UtcNow.Ticks, ct);
            if (!response.IsSuccessStatusCode || IsWebPage(response)) return false;
            var feed = await response.Content.ReadAsByteArrayAsync(ct);
            if (!_betaWatch.IsNews(feed, TimeSpan.FromMilliseconds(Environment.TickCount64))) return false;
            if (await FetchSignedAsync(http, BetaFeedUrl, BetaFeedUrl + ".sig", "beta feed", ct) is not { } signed) return false;
            var beta = Updates.ParseManifest(signed.Data, beta: true);
            if (beta.Sha256 != _wrongBeta && Updates.IsNewer(beta.Version, RunningVersion)) return true;
            _betaWatch.Settle(signed.Data);
            return false;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _log.LogDebug(ex, "Could not look for a beta version");
            return false;
        }
    }

    /// <summary>The beta on offer, or null. Whatever is wrong with it, the PC still gets full versions.</summary>
    private async Task<UpdateManifest?> ReadBetaAsync(HttpClient http, CancellationToken ct)
    {
        try
        {
            return await FetchSignedAsync(http, BetaFeedUrl, BetaFeedUrl + ".sig", "beta feed", ct) is { } signed
                ? Updates.ParseManifest(signed.Data, beta: true) : null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _log.LogWarning(ex, "Could not read the beta feed");
            return null;
        }
    }

    private static Version RunningVersion => typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 0);

    /// <param name="asked">A parent asked for this check, at the PC or from a phone.</param>
    private async Task CheckAndInstallAsync(CancellationToken ct, bool asked, bool reopenParent)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"FocusGuard/{LimiterRuntime.AppVersion}");

        var signed = await FetchSignedAsync(http, FeedUrl, FeedUrl + ".sig", "update feed", ct, required: true);
        if (signed is null)
        {
            _runtime.UpdateStatus = $"Update feed failed its security check at {DateTime.Now:HH:mm}";
            return;
        }
        _runtime.NoteUpdatesReached(true);
        var (feed, _, serverTime) = signed.Value;
        // The server's time (over HTTPS from our own site) puts FocusGuard's clock right if Windows' clock was changed.
        if (serverTime is { } time) TrustedClock.SetFromServer(time);

        var manifest = Updates.ParseManifest(feed);
        var beta = _runtime.Config.BetaUpdates ? await ReadBetaAsync(http, ct) : null;
        // A version that already failed to install is skipped until a newer one is published, unless the parent asks.
        var failedFile = Path.Combine(UpdatesDirectory, UpdateApplier.FailedVersionFile);
        var failed = File.Exists(failedFile) ? File.ReadAllText(failedFile) : null;
        string? skipped = null;
        var toTry = Updates.ToTry(manifest, beta, RunningVersion, m =>
        {
            if (asked || (!Updates.HasFailed(failed, m.Version) && !(m.IsBeta && m.Sha256 == _wrongBeta))) return false;
            skipped ??= m.Version;
            return true;
        });
        if (toTry.Count == 0)
        {
            _runtime.UpdateStatus = skipped is null ? $"Up to date (checked {DateTime.Now:HH:mm})"
                : $"Version {skipped} didn't install last time; press Check for updates to try again";
            return;
        }
        foreach (var next in toTry)
        {
            try
            {
                if (await InstallAsync(http, next, reopenParent, ct)) return;
            }
            catch (Exception ex) when (next != toTry[^1] && !ct.IsCancellationRequested)
            {
                _log.LogWarning(ex, "Version {Version} couldn't be installed; going on with {Next}", next.Version, toTry[^1].Version);
            }
        }
    }

    /// <summary>Downloads, checks and starts installing one version. False if it turned out not to be fit to install.</summary>
    private async Task<bool> InstallAsync(HttpClient http, UpdateManifest manifest, bool reopenParent, CancellationToken ct)
    {
        if (manifest.Size > MaxDownloadBytes) throw new InvalidDataException("The update is too large.");
        _log.LogInformation("Downloading FocusCollie {Version}", manifest.Version);
        _runtime.UpdateStatus = $"Downloading version {manifest.Version}…";
        Directory.CreateDirectory(UpdatesDirectory);
        // What was already downloaded of this version is used, so a slow network isn't asked for it all again.
        var zipPath = Path.Combine(UpdatesDirectory, $"FocusGuard-{manifest.Version}.zip");
        CleanOldDownloads(keep: zipPath);

        _runtime.UpdatePercent = 0;
        try
        {
            await UpdateDownload.GetAsync(http, manifest.Url, zipPath, manifest.Size, TimeSpan.FromSeconds(60), TimeSpan.FromHours(3), 5, TimeSpan.FromSeconds(10), percent =>
            {
                if (percent == _runtime.UpdatePercent) return;
                _runtime.UpdatePercent = percent;
                _runtime.UpdateStatus = $"Downloading version {manifest.Version}… {percent}%";
            }, ct);
        }
        finally
        {
            _runtime.UpdatePercent = null;
        }

        await using (var check = File.OpenRead(zipPath))
        {
            if (check.Length != manifest.Size || Updates.Sha256Hex(check) != manifest.Sha256.ToLowerInvariant())
            {
                File.Delete(zipPath);
                _log.LogError("Downloaded update {Version} doesn't match the signed feed; deleted it", manifest.Version);
                _runtime.UpdateStatus = $"Version {manifest.Version} failed its security check; not installed";
                if (manifest.IsBeta) _wrongBeta = manifest.Sha256;
                return false;
            }
        }

        var staging = Path.Combine(UpdatesDirectory, manifest.Version);
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        ZipFile.ExtractToDirectory(zipPath, staging);
        var newExe = Path.Combine(staging, "FocusGuard.Service.exe");
        if (!File.Exists(newExe)) throw new InvalidDataException("The update has no FocusGuard.Service.exe.");

        if (manifest.IsBeta && !_runtime.Config.BetaUpdates)
        {
            _runtime.UpdateStatus = "Beta versions were turned off, so the beta wasn't installed";
            return false;
        }
        if (_runtime.InMaintenance(TrustedClock.Now))
        {
            // A parent paused FocusGuard, perhaps because Setup is replacing the same files now.
            _runtime.UpdateStatus = $"Version {manifest.Version} is downloaded; it installs at a later check, as FocusCollie is paused";
            return true;
        }
        _runtime.UpdatingTo = manifest.Version; // Before the pause, so that nothing takes it for one a parent started.
        // Pause the watchdogs so they don't restart the services while the new version swaps the files.
        _runtime.UpdateState(s => s with { MaintenanceUntil = TrustedClock.Now.AddMinutes(10) });
        try
        {
            ServiceSecurity.Apply(ServiceSecurity.Default, _log);

            var installDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            _log.LogWarning("Installing FocusCollie {Version}; the services will restart", manifest.Version);
            _runtime.UpdateStatus = $"Installing version {manifest.Version}. FocusCollie will close and open again in about a minute.";
            // Give the tray a moment to see this and tell the parent what is about to happen.
            await Task.Delay(TimeSpan.FromSeconds(4), ct);
            using var installer = Process.Start(new ProcessStartInfo(newExe)
            {
                ArgumentList = { "apply-update", staging, installDir, reopenParent ? "--open-parent" : "--quiet" },
                WorkingDirectory = staging,
                UseShellExecute = false,
                CreateNoWindow = true,
            }) ?? throw new InvalidOperationException("The installer didn't start.");
            // It stops this service, which ends the wait. One that ends first was ended itself, or gave up.
            await installer.WaitForExitAsync(ct);
            throw new InvalidOperationException($"The installer ended without installing anything (exit {installer.ExitCode}).");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The installer didn't start, or did nothing: don't leave blocking paused.
            _runtime.UpdateState(s => s with { MaintenanceUntil = null });
            _runtime.UpdatingTo = null;
            _runtime.Alert("update-blocked", "FocusCollie", $"The update to version {manifest.Version} couldn't install. {_runtime.MayBlock} may be stopping it: check its rules for FocusCollie, or install the update with Setup from focuscollie.uk.", TimeSpan.FromDays(1));
            throw;
        }
    }

    /// <summary>Keeps the updates folder small: removes earlier zips and unpacked folders (not the backup).</summary>
    private void CleanOldDownloads(string keep)
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(UpdatesDirectory))
        {
            if (Path.GetFileName(path) is "backup" or "update.log" or UpdateApplier.FailedVersionFile || path == keep) continue;
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, recursive: true); else File.Delete(path);
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "Could not remove {Path}", path);
            }
        }
    }

    /// <summary>
    /// Fetches a file and its signature and checks them. If the check fails (for example the hosting answered with a
    /// page of its own, or the file was being replaced), it notes what came back and tries twice more, a little apart.
    /// Returns null if the file isn't there (unless required) or never passes.
    /// </summary>
    private async Task<(byte[] Data, byte[] Sig, DateTimeOffset? ServerTime)?> FetchSignedAsync(
        HttpClient http, string url, string sigUrl, string what, CancellationToken ct, bool required = false)
    {
        var onlyWebPages = true;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            using var response = await http.GetAsync(url + "?t=" + DateTime.UtcNow.Ticks, ct);
            if (!response.IsSuccessStatusCode)
            {
                if (required) response.EnsureSuccessStatusCode();
                return null;
            }
            var data = await response.Content.ReadAsByteArrayAsync(ct);
            using var sigResponse = await http.GetAsync(sigUrl + "?t=" + DateTime.UtcNow.Ticks, ct);
            var sig = sigResponse.IsSuccessStatusCode ? await sigResponse.Content.ReadAsByteArrayAsync(ct) : Array.Empty<byte>();
            if (Updates.VerifySignature(data, sig, FeedKey)) return (data, sig, response.Headers.Date);
            _log.LogWarning("The {What}'s signature check failed (try {Attempt}): file {Type} {Length} bytes, signature {SigStatus} {SigType} {SigLength} bytes",
                what, attempt, response.Content.Headers.ContentType?.MediaType, data.Length,
                (int)sigResponse.StatusCode, sigResponse.Content.Headers.ContentType?.MediaType, sig.Length);
            onlyWebPages &= IsWebPage(response) && IsWebPage(sigResponse);
            if (attempt < 3) await Task.Delay(_retryWait, ct);
        }
        if (onlyWebPages)
        {
            // The hosting's own page (such as its check for robots) came back each time, so no file was there to check.
            _log.LogWarning("The hosting sent a web page instead of the {What}; nothing was changed", what);
            return null;
        }
        _log.LogError("The {What}'s signature is not valid; ignoring it", what);
        return null;
    }

    private static bool IsWebPage(HttpResponseMessage response) =>
        string.Equals(response.Content.Headers.ContentType?.MediaType, "text/html", StringComparison.OrdinalIgnoreCase);
}
