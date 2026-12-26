using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Runs in the guard service. While the main service can't start nothing is blocked and nobody would hear of it, so the
/// guard tells the phones itself.
/// </summary>
public sealed class BackupAlertService : BackgroundService
{
    private static readonly TimeSpan TryEvery = TimeSpan.FromSeconds(30);

    private readonly ILogger<BackupAlertService> _log;
    private readonly BackupAlert _alert;
    private readonly object _gate = new();
    private (string Title, string Body)? _new;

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
        _alert = new BackupAlert(relay, () => (OperatingSystem.IsWindows() ? ConfigVault.LoadPhones(log) : null) ?? store.TryLoad<PhoneLinkData>(store.PhoneLinkPath).Item1);
    }

    public void Tell(string title, string body)
    {
        lock (_gate) _new = (title, body);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var due = 0L;
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            lock (_gate)
            {
                if (_new is { } news) { _alert.Tell(news.Title, news.Body, TrustedClock.Now); due = 0; }
                _new = null;
            }
            if (!_alert.Waiting || Environment.TickCount64 < due) continue;
            due = Environment.TickCount64 + (long)TryEvery.TotalMilliseconds;
            try { await _alert.StepAsync(TrustedClock.Now, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { _log.LogInformation(ex, "Could not tell the phones yet that the main service can't start"); }
        }
    }
}
