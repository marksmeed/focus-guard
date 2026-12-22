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
    private static readonly TimeSpan Every = TimeSpan.FromHours(24), RetryAfter = TimeSpan.FromHours(1), LookEvery = TimeSpan.FromSeconds(5);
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
        try
        {
            _checker = new SiteChecker(_runtime.CheckListedSite, _runtime.SiteScript);
            _runtime.UseChecker(_checker);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "The website checker could not start"); // The browsers' own lists still work.
        }
        using var timer = new PeriodicTimer(LookEvery);
        try
        {
            do
            {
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

    private bool IsDue(DateTimeOffset now)
    {
        if (!_runtime.Config.WebsitesOn || (now >= _failedAt && now - _failedAt < RetryAfter)) return false;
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
                if (File.Exists(FileFor(source))) saved[source] = SiteLists.FromBytes(File.ReadAllBytes(FileFor(source)));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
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
        if (have is not null && File.Exists(file)) request.Headers.IfModifiedSince = File.GetLastWriteTimeUtc(file);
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
        if (have is not null && keys.Length < have.Length / 2) throw new InvalidDataException($"The list {source} has shrunk from {have.Length} to {keys.Length} websites.");
        await File.WriteAllBytesAsync(file + ".tmp", SiteLists.ToBytes(keys), ct);
        if (response.Content.Headers.LastModified is { } modified) File.SetLastWriteTimeUtc(file + ".tmp", modified.UtcDateTime);
        File.Move(file + ".tmp", file, overwrite: true);
        return keys;
    }
}
