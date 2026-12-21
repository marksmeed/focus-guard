using System.Security.AccessControl;
using System.Security.Principal;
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

    public PhoneLinkService(LimiterRuntime runtime, PipeServer commands, Store store, ILogger<PhoneLinkService> log)
    {
        _runtime = runtime;
        _commands = commands;
        _store = store;
        _log = log;
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"FocusGuard/{LimiterRuntime.AppVersion}");
        // The two addresses can be changed for testing against a local relay.
        _link = new PhoneLink(this,
            new PhoneRelay(http, Environment.GetEnvironmentVariable("FOCUSGUARD_RELAY") ?? PhoneRelay.DefaultUrl),
            Environment.GetEnvironmentVariable("FOCUSGUARD_APP") ?? PhoneRelay.DefaultAppUrl);
        _runtime.PhonesSource = () => _link.Phones;
        _commands.Phones = _link;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var due = DateTime.UtcNow;
        var backOff = TimeSpan.FromSeconds(5);
        var wasActive = false;
        DateTimeOffset? lastAsk = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Task.Delay(Tick, stoppingToken); }
            catch (OperationCanceledException) { break; }

            if (!_link.Active) { wasActive = false; continue; }
            // Go straight away when a code is first shown or the child has just asked for time.
            var asks = _runtime.State.PendingRequests;
            var ask = asks.Count == 0 ? (DateTimeOffset?)null : asks.Max(r => r.At);
            if (wasActive && DateTime.UtcNow < due && (ask is null || ask == lastAsk)) continue;
            wasActive = true;
            lastAsk = ask;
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
    public StatusInfo Status(DateTimeOffset now) => _runtime.BuildStatus(now);
    public List<ActivityEntry> Activity(DateTimeOffset now) => _runtime.RecentActivity(now.AddDays(-7), 200);
    public IpcResponse Execute(IpcRequest request, string phoneName) => _commands.HandleFromPhone(request, phoneName);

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

    public void SaveLink(PhoneLinkData data)
    {
        LockFolder();
        _store.SavePhoneLink(data);
    }

    public void Log(string message, Exception? error = null) => _log.LogInformation(error, "{Message}", message);

    private bool _locked;

    /// <summary>The main folder can be read by every user, so the phone keys go in one that can't.</summary>
    private void LockFolder()
    {
        if (_locked || !OperatingSystem.IsWindows()) return;
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var who in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
        {
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(who, null), FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        }
        var folder = Directory.CreateDirectory(_store.PhoneDirectory);
        folder.SetAccessControl(security);
        _locked = true;
    }
}
