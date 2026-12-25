using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Sends the names of websites on no list, when a parent has said yes to that, and collects what they are
/// (<see cref="UnknownSites"/>). Only the name goes: nothing about the PC, not even FocusGuard's version.
/// </summary>
public sealed class SiteLookUpService : BackgroundService
{
#if DEBUG
    // For testing against a local copy.
    public static readonly Uri SitesUrl = new(Environment.GetEnvironmentVariable("FOCUSGUARD_SITES") ?? "https://focusguard.uk/api/sites.php");
    private static readonly Uri AnswersUrl = new(Environment.GetEnvironmentVariable("FOCUSGUARD_SITE_ANSWERS") ?? SiteAnswers.Url);
#else
    public static readonly Uri SitesUrl = new("https://focusguard.uk/api/sites.php");
    private static readonly Uri AnswersUrl = new(SiteAnswers.Url);
#endif
    /// <summary>The filter's answer is there within seconds, the look-up's within about half an hour.</summary>
    private static readonly TimeSpan CollectFirst = TimeSpan.FromSeconds(20), CollectSoon = TimeSpan.FromMinutes(10), CollectLater = TimeSpan.FromHours(6);
    private static readonly TimeSpan WaitForAnswers = TimeSpan.FromHours(6), AfterFailing = TimeSpan.FromMinutes(5);

    private readonly LimiterRuntime _runtime;
    private readonly ILogger<SiteLookUpService> _log;
    private long _sendAt, _collectAt;
    private long? _sentAt;
    private bool _first;
    private EntityTagHeaderValue? _tag;
    private long _version;

    public SiteLookUpService(LimiterRuntime runtime, ILogger<SiteLookUpService> log)
    {
        _runtime = runtime;
        _log = log;
        _collectAt = In(TimeSpan.FromMinutes(3));
    }

    private static long In(TimeSpan wait) => Environment.TickCount64 + (long)wait.TotalMilliseconds;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken); }
            catch (OperationCanceledException) { break; }
            try
            {
                var now = TrustedClock.Now;
                if (_runtime.InMaintenance(now)) continue;
                await SendAsync(now, stoppingToken);
                await CollectAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !stoppingToken.IsCancellationRequested)
            {
                _log.LogDebug("Looking up websites didn't work this time: {Message}", ex.Message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning(ex, "Looking up websites failed");
            }
        }
    }

    /// <summary>One at a time, with some seconds between them.</summary>
    private async Task SendAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (Environment.TickCount64 < _sendAt || _runtime.NextSiteToSend(now) is not var (site, again)) return;
        _sendAt = In(AfterFailing);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        using var reply = again ? await http.PostAsJsonAsync(SitesUrl, new { site, again }, ct) : await http.PostAsJsonAsync(SitesUrl, new { site }, ct);
        if (reply.StatusCode == HttpStatusCode.BadRequest) _runtime.NoteSiteRefused(site); // Not tried again.
        if (!reply.IsSuccessStatusCode) return;
        _runtime.NoteSiteSent(site, now);
        _sendAt = In(TimeSpan.FromSeconds(3 + Random.Shared.Next(8)));
        _sentAt = Environment.TickCount64;
        _first = true;
        _tag = null; // The answer to this one can already be in the file that was read last.
        _collectAt = Math.Min(_collectAt, In(CollectFirst));
    }

    private async Task CollectAsync(CancellationToken ct)
    {
        if (Environment.TickCount64 < _collectAt) return;
        var soon = _sentAt is { } sent && Environment.TickCount64 - sent < WaitForAnswers.TotalMilliseconds && _runtime.SitesWaiting;
        _collectAt = In(soon ? _first ? TimeSpan.FromMinutes(1) : CollectSoon : CollectLater);
        _first = false;
        if (_runtime.Config.SendSites != true || _runtime.SentSites.Count == 0) return;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = SiteAnswers.MaxBytes };
        using var ask = new HttpRequestMessage(HttpMethod.Get, AnswersUrl);
        if (_tag is not null) ask.Headers.IfNoneMatch.Add(_tag);
        using var reply = await http.SendAsync(ask, ct);
        if (!reply.IsSuccessStatusCode) return; // Nothing new, or no answers yet.
        if (SiteAnswers.Read(await reply.Content.ReadAsByteArrayAsync(ct)) is not { } answers)
        {
            _log.LogWarning("The answers about unknown websites aren't valid; ignoring them");
            return;
        }
        _tag = reply.Headers.ETag;
        if (answers.Version < _version) return; // An old file, which somebody could have kept.
        _version = answers.Version;
        _runtime.TakeSiteAnswers(answers);
    }
}
