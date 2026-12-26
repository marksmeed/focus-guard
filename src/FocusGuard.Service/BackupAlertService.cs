using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Runs in the guard service. While the main service can't start nothing is blocked and nobody would hear of it, so the
/// guard tells the phones itself.
/// </summary>
public sealed class BackupAlertService : BackgroundService
{
    private static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(30), LongestWait = TimeSpan.FromMinutes(30);

    private readonly ILogger<BackupAlertService> _log;
    private readonly BackupAlert _alert;
    private readonly object _gate = new();
    private (string Title, string Body, string Kind)? _new;
    private bool _over;

    public BackupAlertService(Store store, ILogger<BackupAlertService> log)
    {
        _log = log;
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"FocusGuard/{LimiterRuntime.AppVersion}");
#if DEBUG
        var relay = new PhoneRelay(http, Environment.GetEnvironmentVariable("FOCUSGUARD_RELAY") ?? PhoneRelay.DefaultUrl);
#else
        var relay = new PhoneRelay(http);
#endif
        _alert = new BackupAlert(relay, () => (OperatingSystem.IsWindows() ? ConfigVault.LoadPhones(log) : null)
            ?? (File.Exists(store.PhoneLinkPath) ? store.TryLoad<PhoneLinkData>(store.PhoneLinkPath).Value : new PhoneLinkData()));
    }

    public void Tell(string title, string body, string kind)
    {
        lock (_gate) (_new, _over) = ((title, body, kind), false);
    }

    /// <summary>The main service runs. Called often.</summary>
    public void Over()
    {
        lock (_gate) _over = true;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var due = 0L;
        var wait = FirstWait;
        var since = TrustedClock.Now;
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var now = TrustedClock.Now;
            lock (_gate)
            {
                if (_new is { } news)
                {
                    _alert.Tell(news.Title, news.Body, news.Kind, now);
                    (due, wait, since) = (0, FirstWait, now);
                }
                else if (_over && _alert.Waiting) _alert.Over($"FocusGuard's main service couldn't start from {LateNews.When(since, now)} to {LateNews.When(now, now)}, so nothing was blocked then. It works again.");
                _new = null;
                _over = false;
            }
            if (!_alert.Waiting || Environment.TickCount64 < due) continue;
            try { await _alert.StepAsync(now, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                _log.LogInformation(ex, "Could not tell every phone yet that the main service can't start");
                due = Environment.TickCount64 + (long)wait.TotalMilliseconds;
                wait = wait * 2 > LongestWait ? LongestWait : wait * 2;
            }
        }
    }
}
