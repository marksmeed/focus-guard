using System.Diagnostics;
using System.IO.Compression;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Checks the parent's update feed a few minutes after start-up and then every 6 hours (or when the parent
/// presses "Check now"). A newer release is downloaded, checked against the signed feed, unpacked, and then
/// installed by the new version itself (see <see cref="UpdateApplier"/>), which stops and restarts both services.
/// </summary>
public sealed class UpdateService : BackgroundService
{
    private static readonly TimeSpan FirstCheck = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);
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

    /// <summary>Asks for a check straight away. Returns at once; the result shows in the status.</summary>
    public void CheckNow()
    {
        _runtime.UpdateStatus = "Checking for updates…";
        try { _wake.Release(); } catch (SemaphoreFullException) { }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var delay = FirstCheck;
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await _wake.WaitAsync(delay, stoppingToken); }
            catch (OperationCanceledException) { break; }
            delay = CheckInterval;

            if (!_runtime.Config.AutoUpdate) continue;
            try
            {
                await RefreshAppListAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogDebug(ex, "Could not refresh the app list");
            }
            try
            {
                await CheckAndInstallAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Update check failed");
                _runtime.UpdateStatus = $"Couldn't check for updates at {DateTime.Now:HH:mm}; will try again later";
                delay = TimeSpan.FromHours(1);
            }
        }
    }

    /// <summary>Downloads a newer signed list of games, video and social apps, if there is one.</summary>
    private async Task RefreshAppListAsync(CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(1) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"FocusGuard/{LimiterRuntime.AppVersion}");
        using var response = await http.GetAsync(Updates.CategoriesUrl + "?t=" + DateTime.UtcNow.Ticks, ct);
        if (!response.IsSuccessStatusCode) return; // Not published yet: the built-in list is used.
        var data = await response.Content.ReadAsByteArrayAsync(ct);
        if (data.Length > 1024 * 1024) return;
        var sig = await http.GetByteArrayAsync(Updates.CategoriesUrl + ".sig?t=" + DateTime.UtcNow.Ticks, ct);
        if (!Updates.VerifySignature(data, sig))
        {
            _log.LogError("The app list's signature is not valid; ignoring it");
            return;
        }
        var list = AppCategories.Parse(data);
        if (list.Version <= _runtime.CategoriesVersion) return;
        _store.SaveDownloadedCategories(data, sig);
        _runtime.SetCategories(list);
        _log.LogInformation("Using app list version {Version}", list.Version);
    }

    private async Task CheckAndInstallAsync(CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"FocusGuard/{LimiterRuntime.AppVersion}");

        var feed = await http.GetByteArrayAsync(Updates.FeedUrl + "?t=" + DateTime.UtcNow.Ticks, ct);
        var sig = await http.GetByteArrayAsync(Updates.SignatureUrl + "?t=" + DateTime.UtcNow.Ticks, ct);
        if (!Updates.VerifySignature(feed, sig))
        {
            _log.LogError("The update feed's signature is not valid; ignoring it");
            _runtime.UpdateStatus = $"Update feed failed its security check at {DateTime.Now:HH:mm}";
            return;
        }

        var manifest = Updates.ParseManifest(feed);
        var current = typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 0);
        if (!Updates.IsNewer(manifest.Version, current))
        {
            _runtime.UpdateStatus = $"Up to date (checked {DateTime.Now:HH:mm})";
            return;
        }
        if (manifest.Size > MaxDownloadBytes) throw new InvalidDataException("The update is too large.");

        _log.LogInformation("Downloading FocusGuard {Version}", manifest.Version);
        _runtime.UpdateStatus = $"Downloading version {manifest.Version}…";
        Directory.CreateDirectory(UpdatesDirectory);
        CleanOldDownloads();

        var zipPath = Path.Combine(UpdatesDirectory, $"FocusGuard-{manifest.Version}.zip");
        await using (var source = await http.GetStreamAsync(manifest.Url, ct))
        await using (var file = File.Create(zipPath))
            await source.CopyToAsync(file, ct);

        await using (var check = File.OpenRead(zipPath))
        {
            if (check.Length != manifest.Size || Updates.Sha256Hex(check) != manifest.Sha256.ToLowerInvariant())
            {
                File.Delete(zipPath);
                _log.LogError("Downloaded update {Version} doesn't match the signed feed; deleted it", manifest.Version);
                _runtime.UpdateStatus = $"Version {manifest.Version} failed its security check; not installed";
                return;
            }
        }

        var staging = Path.Combine(UpdatesDirectory, manifest.Version);
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        ZipFile.ExtractToDirectory(zipPath, staging);
        var newExe = Path.Combine(staging, "FocusGuard.Service.exe");
        if (!File.Exists(newExe)) throw new InvalidDataException("The update has no FocusGuard.Service.exe.");

        // Pause the watchdogs so they don't restart the services while the new version swaps the files.
        _runtime.UpdateState(s => s with { MaintenanceUntil = DateTimeOffset.Now.AddMinutes(20) });
        ServiceSecurity.Apply(ServiceSecurity.Default, _log);

        var installDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        _log.LogWarning("Installing FocusGuard {Version}; the services will restart", manifest.Version);
        _runtime.UpdateStatus = $"Installing version {manifest.Version}…";
        Process.Start(new ProcessStartInfo(newExe)
        {
            ArgumentList = { "apply-update", staging, installDir },
            WorkingDirectory = staging,
            UseShellExecute = false,
            CreateNoWindow = true,
        });
    }

    /// <summary>Keeps the updates folder small: removes earlier zips and unpacked folders (not the backup).</summary>
    private void CleanOldDownloads()
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(UpdatesDirectory))
        {
            if (Path.GetFileName(path) is "backup" or "update.log") continue;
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
}
