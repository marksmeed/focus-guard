using System.ServiceProcess;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Each of the two services runs this. Every few seconds it checks the other one and starts it again if it
/// has stopped, or re-creates it if it was deleted. Stopping FocusGuard therefore means stopping both
/// within the same few seconds, which the hardened service permissions also prevent.
/// </summary>
public sealed class Watchdog : BackgroundService
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(3);

    private readonly ServiceRoles _role;
    private readonly LimiterRuntime _runtime;
    private readonly ILogger<Watchdog> _log;
    private readonly BackupAlertService? _backup;

    public Watchdog(ServiceRoles role, LimiterRuntime runtime, ILogger<Watchdog> log, BackupAlertService? backup = null)
    {
        _role = role;
        _runtime = runtime;
        _log = log;
        _backup = backup;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(CheckInterval);
        var hardened = false;
        _health = OperatingSystem.IsWindows() ? new ServiceHealth(_role, _runtime, _log) : null;
        if (OperatingSystem.IsWindows() && _health!.OnStart())
            _runtime.NoGraceUntil = TrustedClock.Now.AddMinutes(10); // Ended on purpose? Then no fresh countdowns for a while.
        long hardenAgain = 0;
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                _runtime.ReloadIfChanged();
                if (_runtime.InMaintenance(TrustedClock.Now))
                {
                    hardened = false;
                    if (OperatingSystem.IsWindows()) _health?.Beat(); // so neither service looks frozen when maintenance ends
                    continue;
                }
                if (CheckPartner()) hardened = false; // A re-created service needs locking again.
                if (OperatingSystem.IsWindows()) _health?.Check(TrustedClock.Now);

                // Re-lock permissions at start-up and whenever maintenance mode ends.
                if (!hardened && _role.IsEnforcer && _runtime.Config.HardenServices && Environment.TickCount64 >= hardenAgain)
                {
                    hardened = ServiceSecurity.Apply(ServiceSecurity.Hardened, _log);
                    hardenAgain = hardened ? 0 : Environment.TickCount64 + 60_000; // Not every few seconds, when it is refused.
                }
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Watchdog check failed");
            }
        }
    }

    private ServiceHealth? _health;
    private readonly StartTrouble _partnerTrouble = new();

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows()) _health?.OnCleanStop();
        return base.StopAsync(cancellationToken);
    }

    /// <summary>Starts the other service if it stopped. Returns true if it had to be re-created.</summary>
    private bool CheckPartner()
    {
        var partner = _role.PartnerServiceName;
        var exists = ServiceController.GetServices().Any(s => s.ServiceName == partner);
        if (!exists)
        {
            _log.LogWarning("{Partner} is missing; re-creating it", partner);
            ServiceSetup.Create(partner, Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "FocusGuard.Service.exe"), _log);
        }
        var recreated = !exists;

        using var sc = new ServiceController(partner);
        if (_partnerTrouble.Look(sc.Status == ServiceControllerStatus.Running, TimeSpan.FromMilliseconds(Environment.TickCount64)) &&
            _runtime.Alert("partner-start", "FocusGuard", _role.IsEnforcer
                ? $"Part of FocusGuard, the guard that keeps it running, can't start. Blocking still works. {_runtime.MayBlock} may be stopping it: check its rules for FocusGuard."
                : $"FocusGuard's main service couldn't start for a while, so nothing was blocked. {_runtime.MayBlock} may have stopped it: check its rules for FocusGuard.", TimeSpan.FromHours(6)))
            // Activity is read later, but this arrives while it is still happening.
            _backup?.Tell($"FocusGuard on {Environment.MachineName}", $"FocusGuard's main service can't start, so nothing is being blocked. {_runtime.MayBlock} may be stopping it: check its rules for FocusGuard.", "partner-start");
        if (sc.Status == ServiceControllerStatus.Running) _backup?.Over();
        if (sc.Status is ServiceControllerStatus.Stopped or ServiceControllerStatus.Paused)
        {
            _log.LogWarning("{Partner} was {Status}; starting it again", partner, sc.Status);
            if (sc.Status == ServiceControllerStatus.Paused) sc.Continue(); else sc.Start();
        }
        return recreated;
    }
}
