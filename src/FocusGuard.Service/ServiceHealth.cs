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

    public static bool InSafeMode()
    {
        using var option = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SafeBoot\Option");
        return option is not null;
    }

    /// <summary>
    /// At start: notes Safe Mode, and whether the last run ended without a clean stop (ended in Task Manager,
    /// a crash or lost power). Returns true for an unclean end.
    /// </summary>
    public bool OnStart()
    {
        var unclean = false;
        try
        {
            var safeMode = _role.IsEnforcer && InSafeMode();
            if (safeMode) _runtime.Alert("safe-mode", "Safe Mode", "Windows was started in Safe Mode. FocusGuard is still blocking.", TimeSpan.FromHours(1));
            if (_role.IsEnforcer) CheckEarlierStarts(safeMode);
            if (_role.IsEnforcer) TellPutBack();
            if (_role.IsEnforcer) TellUpdateFailed();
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
        StartRegistryWatch();
        return unclean;
    }

    /// <summary>The startup check put FocusGuard back before this start: tell the parent, once.</summary>
    private void TellPutBack()
    {
        var path = StartupCheck.NotePath(_runtime.DataDirectory);
        if (FocusGuard.Core.Recovery.Note.Load(path) is not { } note) return;
        _runtime.Alert("put-back", "FocusGuard", note.Text(), TimeSpan.Zero);
        File.Delete(path);
    }

    /// <summary>The last update didn't go in: tell the parent why, once.</summary>
    private void TellUpdateFailed()
    {
        var path = Path.Combine(_runtime.DataDirectory, "updates", UpdateApplier.FailedNoteFile);
        if (!File.Exists(path)) return;
        _runtime.Alert("update-failed", "FocusGuard", File.ReadAllText(path).Trim(), TimeSpan.Zero);
        File.Delete(path);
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
            lock (_repairGate) RepairRegistry();
            if (_role.IsEnforcer) _runtime.EnsureVault();
        }
        // The scheduled task that wakes both services if they are frozen together (checking it runs a program, so not so often).
        if (_role.IsEnforcer && now - _lastTaskCheck > TimeSpan.FromMinutes(5) && !_runtime.InMaintenance(now))
        {
            var first = _lastTaskCheck == DateTimeOffset.MinValue;
            _lastTaskCheck = now;
            var task = HealthTask.Ensure(_log);
            _tasksRefused = task is { What: HealthTask.CouldNotLook } ? _tasksRefused + 1 : 0;
            if (_tasksRefused > 1) // Once can be a PC that is busy.
                _runtime.Alert("start-blocked", "FocusGuard", "FocusGuard can't start the Windows tools it uses, so it can't update itself. Blocking still works. " +
                    $"{_runtime.MayBlock} may be stopping it: check its rules for FocusGuard.", TimeSpan.FromHours(12));
            else if (_tasksRefused == 0 && task is { } wrong && !first)
                _runtime.Alert("health-task", "FocusGuard", wrong.Fixed
                    ? $"FocusGuard's health check was {wrong.What}. It was put back."
                    : $"FocusGuard's health check was {wrong.What}, and couldn't be put back.", TimeSpan.FromHours(1));
        }
    }

    private int _tasksRefused;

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
                    try { var running = DateTime.Now - p.StartTime; if (running >= TimeSpan.Zero && running < TimeSpan.FromSeconds(60)) continue; } catch { continue; } // just started (a clock turned back gives a negative age, which isn't)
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
    /// Compares the Windows starts in the System event log with the ones FocusGuard saw, and tells the parent about
    /// starts FocusGuard missed, a Safe Mode start that may not have been told about (Safe Mode usually has no
    /// internet), and the System log being cleared.
    /// </summary>
    private void CheckEarlierStarts(bool safeMode)
    {
        var path = Path.Combine(_runtime.DataDirectory, "boots.json");
        try
        {
            var history = FocusGuard.Core.BootHistory.Load(path);
            var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
            var tell = history.NoteStart(DateTimeOffset.UtcNow - uptime, safeMode);
            history.Save(path);
            if (tell.Count > 0)
                _runtime.Alert("safe-mode-earlier", "Safe Mode",
                    $"Windows was started in Safe Mode at {When(tell[^1])}. FocusGuard kept blocking.", TimeSpan.FromHours(1));
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Could not note this Windows start");
        }
        // FocusGuard can start before the event log is ready, or before this start's event is written: read it in the
        // background, trying again for a couple of minutes.
        _ = Task.Run(() => CheckEventLog(path));
    }

    private async Task CheckEventLog(string path)
    {
        try
        {
            var history = FocusGuard.Core.BootHistory.Load(path);
            var justStarted = Environment.TickCount64 < TimeSpan.FromMinutes(15).TotalMilliseconds;
            List<FocusGuard.Core.BootHistory.StartEvent>? starts = null;
            for (var attempt = 0; attempt < 12; attempt++)
            {
                try
                {
                    starts = WindowsStarts(history.LastStartRecord);
                    // Just started, so this start's own event should be newer than the last one seen.
                    if (!justStarted || history.LastStartRecord == 0 || starts.Any(e => e.Record > history.LastStartRecord || e.Record < history.LastStartRecord)) break;
                }
                catch (Exception ex) { _log.LogDebug(ex, "Event log not ready"); }
                starts = null;
                await Task.Delay(TimeSpan.FromSeconds(10));
            }

            history = FocusGuard.Core.BootHistory.Load(path); // the start note may have been saved meanwhile
            if (starts is null)
            {
                history.SkipNextReport = true; // this start wasn't found, so the next check can't tell missed from this one
                history.Save(path);
                return;
            }
            var cleared = false; // checked first, so the very first check only saves what it finds
            try { cleared = history.NoteClear(NewestClear()); } catch (Exception ex) { _log.LogDebug(ex, "Could not look for a cleared log"); }
            var missed = history.NoteStarts(starts);
            history.Save(path);

            if (missed.Count > 0)
                _runtime.Alert("missed-starts", "FocusGuard", missed.Count == 1
                    ? $"Windows was started at {When(missed[0])} without FocusGuard running."
                    : $"Windows was started {missed.Count} times without FocusGuard running, the latest at {When(missed[^1])}.",
                    TimeSpan.FromHours(1));
            if (cleared)
                _runtime.Alert("log-cleared", "FocusGuard", "Someone cleared one of Windows' event logs.", TimeSpan.FromHours(1));
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Could not check earlier Windows starts");
        }
    }

    private static string When(DateTimeOffset at) => at.ToLocalTime().ToString("HH:mm 'on' d MMM");

    /// <summary>
    /// Windows starts logged after a record number (Kernel-Boot event 27, which says the kind of start: 0 is a full
    /// start, others are Fast Startup or waking from hibernation, which FocusGuard's services carry on through).
    /// The first time, only the newest is read.
    /// </summary>
    private static List<FocusGuard.Core.BootHistory.StartEvent> WindowsStarts(long after)
    {
        var query = "*[System[Provider[@Name='Microsoft-Windows-Kernel-Boot'] and EventID=27]]";
        var found = new List<FocusGuard.Core.BootHistory.StartEvent>();
        using var reader = new System.Diagnostics.Eventing.Reader.EventLogReader(
            new System.Diagnostics.Eventing.Reader.EventLogQuery("System", System.Diagnostics.Eventing.Reader.PathType.LogName, query) { ReverseDirection = true });
        for (var e = reader.ReadEvent(); e is not null; e = reader.ReadEvent())
            using (e)
            {
                if (e.RecordId is not { } id) continue;
                // A cleared log numbers from 1 again; then everything newer than the newest is enough.
                if (found.Count > 0 && (after == 0 || id <= after)) break;
                var full = e.Properties.Count > 0 && Convert.ToInt64(e.Properties[0].Value) == 0;
                found.Add(new(id, full, new DateTimeOffset((e.TimeCreated ?? DateTime.Now).ToUniversalTime(), TimeSpan.Zero)));
            }
        return found;
    }

    /// <summary>The newest "log cleared" event (104) in the System log, as its record number and time, or null.</summary>
    private static string? NewestClear()
    {
        using var reader = new System.Diagnostics.Eventing.Reader.EventLogReader(
            new System.Diagnostics.Eventing.Reader.EventLogQuery("System", System.Diagnostics.Eventing.Reader.PathType.LogName,
                "*[System[Provider[@Name='Microsoft-Windows-Eventlog'] and EventID=104]]") { ReverseDirection = true });
        using var e = reader.ReadEvent();
        return e is null ? null : $"{e.RecordId}|{e.TimeCreated?.ToUniversalTime():o}";
    }

    private readonly object _repairGate = new();

    /// <summary>
    /// Watches the services' registry keys and the Safe Mode lists, so a change is put back at once rather than at the
    /// next 30-second check (which could otherwise be beaten by restarting Windows straight after the change).
    /// </summary>
    private void StartRegistryWatch()
    {
        var keys = Services.Select(n => $@"SYSTEM\CurrentControlSet\Services\{n}")
            .Concat(new[] { @"SYSTEM\CurrentControlSet\Control\SafeBoot\Minimal", @"SYSTEM\CurrentControlSet\Control\SafeBoot\Network", EnvironmentPath });
        foreach (var path in keys)
            new Thread(() => WatchKey(path)) { IsBackground = true, Name = "registry watch" }.Start();
    }

    private void WatchKey(string path)
    {
        while (true)
        {
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(path, RegistryKeyPermissionCheck.ReadSubTree, System.Security.AccessControl.RegistryRights.Notify | System.Security.AccessControl.RegistryRights.ReadKey))
                {
                    if (key is null) { Thread.Sleep(2000); }
                    else
                    {
                        // Waits until the key, a value or a key inside it changes (or the key is deleted).
                        var result = RegNotifyChangeKeyValue(key.Handle, true, 0x1 | 0x4 | 0x8 /* name, last set, security */, IntPtr.Zero, false);
                        if (result != 0) Thread.Sleep(5000);
                    }
                }
                if (!_runtime.InMaintenance(TrustedClock.Now))
                    lock (_repairGate) RepairRegistry();
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "Registry watch on {Path} stopped for a moment", path);
                Thread.Sleep(5000);
            }
        }
    }

    [System.Runtime.InteropServices.DllImport("advapi32.dll")]
    private static extern int RegNotifyChangeKeyValue(Microsoft.Win32.SafeHandles.SafeRegistryHandle key, bool subtree, int filter, IntPtr ev, bool async);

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
                // Someone may have changed the key's permissions to keep FocusGuard out: put them back for next time.
                if (ex is UnauthorizedAccessException or System.Security.SecurityException)
                    try { RegistryAccess.Restore($@"SYSTEM\CurrentControlSet\Services\{name}"); } catch (Exception) { }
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
        if (ClearDotNetSettings(_log) is { Count: > 0 } removed)
            _runtime.Alert("dotnet-settings", "FocusGuard",
                $"A Windows setting that can stop FocusGuard from starting was added ({string.Join(", ", removed.Take(3))}). It was removed.");
        foreach (var exe in ClearDebuggers(_log))
            _runtime.Alert("debugger-" + exe, "FocusGuard", "Someone set Windows to stop FocusGuard's program from starting. It was put back.");
    }

    private const string EnvironmentPath = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";

    /// <summary>
    /// Removes environment variables, for the whole PC or for FocusGuard's services, that change how .NET programs run
    /// (see <see cref="FocusGuard.Core.WindowsSettings"/>). Returns their names. Windows reads them for services when it starts.
    /// </summary>
    internal static List<string> ClearDotNetSettings(ILogger log)
    {
        var removed = new List<string>();
        void Clear(RegistryKey root, string path, Func<string, bool> which)
        {
            try
            {
                using var key = root.OpenSubKey(path, writable: true);
                if (key is null) return;
                foreach (var name in key.GetValueNames().Where(which))
                {
                    key.DeleteValue(name, throwOnMissingValue: false);
                    removed.Add(name);
                }
            }
            catch (Exception ex)
            {
                log.LogDebug(ex, "Could not check the environment in {Path}", path);
            }
        }
        Clear(Registry.LocalMachine, EnvironmentPath, FocusGuard.Core.WindowsSettings.ChangesDotNet);
        Clear(Registry.Users, @"S-1-5-18\Environment", FocusGuard.Core.WindowsSettings.ChangesDotNet);
        // FocusGuard sets none of its own for its services.
        foreach (var name in Services)
            Clear(Registry.LocalMachine, $@"SYSTEM\CurrentControlSet\Services\{name}", n => n.Equals("Environment", StringComparison.OrdinalIgnoreCase));
        return removed;
    }

    /// <summary>
    /// Windows can be told to start another program (a "debugger") in place of one. Takes that away from FocusGuard's
    /// programs, and returns those that had it.
    /// </summary>
    internal static List<string> ClearDebuggers(ILogger log)
    {
        var cleared = new List<string>();
        foreach (var exe in new[] { "FocusGuard.Service.exe", "FocusGuard.Tray.exe", RecoveryCopy.ExeName })
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\{exe}", writable: true);
                if (key?.GetValue("Debugger") is null) continue;
                key.DeleteValue("Debugger", throwOnMissingValue: false);
                cleared.Add(exe);
            }
            catch (Exception ex)
            {
                log.LogDebug(ex, "Could not check start-up settings for {Exe}", exe);
            }
        }
        return cleared;
    }
}
