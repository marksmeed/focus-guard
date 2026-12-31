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
        _runtime.SharedWithSource = () => _link.Sharing?.With.Select(p => p.Name).ToList();
        _commands.Phones = _link;
        _commands.TurningOff = AskedToTurnOff;
        _runtime.TellPhonesWith(TellProtected);
    }

    /// <summary>A parent might not look at Activity for days, so these go to their phones as well.</summary>
    private void TellProtected(ActivityEntry entry, bool again, string? kind) => _link.Tell($"{entry.ItemName} on {PcName}", entry.Detail?.TrimEnd('.') + ".", again: again, item: entry.ItemName, kind: kind);

    private void CheckNow()
    {
        try { _checkNow.Release(); } catch (SemaphoreFullException) { }
    }

    private readonly SemaphoreSlim _stepping = new(1, 1);
    /// <summary>When the PC said it was going to sleep (in milliseconds since it started), or 0.</summary>
    private long _asleepAt;
    private volatile bool _screenOn = true;
    /// <summary>If it hasn't slept after this long and the screen is on, it isn't going to.</summary>
    private const long SleepSoon = 60_000;

    /// <summary>Says goodbye while Windows holds off sleeping, and makes no more contact until the PC wakes: that would undo it.</summary>
    private void Sleeping()
    {
        _link.Asleep = true;
        Interlocked.Exchange(ref _asleepAt, Math.Max(1, Environment.TickCount64));
        SayGoodbye(TimeSpan.FromMilliseconds(1700));
    }

    /// <summary>The PC really slept, or was off with fast startup, so the next time it is turned off is a new one.</summary>
    private void Resumed()
    {
        lock (_offLock)
        {
            _offAsked = false;
            Interlocked.Exchange(ref _offAskedAt, 0);
        }
        Woke();
    }

    private void Woke()
    {
        _link.Asleep = false;
        Interlocked.Exchange(ref _asleepAt, 0);
        CheckNow();
    }

    /// <summary>On laptops that stay half awake with the lid shut, the screen says best whether anyone is there.</summary>
    private void ScreenTurned(bool on)
    {
        _screenOn = on;
        if (on && !TurningOff && Interlocked.Read(ref _asleepAt) > 0) Woke();
    }

    /// <summary>True just after a goodbye, when the PC is probably about to stop.</summary>
    private bool KeepingQuiet => Interlocked.Read(ref _asleepAt) is > 0 and var asleep && Environment.TickCount64 - asleep < SleepSoon;

    /// <summary>When Windows was last asked to turn off (in milliseconds since it started), or 0.</summary>
    private long _offAskedAt;
    private volatile bool _offAsked;
    private Task _offSaid = Task.CompletedTask;
    private readonly object _offLock = new();
    private bool TurningOff => _offAsked && Environment.TickCount64 - Interlocked.Read(ref _offAskedAt) < SleepSoon;
    private readonly CancellationTokenSource _stopping = new();
    /// <summary>What a stop of Windows may take for the goodbye. It ends services after about 5 seconds, and others stop after this one.</summary>
    private static readonly TimeSpan AtTheEnd = TimeSpan.FromSeconds(3);
    /// <summary>When that time is up (in milliseconds since Windows started), or 0.</summary>
    private long _endBy;
    private volatile bool _saidAtTheEnd;

    /// <summary>
    /// Windows was asked to turn off: its log or a signed-in person's tray says so. It may still be called off, or take long: then contact starts again after a minute, which
    /// undoes the goodbye, and it is said again when Windows really stops. Asking over and over doesn't keep this PC quiet.
    /// </summary>
    /// <returns>Done once the server has heard it, or can't be reached.</returns>
    private Task AskedToTurnOff()
    {
        var now = Math.Max(1, Environment.TickCount64);
        lock (_offLock)
        {
            if (_offAskedAt > 0 && now - _offAskedAt < 10 * SleepSoon) return _offSaid;
            Interlocked.Exchange(ref _offAskedAt, now);
            _offAsked = true;
            Interlocked.Exchange(ref _asleepAt, now);
            // Not on Windows' thread: without a network the tries take long, and stopping would wait for them.
            return _offSaid = Task.Run(async () =>
            {
                try
                {
                    for (var i = 0; i < 3 && _offAsked && !SayGoodbye(TimeSpan.FromSeconds(5), _stopping.Token); i++) await Task.Delay(500, _stopping.Token);
                }
                catch (OperationCanceledException) { } // Windows is stopping this service, which says it itself.
            });
        }
    }

    /// <summary>The restart or shutdown was called off, so contact goes on at once.</summary>
    private void NotTurningOff()
    {
        if (!_offAsked) return;
        _offAsked = false;
        Woke();
    }

    /// <summary>Windows is stopping this service. Said even after <see cref="AskedToTurnOff"/>, because contact may have been made since.</summary>
    private void TurningOffNow()
    {
        var now = Math.Max(1, Environment.TickCount64);
        Interlocked.Exchange(ref _endBy, now + (long)AtTheEnd.TotalMilliseconds);
        Interlocked.Exchange(ref _asleepAt, now);
        _stopping.Cancel();
        _saidAtTheEnd = SayGoodbye(TimeSpan.FromSeconds(2));
    }

    /// <summary>What is left of <see cref="AtTheEnd"/>.</summary>
    private TimeSpan LeftAtTheEnd => Interlocked.Read(ref _endBy) is > 0 and var by ? TimeSpan.FromMilliseconds(Math.Max(0, by - Environment.TickCount64)) : AtTheEnd;

    /// <param name="within">The most this takes, waiting for contact under way included.</param>
    /// <returns>False if the server may not have heard it.</returns>
    private bool SayGoodbye(TimeSpan within, CancellationToken stop = default)
    {
        if (!_link.Active) return true;
        if (within <= TimeSpan.Zero || stop.IsCancellationRequested) return false;
        var began = Environment.TickCount64;
        using var time = CancellationTokenSource.CreateLinkedTokenSource(stop);
        time.CancelAfter(within);
        var free = _stepping.Wait(within / 3); // Contact already under way mustn't arrive after the goodbye.
        try
        {
            var left = within - TimeSpan.FromMilliseconds(Environment.TickCount64 - began);
            var token = time.Token;
            return Task.Run(() => _link.SayGoodbyeAsync(token, Removing)).Wait(left > TimeSpan.Zero ? left : TimeSpan.Zero) && free; // Not free: that contact may still undo it.
        }
        catch (AggregateException ex)
        {
            _log.LogInformation(ex.InnerException, "Could not say that this PC is going quiet");
            return false;
        }
        finally { if (free) _stepping.Release(); }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var power = OperatingSystem.IsWindows() ? new PowerWatch(Sleeping, Resumed, ScreenTurned, _log) : null;
        using var off = OperatingSystem.IsWindows() ? ShutdownWatch.Start(() => _ = AskedToTurnOff(), NotTurningOff, _log) : null;
        if (OperatingSystem.IsWindows()) ShutdownAwareLifetime.Stopping += TurningOffNow;
        NoteHadPhone(); // Connected before this was kept.
        await RunAsync(stoppingToken);
        // Only then: a parent should hear about FocusGuard being stopped any other way, or not coming back after an update.
        if ((OperatingSystem.IsWindows() && ShutdownAwareLifetime.ShuttingDown && !_saidAtTheEnd) ||
            Removing) SayGoodbye(LeftAtTheEnd);
    }

    private bool Removing => _runtime.InMaintenance(TrustedClock.Now) && _runtime.UpdatingTo is null;

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        var due = DateTime.UtcNow;
        var backOff = TimeSpan.FromSeconds(5);
        var wasActive = false;
        DateTimeOffset? lastAsk = null;
        var lastOffer = 0;
        LimiterConfig? lastConfig = null;
        var told = false;
        long? failing = null;
        var lastRound = Environment.TickCount64;
        var lastStep = lastRound - 1000;
        while (!stoppingToken.IsCancellationRequested)
        {
            try { told |= await _checkNow.WaitAsync(Tick, stoppingToken); }
            catch (OperationCanceledException) { break; }

            _commands.RemindAboutPinReset(TrustedClock.Now);
            _commands.RemindAboutParentPassword(TrustedClock.Now);
            if (!_link.Active) { wasActive = told = false; _runtime.RelayWorks = null; _line.Close(); continue; }
            var round = Environment.TickCount64;
            // The PC has been asleep, so the line is probably dead without knowing it.
            if (round - lastRound > 30_000) { _line.Close(); due = DateTime.UtcNow; }
            lastRound = round;
            if (KeepingQuiet) continue;
            // With the screen off it may still be half asleep, so the goodbye stands.
            if (Interlocked.Read(ref _asleepAt) > 0 && _screenOn) Woke();
            if (told && round - lastStep < 500) continue;
            // Go straight away when a code is first shown or the child has just asked for time.
            var asks = _runtime.State.PendingRequests;
            var ask = asks.Count == 0 ? (DateTimeOffset?)null : asks.Max(r => r.At);
            var offer = _link.OffersMade;
            // The same when rules that other PCs have too are changed here, as the parent may be looking at them on the phone.
            var config = _link.Sharing is null ? null : _runtime.Config;
            if (wasActive && !told && DateTime.UtcNow < due && offer == lastOffer && (ask is null || ask == lastAsk) && ReferenceEquals(config, lastConfig)) continue;
            wasActive = true;
            told = false; // Cleared first: anything that arrives from here on needs another round.
            lastStep = round;
            lastAsk = ask;
            lastOffer = offer;
            lastConfig = config;
            try
            {
                await _stepping.WaitAsync(stoppingToken);
                try
                {
                    if (KeepingQuiet) continue; // Said goodbye while this was waiting.
                    due = DateTime.UtcNow + await _link.StepAsync(stoppingToken);
                }
                finally { _stepping.Release(); }
                backOff = TimeSpan.FromSeconds(5);
                failing = null;
                _runtime.RelayWorks = true;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "Could not reach the phone relay");
                // An answer, whatever it says, means that the way there is open.
                failing = ex is RelayException ? null : failing ?? round;
                _runtime.RelayWorks = failing is null || round - failing < 180_000; // One slow answer isn't trouble.
                try { if (!KeepingQuiet) _link.CouldNotReach(online: ex is not RelayException && InternetCheck.Online(_log)); }
                catch (Exception saving) { _log.LogWarning(saving, "Could not note that the relay can't be reached"); }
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
    public List<ActivityEntry> Activity(DateTimeOffset now) => SignInTracker.Newest(_runtime.RecentActivity(now.AddDays(-7), 1000), 200, screens: 50);
    public List<ActivityEntry> UnseenChanges(DateTimeOffset now) => _runtime.UnseenChanges(now);
    public Weeks? Weeks(DateTimeOffset now) => _runtime.WeeksFor(now);
    public IpcResponse Execute(IpcRequest request, PhoneSummary phone) => _commands.HandleFromPhone(request, phone);
    public void UseRules(IReadOnlyDictionary<string, System.Text.Json.JsonElement> parts, IReadOnlyDictionary<string, string> saw, bool confirmed, PhoneSummary phone) => _commands.UseRules(parts, saw, confirmed, phone);
    public List<string>? LockedByHours => _commands.LockedByHours(cached: true);
    public void SharingChanged(RuleSharing? sharing, PhoneSummary? phone) => _commands.NoteSharing(sharing, phone);
    public Task<string> MakeReportAsync() => Task.Run(() => _runtime.MakeReport(TrustedClock.Now));
    public Task<IpcResponse> SendReportAsync(string report, string? note, string? email, PhoneSummary phone, CancellationToken ct) => _commands.SendReportAsync(report, note, email, phone, ct);
    public Task<SitePreview> PreviewAsync(string? rule, string? site) => _runtime.PreviewAsync(rule, site);
    void IPhoneHost.CheckNow() => CheckNow();
    public SelfCheckInfo? SelfCheck => _runtime.SelfCheck;
    public void WasCutOff(DateTimeOffset from, DateTimeOffset to) => _runtime.Alert("cut-off", "FocusCollie",
        $"This PC was online, but FocusCollie couldn't reach focusguard.uk from {LateNews.When(from, to)} to {LateNews.When(to, to)}. " +
        (_runtime.LogSaysWhy(online: true) ?? $"{_runtime.MayBlock} may have stopped it, or our website was down.") + " Blocking carried on.");
    public void PhoneChanged(string phoneName, string what)
    {
        NoteHadPhone();
        if (what == PhoneLink.LeftByItself && _link.Phones.Count == 0) _ = Task.Run(() => _commands.LastPhoneLeftAsync());
        _runtime.RecordActivity(new ActivityEntry(TrustedClock.Now, ActivityType.Phone, phoneName, what));
        if (_link.Phones.Count > 0 || _runtime.Config.PinOffSince is null) return;
        // Taken out of the settings as well, or connecting a phone later would turn the PIN off again.
        _runtime.UpdateConfig(c => c with { PinOffSince = null });
        _runtime.RecordActivity(new ActivityEntry(TrustedClock.Now, ActivityType.Setting, "Parent PIN", "Works at this PC again, because no phone is connected"));
    }

    public void FirstPhoneRemoved() =>
        _runtime.UpdateConfig(c => c with { FirstPhoneRemovedAt = ParentAccounts.DateOf(c.ParentAccount, TrustedClock.Now, TrustedClock.Confirmed) });

    private void NoteHadPhone()
    {
        if (!_runtime.Config.HadPhone && _link.Phones.Count > 0) _runtime.UpdateConfig(c => c with { HadPhone = true });
    }

    public PhoneLinkData LoadLink()
    {
        var (data, _) = _store.TryLoad<PhoneLinkData>(_store.PhoneLinkPath);
        if (OperatingSystem.IsWindows())
        {
            // The protected copy is saved first, so if they differ the file was deleted or changed by someone else.
            if (ConfigVault.LoadPhones(_log) is { } kept && (data is null || Store.ToJson(kept) != Store.ToJson(data)))
            {
                data = kept;
                _log.LogWarning("The list of connected phones was missing or changed; restored it from the protected copy");
                try { _store.SavePhoneLink(data); }
                catch (Exception ex) { _log.LogWarning(ex, "Could not save the connected phones"); }
            }
            else if (data is not null) ConfigVault.SavePhones(data, _log);
            _runtime.CopyMissing = () => { if (_saved is { } saved) ConfigVault.SavePhones(saved, _log); };
        }
        if (data is null && File.Exists(_store.PhoneLinkPath)) _log.LogError("Could not read the connected phones; they will need connecting again");
        return _saved = data ?? new PhoneLinkData();
    }

    private volatile PhoneLinkData? _saved;

    public void SaveLink(PhoneLinkData data)
    {
        _saved = data;
        if (OperatingSystem.IsWindows()) ConfigVault.SavePhones(data, _log);
        _store.SavePhoneLink(data);
    }

    public void Log(string message, Exception? error = null) => _log.LogInformation(error, "{Message}", message);
}
