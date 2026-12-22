using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace FocusGuard.Service;

/// <summary>
/// Keeps the two services able to start and notices when they were stopped, frozen or started in Safe Mode.
/// Each service checks the other's registry settings and heartbeat; findings go to Activity as alerts.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ServiceHealth
{
    private readonly ServiceRoles _role;
    private readonly LimiterRuntime _runtime;
    private readonly ILogger _log;
    private DateTimeOffset _lastRegistryCheck = DateTimeOffset.MinValue;
    private ulong _lastAwake;
    private DateTimeOffset _lastTaskCheck = DateTimeOffset.MinValue;
    private static readonly string[] Services = { ServiceRoles.EnforcerServiceName, ServiceRoles.GuardServiceName };

    public ServiceHealth(ServiceRoles role, LimiterRuntime runtime, ILogger log)
    {
        _role = role;
        _runtime = runtime;
        _log = log;
    }

    private string MarkerPath(string role) => Path.Combine(_runtime.DataDirectory, $"running-{role}.flag");
    private string HeartbeatPath(string role) => Path.Combine(_runtime.DataDirectory, $"heartbeat-{role}.txt");
    private string Me => _role.IsEnforcer ? "enforcer" : "guard";
    private string Partner => _role.IsEnforcer ? "guard" : "enforcer";

    /// <summary>
    /// At start: notes Safe Mode, and whether the last run ended without a clean stop (ended in Task Manager,
    /// a crash or lost power). Returns true for an unclean end.
    /// </summary>
    public bool OnStart()
    {
        var unclean = false;
        try
        {
            if (_role.IsEnforcer && Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SafeBoot\Option") is { } option)
            {
                option.Dispose();
                _runtime.Alert("safe-mode", "Safe Mode", "Windows was started in Safe Mode.", TimeSpan.FromHours(1));
            }
            var marker = MarkerPath(Me);
            if (File.Exists(marker))
            {
                unclean = true;
                if (_role.IsEnforcer)
                    _runtime.Alert("unclean-stop", "FocusGuard",
                        "FocusGuard stopped without closing properly, for example it was ended in Task Manager or the PC lost power.");
            }
            File.WriteAllText(marker, DateTimeOffset.UtcNow.ToString("O"));
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Could not check how FocusGuard last stopped");
        }
        _lastAwake = NativeMethods.AwakeTime();
        return unclean;
    }

    /// <summary>A clean stop (Windows shutting down, an update, an uninstall with the PIN).</summary>
    public void OnCleanStop()
    {
        try { File.Delete(MarkerPath(Me)); }
        catch (Exception) { /* nothing to do */ }
    }

    /// <summary>Called every few seconds by the watchdog.</summary>
    public void Check(DateTimeOffset now)
    {
        // A long gap in awake time between checks means this service was frozen, not that the PC slept.
        var awake = NativeMethods.AwakeTime();
        if (_lastAwake != 0 && awake > _lastAwake)
        {
            var gap = TimeSpan.FromTicks((long)(awake - _lastAwake));
            if (gap > TimeSpan.FromSeconds(60))
                _runtime.Alert("paused-" + Me, "FocusGuard", $"FocusGuard was paused for {LimitedText(gap)}.");
        }
        var wasPaused = _lastAwake != 0 && awake > _lastAwake && TimeSpan.FromTicks((long)(awake - _lastAwake)) > TimeSpan.FromSeconds(60);
        Beat(awake);
        // Just woken from a pause: the other service may have been paused too, so give it a moment before judging it.
        if (!wasPaused) CheckPartnerHeartbeat(awake);

        if (now - _lastRegistryCheck > TimeSpan.FromSeconds(30))
        {
            _lastRegistryCheck = now;
            RepairRegistry();
            if (_role.IsEnforcer) _runtime.EnsureVault();
        }
        // The scheduled task that wakes both services if they are frozen together (checking it runs a program, so not so often).
        if (_role.IsEnforcer && now - _lastTaskCheck > TimeSpan.FromMinutes(5) && !_runtime.InMaintenance(now))
        {
            var first = _lastTaskCheck == DateTimeOffset.MinValue;
            _lastTaskCheck = now;
            if (HealthTask.Ensure(_log) is { } wrong && !first)
                _runtime.Alert("health-task", "FocusGuard", wrong.Fixed
                    ? $"FocusGuard's health check was {wrong.What}. It was put back."
                    : $"FocusGuard's health check was {wrong.What}, and couldn't be put back.", TimeSpan.FromHours(1));
        }
    }

    /// <summary>
    /// Writes this service's heartbeat: Windows' awake time, which doesn't count sleep and can't be changed, so
    /// waking from sleep or a change to the clock doesn't make a heartbeat look old. Also called during maintenance.
    /// </summary>
    public void Beat(ulong awake = 0)
    {
        if (awake == 0) awake = NativeMethods.AwakeTime();
        _lastAwake = awake;
        try { File.WriteAllText(HeartbeatPath(Me), awake.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
        catch (Exception) { /* folder locked for a moment */ }
    }

    private static string LimitedText(TimeSpan gap) =>
        gap.TotalMinutes < 1 ? $"{(int)gap.TotalSeconds} seconds" : FocusGuard.Core.ActivityLog.Duration((int)Math.Round(gap.TotalMinutes));

    /// <summary>
    /// The partner is listed as running but hasn't written its heartbeat for a while: it is frozen. End it, and
    /// Windows starts it again (its recovery is set to restart).
    /// </summary>
    private void CheckPartnerHeartbeat(ulong awake)
    {
        try
        {
            var path = HeartbeatPath(Partner);
            if (!File.Exists(path)) return;
            // Older versions wrote a date; a value from before a restart is larger than now. Neither counts as frozen.
            if (!ulong.TryParse(File.ReadAllText(path).Trim(), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var partnerAwake) || partnerAwake > awake) return;
            var age = TimeSpan.FromTicks((long)(awake - partnerAwake));
            if (age < TimeSpan.FromSeconds(45)) return;
            using var sc = new System.ServiceProcess.ServiceController(_role.PartnerServiceName);
            if (sc.Status != System.ServiceProcess.ServiceControllerStatus.Running) return;
            var self = Environment.ProcessId;
            var exe = Environment.ProcessPath;
            foreach (var p in Process.GetProcessesByName("FocusGuard.Service"))
            {
                using (p)
                {
                    if (p.Id == self || p.SessionId != 0) continue;
                    try { if (DateTime.Now - p.StartTime < TimeSpan.FromSeconds(60)) continue; } catch { continue; } // just started
                    string? path2 = null;
                    try { path2 = p.MainModule?.FileName; } catch { }
                    if (exe is not null && path2 is not null && !string.Equals(path2, exe, StringComparison.OrdinalIgnoreCase)) continue;
                    _log.LogWarning("The other FocusGuard service isn't answering; restarting it");
                    try { p.Kill(); } catch (Exception) { }
                }
            }
            File.WriteAllText(path, awake.ToString(System.Globalization.CultureInfo.InvariantCulture)); // give it time to start again
            _runtime.Alert("frozen", "FocusGuard", "Part of FocusGuard stopped answering (it may have been frozen), so it was restarted.");
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "Heartbeat check failed");
        }
    }

    /// <summary>
    /// Puts back what lets both services start: automatic start, the Safe Mode entries, and no debugger set on
    /// FocusGuard's program.
    /// </summary>
    private void RepairRegistry()
    {
        foreach (var name in Services)
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}", writable: true);
                if (key is not null && key.GetValue("Start") is int start && start != 2)
                {
                    key.SetValue("Start", 2, RegistryValueKind.DWord);
                    _runtime.Alert("start-" + name, "FocusGuard", "Someone set part of FocusGuard not to start with Windows. It was put back.");
                }
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "Could not check how {Name} starts", name);
            }
            foreach (var mode in new[] { "Minimal", "Network" })
            {
                try
                {
                    using var key = Registry.LocalMachine.CreateSubKey($@"SYSTEM\CurrentControlSet\Control\SafeBoot\{mode}\{name}", writable: true);
                    if (key.GetValue(null) as string != "Service") key.SetValue(null, "Service", RegistryValueKind.String);
                }
                catch (Exception ex)
                {
                    _log.LogDebug(ex, "Could not register {Name} for Safe Mode", name);
                }
            }
        }
        foreach (var exe in new[] { "FocusGuard.Service.exe", "FocusGuard.Tray.exe" })
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\{exe}", writable: true);
                if (key?.GetValue("Debugger") is not null)
                {
                    key.DeleteValue("Debugger", throwOnMissingValue: false);
                    _runtime.Alert("debugger-" + exe, "FocusGuard", "Someone set Windows to stop FocusGuard's program from starting. It was put back.");
                }
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "Could not check start-up settings for {Exe}", exe);
            }
        }
    }
}
