using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Keeps the PC in touch with parents' phones through focusguard.uk. The work is in <see cref="PhoneLink"/>; this decides
/// when to connect, and does nothing at all until a parent connects a phone.
/// </summary>
public sealed class PhoneLinkService : BackgroundService, IPhoneHost
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxBackOff = TimeSpan.FromMinutes(2);

    private readonly LimiterRuntime _runtime;
    private readonly PipeServer _commands;
    private readonly Store _store;
    private readonly ILogger<PhoneLinkService> _log;
    private readonly PhoneLink _link;
    private readonly PhoneLine _line;
    private readonly SemaphoreSlim _checkNow = new(0, 1);

    public PhoneLinkService(LimiterRuntime runtime, PipeServer commands, Store store, ILogger<PhoneLinkService> log)
    {
        _runtime = runtime;
        _commands = commands;
        _store = store;
        _log = log;
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"FocusGuard/{LimiterRuntime.AppVersion}");
        PhoneKeyFolder.Lock(store.PhoneDirectory, log);
        _line = new PhoneLine(CheckNow);
#if DEBUG
        // For testing against a local relay. Not in released versions, where the addresses must not be changeable.
        _link = new PhoneLink(this,
            new PhoneRelay(http, Environment.GetEnvironmentVariable("FOCUSGUARD_RELAY") ?? PhoneRelay.DefaultUrl),
            Environment.GetEnvironmentVariable("FOCUSGUARD_APP") ?? PhoneRelay.DefaultAppUrl) { Line = _line };
#else
        _link = new PhoneLink(this, new PhoneRelay(http)) { Line = _line };
#endif
        _runtime.PhonesSource = () => _link.Phones;
        _commands.Phones = _link;
        _runtime.TellPhonesWith(TellProtected);
    }

    /// <summary>A parent might not look at Activity for days, so these go to their phones as well.</summary>
    private void TellProtected(ActivityEntry entry) => _link.Tell($"{entry.ItemName} on {PcName}", entry.Detail?.TrimEnd('.') + ".");

    private void CheckNow()
    {
        try { _checkNow.Release(); } catch (SemaphoreFullException) { }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var due = DateTime.UtcNow;
        var backOff = TimeSpan.FromSeconds(5);
        var wasActive = false;
        DateTimeOffset? lastAsk = null;
        var lastOffer = 0;
        var told = false;
        var lastRound = Environment.TickCount64;
        var lastStep = lastRound - 1000;
        while (!stoppingToken.IsCancellationRequested)
        {
            try { told |= await _checkNow.WaitAsync(Tick, stoppingToken); }
            catch (OperationCanceledException) { break; }

            if (!_link.Active) { wasActive = told = false; _line.Close(); continue; }
            var round = Environment.TickCount64;
            // The PC has been asleep, so the line is probably dead without knowing it.
            if (round - lastRound > 30_000) { _line.Close(); due = DateTime.UtcNow; }
            lastRound = round;
            if (told && round - lastStep < 500) continue;
            // Go straight away when a code is first shown or the child has just asked for time.
            var asks = _runtime.State.PendingRequests;
            var ask = asks.Count == 0 ? (DateTimeOffset?)null : asks.Max(r => r.At);
            var offer = _link.OffersMade;
            if (wasActive && !told && DateTime.UtcNow < due && offer == lastOffer && (ask is null || ask == lastAsk)) continue;
            wasActive = true;
            told = false; // Cleared first: anything that arrives from here on needs another round.
            lastStep = round;
            lastAsk = ask;
            lastOffer = offer;
            try
            {
                due = DateTime.UtcNow + await _link.StepAsync(stoppingToken);
                backOff = TimeSpan.FromSeconds(5);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "Could not reach the phone relay");
                due = DateTime.UtcNow + backOff;
                backOff = backOff * 2 > MaxBackOff ? MaxBackOff : backOff * 2;
            }
        }
    }

    // ---------- IPhoneHost ----------

    public string PcName => Environment.MachineName;
    public LimiterConfig Config => _runtime.Config;
    public DateTimeOffset Now => TrustedClock.Now;
    public void RelayTime(DateTimeOffset time) => TrustedClock.SetFromServer(time);
    public StatusInfo Status(DateTimeOffset now) => _runtime.BuildStatus(now);
    public List<ActivityEntry> Activity(DateTimeOffset now) => _runtime.RecentActivity(now.AddDays(-7), 200);
    public IpcResponse Execute(IpcRequest request, PhoneSummary phone) => _commands.HandleFromPhone(request, phone);
    public void PhoneChanged(string phoneName, string what) => _runtime.RecordActivity(new ActivityEntry(TrustedClock.Now, ActivityType.Phone, phoneName, what));

    public PhoneLinkData LoadLink()
    {
        try
        {
            return _store.LoadPhoneLink();
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Could not read the connected phones; they will need connecting again");
            return new PhoneLinkData();
        }
    }

    public void SaveLink(PhoneLinkData data) => _store.SavePhoneLink(data);

    public void Log(string message, Exception? error = null) => _log.LogInformation(error, "{Message}", message);
}
