using System.Net;
using System.Runtime.Versioning;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Downloads the ready-made website lists once a day while website rules are on, and runs the checker that the
/// browsers send likely matches to. Only the lists are fetched: no website the child opens is ever sent anywhere.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SiteListService : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromHours(24), RetryAfter = TimeSpan.FromHours(1), FirstRetryAfter = TimeSpan.FromMinutes(1),
        TooOld = TimeSpan.FromDays(7), LookEvery = TimeSpan.FromSeconds(5);
    private const long MaxListBytes = 32L * 1024 * 1024;

    private readonly LimiterRuntime _runtime;
    private readonly ILogger<SiteListService> _log;
    private readonly string _folder;
    /// <summary>Spreads the downloads out, so every PC doesn't ask at the same moment.</summary>
    private readonly TimeSpan _spread = TimeSpan.FromMinutes(Random.Shared.Next(0, 120));
    private DateTimeOffset _failedAt = DateTimeOffset.MinValue;
    private SiteChecker? _checker;

    public SiteListService(LimiterRuntime runtime, Store store, ILogger<SiteListService> log)
    {
        _runtime = runtime;
        _log = log;
        _folder = Path.Combine(store.Directory, "site-lists");
    }

    private static IEnumerable<string> Sources => SiteListGroups.All.SelectMany(g => g.Sources);
    private string FileFor(string source) => Path.Combine(_folder, source + ".bin");
    private string CheckedFile => Path.Combine(_folder, "checked.txt");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LoadSaved();
        using var timer = new PeriodicTimer(LookEvery);
        try
        {
            do
            {
                StartChecker();
                NoteProblems(DateTimeOffset.UtcNow);
                if (!IsDue(DateTimeOffset.UtcNow)) continue;
                try
                {
                    await UpdateAsync(stoppingToken);
                    _failedAt = DateTimeOffset.MinValue;
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    _failedAt = DateTimeOffset.UtcNow;
                    _log.LogWarning("Could not update the ready-made website groups: {Message}", ex.Message);
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
        finally
        {
            _checker?.Dispose();
        }
    }

    private DateTimeOffset _checkerTriedAt = DateTimeOffset.MinValue;
    private DateTimeOffset? _neededSince;
    /// <summary>Saved lists that weren't as FocusGuard left them. They are used until a fresh copy arrives.</summary>
    private readonly HashSet<string> _doubtful = new();

    private bool Missing => Sources.Any(s => _runtime.SiteLists?.Sources.ContainsKey(s) != true) || _doubtful.Count > 0;

    private void StartChecker()
    {
        var now = DateTimeOffset.UtcNow;
        if (_checker is not null || (now >= _checkerTriedAt && now - _checkerTriedAt < FirstRetryAfter)) return;
        _checkerTriedAt = now;
        try
        {
            _checker = new SiteChecker(_runtime.CheckListedSite, _runtime.SiteScript);
            _runtime.UseChecker(_checker);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "The website checker could not start"); // The browsers' own lists still work.
        }
    }

    private static bool InSafeMode
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SafeBoot\Option");
            return key is not null;
        }
    }

    /// <summary>Tells the parent when the ready-made groups can't do their job.</summary>
    private void NoteProblems(DateTimeOffset now)
    {
        if (!_runtime.Config.WebsitesOn)
        {
            _neededSince = null;
            _runtime.SiteListsProblem = null;
            return;
        }
        _neededSince ??= now;
        var waited = now - _neededSince > TimeSpan.FromMinutes(5);
        _runtime.SiteListsProblem = _checker is null
            ? "The ready-made groups aren't working at the moment. Restart the PC, and if this message stays, email support from the About page."
            : Missing && waited
                ? "The ready-made groups haven't been downloaded, so sites in them aren't blocked yet. FocusGuard keeps trying. Check the internet connection."
                : null;
        // In Safe Mode, Windows' web service that the checker needs doesn't run (nor, usually, the internet): expected, and
        // the checker starts at the next normal start.
        if (_checker is null && !InSafeMode) _runtime.Alert("site-checker", "Website groups", "The ready-made website groups can't be checked, because part of FocusGuard couldn't start.", TimeSpan.FromDays(1));
        else if (_runtime.SiteListsChecked is { } at ? now - at > TooOld : now - _neededSince > TooOld)
            _runtime.Alert("site-lists-old", "Website groups", "The ready-made website groups haven't been updated for a week.", TimeSpan.FromDays(1));
    }

    private bool IsDue(DateTimeOffset now)
    {
        if (!_runtime.Config.WebsitesOn || (now >= _failedAt && now - _failedAt < (Missing ? FirstRetryAfter : RetryAfter))) return false;
        if (Missing) return true;
        // A clock that was wrong for a while mustn't stop the updates, so a time in the future counts as due.
        return _runtime.SiteListsChecked is not { } at || now - at >= Every + _spread || at > now + TimeSpan.FromHours(1);
    }

    private void LoadSaved()
    {
        var saved = new Dictionary<string, ulong[]>();
        foreach (var source in Sources)
        {
            try
            {
                var kept = ConfigVault.LoadListHash(source);
                if (!File.Exists(FileFor(source)))
                {
                    if (kept is not null) _runtime.Alert("site-lists-changed", "Website groups", "A ready-made website group was deleted from this PC. It is being downloaded again.");
                    continue;
                }
                var bytes = File.ReadAllBytes(FileFor(source));
                if (kept != ConfigVault.ListHash(bytes))
                {
                    _doubtful.Add(source);
                    if (kept is not null) _runtime.Alert("site-lists-changed", "Website groups", "A ready-made website group was changed on this PC. It is being downloaded again.");
                }
                saved[source] = SiteLists.FromBytes(bytes);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                _doubtful.Add(source);
                _log.LogWarning(ex, "Could not read the saved list {Source}", source);
            }
        }
        if (saved.Count == 0) return;
        DateTimeOffset? at = File.Exists(CheckedFile) && saved.Count == Sources.Count() ? File.GetLastWriteTimeUtc(CheckedFile) : null;
        _runtime.UseSiteLists(new SiteLists(saved), at);
    }

    private async Task UpdateAsync(CancellationToken ct)
    {
        using var http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"FocusGuard/{LimiterRuntime.AppVersion}");
        Directory.CreateDirectory(_folder);
        var lists = new Dictionary<string, ulong[]>(_runtime.SiteLists?.Sources ?? new Dictionary<string, ulong[]>());
        var changed = false;
        Exception? failed = null;
        foreach (var source in Sources)
        {
            try
            {
                if (await DownloadAsync(http, source, lists.GetValueOrDefault(source), ct) is not { } keys) continue;
                lists[source] = keys;
                changed = true;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException ||
                (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                failed = ex; // Use the others, keep the last good copy of this one, and try again in an hour.
            }
        }
        if (changed)
        {
            var next = new SiteLists(lists);
            _log.LogInformation("Ready-made website groups updated: {Count} websites", lists.Values.Sum(l => l.Length));
            _runtime.UseSiteLists(next, _runtime.SiteListsChecked);
        }
        if (failed is not null) throw failed;
        await File.WriteAllTextAsync(CheckedFile, "", ct);
        _runtime.UseSiteLists(_runtime.SiteLists!, DateTimeOffset.UtcNow);
    }

    /// <summary>A list if it has changed since the saved copy, or null.</summary>
    private async Task<ulong[]?> DownloadAsync(HttpClient http, string source, ulong[]? have, CancellationToken ct)
    {
        var file = FileFor(source);
        using var request = new HttpRequestMessage(HttpMethod.Get, SiteListGroups.SourceUrl(source));
        var trusted = have is not null && !_doubtful.Contains(source) && File.Exists(file) && File.GetLastWriteTimeUtc(file) <= DateTime.UtcNow;
        if (trusted) request.Headers.IfModifiedSince = File.GetLastWriteTimeUtc(file);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == HttpStatusCode.NotModified) return null;
        response.EnsureSuccessStatusCode();
        await using var body = await response.Content.ReadAsStreamAsync(ct);
        using var data = new MemoryStream();
        var buffer = new byte[81920];
        for (int read; (read = await body.ReadAsync(buffer, ct)) > 0;)
        {
            if (data.Length + read > MaxListBytes) throw new InvalidDataException($"The list {source} is too large.");
            data.Write(buffer, 0, read);
        }
        data.Position = 0;
        using var reader = new StreamReader(data);
        var keys = SiteLists.Parse(reader);
        // A list that has suddenly lost most of its sites is a mistake at their end.
        if (trusted && keys.Length < have!.Length / 2) throw new InvalidDataException($"The list {source} has shrunk from {have.Length} to {keys.Length} websites.");
        var bytes = SiteLists.ToBytes(keys);
        await File.WriteAllBytesAsync(file + ".tmp", bytes, ct);
        if (response.Content.Headers.LastModified is { } modified) File.SetLastWriteTimeUtc(file + ".tmp", modified.UtcDateTime);
        File.Move(file + ".tmp", file, overwrite: true);
        ConfigVault.SaveListHash(source, bytes, _log);
        _doubtful.Remove(source);
        return keys;
    }
}
