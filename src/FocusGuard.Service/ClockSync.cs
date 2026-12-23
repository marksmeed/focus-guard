namespace FocusGuard.Service;

/// <summary>
/// Asks focusguard.uk for the time: shortly after start, straight after Windows' clock jumps, and every few hours,
/// whether or not automatic updates are on. A clock jump is only reported once the server's time shows it was
/// not Windows putting a wrong clock right (or the server can't be reached).
/// </summary>
public sealed class ClockSync : BackgroundService
{
    private static readonly SemaphoreSlim Poke = new(0);
    private static readonly object Gate = new();
    private static TimeSpan? _pendingJump;

    private readonly LimiterRuntime _runtime;
    private readonly ILogger<ClockSync> _log;

    public ClockSync(LimiterRuntime runtime, ILogger<ClockSync> log)
    {
        _runtime = runtime;
        _log = log;
    }

    /// <summary>Windows' clock jumped: check with the server, then decide whether to report it.</summary>
    public static void JumpSeen(TimeSpan jump)
    {
        lock (Gate) _pendingJump = (_pendingJump ?? TimeSpan.Zero) + jump;
        Poke.Release();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Wait a moment for the network after start, but go straight away if a jump is seen first.
        await Poke.WaitAsync(TimeSpan.FromSeconds(20), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            var ok = await CheckServerAsync(stoppingToken);
            TimeSpan? jump;
            lock (Gate) { jump = _pendingJump; _pendingJump = null; }
            if (jump is { } j)
            {
                // The server agrees with Windows' clock: the jump put a wrong clock right, so there is nothing to report.
                if (ok && TrustedClock.Correction == TimeSpan.Zero)
                    _log.LogInformation("Windows' clock was corrected by {Jump}; it now matches the server", j);
                else
                    _runtime.ClockMoved(j);
            }
            await Poke.WaitAsync(ok ? TimeSpan.FromHours(6) : TimeSpan.FromMinutes(10), stoppingToken);
        }
    }

    private async Task<bool> CheckServerAsync(CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        try { return await AskServerAsync(http, new Uri(FocusGuard.Core.Updates.FeedUrl), ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogDebug(ex, "Could not get the time from the server");
            return false;
        }
    }

    /// <summary>Sets the trusted clock from a page on focusguard.uk. Any answer will do, because every one carries the time.</summary>
    public static async Task<bool> AskServerAsync(HttpClient http, Uri page, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, page + "?t=" + Environment.TickCount64);
            request.Headers.UserAgent.ParseAdd($"FocusGuard/{LimiterRuntime.AppVersion}");
            using var response = await http.SendAsync(request, ct);
            if (response.Headers.Date is not { } serverTime) return false;
            TrustedClock.SetFromServer(serverTime);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { return false; }
    }
}
