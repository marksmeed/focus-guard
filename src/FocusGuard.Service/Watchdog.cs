using System.Diagnostics;
using System.ServiceProcess;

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

    public Watchdog(ServiceRoles role, LimiterRuntime runtime, ILogger<Watchdog> log)
    {
        _role = role;
        _runtime = runtime;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(CheckInterval);
        var hardened = false;
        _health = OperatingSystem.IsWindows() ? new ServiceHealth(_role, _runtime, _log) : null;
        if (OperatingSystem.IsWindows() && _health!.OnStart())
            _runtime.NoGraceUntil = TrustedClock.Now.AddMinutes(10); // Ended on purpose? Then no fresh countdowns for a while.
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
                if (!hardened && _role.IsEnforcer && _runtime.Config.HardenServices)
                {
                    ServiceSecurity.Apply(ServiceSecurity.Hardened, _log);
                    hardened = true;
                }
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Watchdog check failed");
            }
        }
    }

    private ServiceHealth? _health;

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
            Recreate(partner);
        }
        var recreated = !exists;

        using var sc = new ServiceController(partner);
        if (sc.Status is ServiceControllerStatus.Stopped or ServiceControllerStatus.Paused)
        {
            _log.LogWarning("{Partner} was {Status}; starting it again", partner, sc.Status);
            if (sc.Status == ServiceControllerStatus.Paused) sc.Continue(); else sc.Start();
        }
        return recreated;
    }

    private void Recreate(string name)
    {
        var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "FocusGuard.Service.exe");
        var binPath = $"\"{exe}\" --role {_role.PartnerRoleArg}";
        RunSc($"create {name} binPath= \"{binPath.Replace("\"", "\\\"")}\" start= auto DisplayName= \"{name}\"");
        RunSc($"failure {name} reset= 60 actions= restart/1000/restart/1000/restart/1000");
    }

    private void RunSc(string arguments)
    {
        using var p = Process.Start(new ProcessStartInfo("sc.exe", arguments) { CreateNoWindow = true, UseShellExecute = false });
        p?.WaitForExit(10_000);
        if (p is { ExitCode: not 0 }) _log.LogWarning("sc.exe {Args} exited with {Code}", arguments, p.ExitCode);
    }
}
