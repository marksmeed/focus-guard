using System.Diagnostics;
using System.ServiceProcess;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// "apply-update &lt;new files&gt; &lt;install folder&gt;": run by the old service from the unpacked new version.
/// Stops the tray icons and both services, backs up the install folder, copies the new files in, starts
/// everything again and ends maintenance mode. If the new version won't start, the backup is put back.
/// Settings in ProgramData are never touched.
/// </summary>
public static class UpdateApplier
{
    private static readonly TimeSpan ServiceTimeout = TimeSpan.FromSeconds(90);
    private static string _logPath = "";

    public static int Run(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: FocusGuard.Service.exe apply-update <new files folder> <install folder>");
            return 2;
        }
        var source = Path.GetFullPath(args[0]);
        var target = Path.GetFullPath(args[1]);
        var store = new Store(Store.DefaultDirectory);
        var updatesDir = Path.Combine(store.Directory, "updates");
        Directory.CreateDirectory(updatesDir);
        _logPath = Path.Combine(updatesDir, "update.log");
        var backup = Path.Combine(updatesDir, "backup");

        Log($"Updating {target} to {LimiterRuntime.AppVersion} from {source}");
        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
        {
            Log("Source and install folder are the same; nothing to do");
            return 2;
        }

        var installed = false;
        var whole = true; // The program folder holds one version, not parts of two.
        try
        {
            TryDeleteFile(Path.Combine(updatesDir, FailedNoteFile)); // About an earlier try.
            Thread.Sleep(TimeSpan.FromSeconds(5)); // Let both watchdogs see maintenance mode.
            StopTrayIcons();
            StopServices(target);

            if (Directory.Exists(backup)) Directory.Delete(backup, recursive: true);
            var oldFiles = UpdateFiles.In(target);
            UpdateFiles.Copy(oldFiles, target, backup);
            Log("Backed up the current version");

            try
            {
                whole = false;
                UpdateFiles.Copy(UpdateFiles.In(source), source, target);
                whole = true;
                Log("New files copied");
                StartServices();
                installed = true;
                TryDeleteFile(Path.Combine(updatesDir, FailedVersionFile));
            }
            catch (Exception ex)
            {
                Log($"New version failed ({ex.Message}); putting the previous version back");
                NoteFailed(updatesDir, ex);
                whole = false;
                StopServices(target);
                UpdateFiles.Copy(oldFiles, backup, target);
                whole = true;
                // The older program may not know the health check's command; the older version makes its own if it has one.
                if (OperatingSystem.IsWindows()) HealthTask.Remove();
                // Nor would it look after the startup check, whose copy could be the version that just failed.
                if (OperatingSystem.IsWindows()) RecoveryCopy.Remove(store.Directory);
                StartServices();
                Log("Previous version restored");
            }
        }
        catch (Exception ex)
        {
            Log($"Update failed: {ex}");
            NoteFailed(updatesDir, ex);
            // Parts of two versions may start but not work, and the service would then take them for the right files. The
            // startup check has a whole version, and puts it in place within a few minutes when nothing is running.
            if (!whole && OperatingSystem.IsWindows() && RecoveryCopy.Record() is not null) Log("Left for the startup check to put back");
            else
            {
                whole = true;
                TryStartServices();
            }
        }
        finally
        {
            EndMaintenance(store);
            if (installed) UpdateAppsListVersion();
            if (args.Contains("--open-parent")) AskTrayToOpenParent(store);
            if (whole) SessionLauncher.StartInEverySession(Path.Combine(target, "FocusGuard.Tray.exe"), Log);
        }
        Log("Done");
        return 0;
    }

    /// <summary>The parent started this update from the Parent panel: open it again (at the PIN screen) once the tray is back.</summary>
    private static void AskTrayToOpenParent(Store store)
    {
        try
        {
            Directory.CreateDirectory(store.TrayDirectory);
            File.WriteAllText(Path.Combine(store.TrayDirectory, "open-parent.flag"), DateTime.UtcNow.ToString("O"));
        }
        catch (Exception ex)
        {
            Log($"Could not ask the tray to reopen the Parent panel: {ex.Message}");
        }
    }

    /// <summary>Remembers a version that failed to install, so the updater doesn't try it again every few minutes.</summary>
    public const string FailedVersionFile = "failed-version.txt";

    /// <summary>What to tell the parent about it. Whichever version runs next says it, once.</summary>
    public const string FailedNoteFile = "failed-note.txt";

    private static void NoteFailed(string updatesDir, Exception why)
    {
        var text = $"The update to version {LimiterRuntime.AppVersion} didn't install. " + (why is UpdateFiles.BlockedException blocked
            ? $"Another program, perhaps security software, stopped {string.Join(", ", blocked.Files.Take(3).Select(Path.GetFileName))} from being replaced."
            : "FocusCollie didn't stop or start in time.") + " To try again, press Check for updates on the About page.";
        var note = Path.Combine(updatesDir, FailedNoteFile);
        try { if (!File.Exists(note)) File.WriteAllText(note, text); } // The first reason is the one that matters.
        catch (Exception ex) { Log($"Could not leave a note about it: {ex.Message}"); }
        var failed = Path.Combine(updatesDir, FailedVersionFile);
        try { File.WriteAllText(failed, Updates.NoteFailed(File.Exists(failed) ? File.ReadAllText(failed) : null, LimiterRuntime.AppVersion)); }
        catch (Exception ex) { Log($"Could not note the failed version: {ex.Message}"); }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* not important */ }
    }

    private static void StopTrayIcons()
    {
        foreach (var p in Process.GetProcessesByName("FocusGuard.Tray"))
        {
            try { p.Kill(); p.WaitForExit(5000); }
            catch (Exception ex) { Log($"Could not close a tray icon: {ex.Message}"); }
            finally { p.Dispose(); }
        }
    }

    /// <summary>Stops both. Windows starts one that had to be ended again after a second, so then they are stopped once more.</summary>
    private static void StopServices(string target)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            StopService(ServiceRoles.GuardServiceName);
            StopService(ServiceRoles.EnforcerServiceName);
            if (WaitForOldProcesses(target)) return;
            Thread.Sleep(3000);
        }
    }

    /// <summary>
    /// Asks a service to stop. A service that works takes the request at once. Windows waits for one that hangs, on some
    /// PCs for minutes, and the pause for the update could run out before a file is copied. So that wait is left behind
    /// after 20 seconds, and what hangs is ended next; that ends the wait too.
    /// </summary>
    private static void StopService(string name)
    {
        var clock = Stopwatch.StartNew();
        using var sc = new ServiceController(name);
        try
        {
            if (sc.Status is ServiceControllerStatus.Stopped) return;
            if (sc.Status is not ServiceControllerStatus.StopPending)
            {
                var asked = Task.Run(() =>
                {
                    using var own = new ServiceController(name);
                    own.Stop();
                });
                if (!asked.Wait(TimeSpan.FromSeconds(20)))
                {
                    Log($"{name} didn't answer the request to stop within {clock.Elapsed.TotalSeconds:0} s");
                    return;
                }
            }
            sc.WaitForStatus(ServiceControllerStatus.Stopped, ServiceTimeout);
            Log($"Stopped {name} in {clock.Elapsed.TotalSeconds:0} s");
        }
        catch (Exception ex) when (ex is InvalidOperationException or AggregateException or System.ServiceProcess.TimeoutException)
        {
            Log($"Could not stop {name} in {clock.Elapsed.TotalSeconds:0} s: {ex.InnerException?.Message ?? ex.Message}");
        }
    }

    /// <summary>
    /// Waits until nothing runs from the install folder, so its files can be replaced. False when something had to be ended.
    /// </summary>
    private static bool WaitForOldProcesses(string target)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        var self = Environment.ProcessId;
        var ended = false;
        while (DateTime.UtcNow < deadline)
        {
            var running = Process.GetProcessesByName("FocusGuard.Service").Concat(Process.GetProcessesByName("FocusGuard.Tray"))
                .Where(p => p.Id != self && IsUnder(NativeMethods.GetProcessPath(p.Id), target)).ToList();
            if (running.Count == 0) return !ended;
            if (DateTime.UtcNow > deadline.AddSeconds(-10))
                foreach (var p in running)
                {
                    try { p.Kill(); if (!ended) Log($"{p.ProcessName} was still running, so it was ended"); ended = true; }
                    catch (Exception ex) { Log($"Could not end {p.Id}: {ex.Message}"); }
                }
            Thread.Sleep(500);
        }
        return false;
    }

    private static bool IsUnder(string? path, string folder) =>
        path is not null && path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static void StartServices()
    {
        StartService(ServiceRoles.EnforcerServiceName);
        StartService(ServiceRoles.GuardServiceName);
        // A service that crashes straight after starting would otherwise look fine.
        Thread.Sleep(TimeSpan.FromSeconds(10));
        using var enforcer = new ServiceController(ServiceRoles.EnforcerServiceName);
        if (enforcer.Status != ServiceControllerStatus.Running)
            throw new InvalidOperationException("FocusCollie stopped soon after starting");
    }

    /// <summary>
    /// Windows gives a service 30 seconds to start. Security software looking at a new program can take longer the first
    /// time, more so on a busy network, so it is tried again.
    /// </summary>
    private static void StartService(string name)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var sc = new ServiceController(name);
                if (sc.Status == ServiceControllerStatus.StopPending) sc.WaitForStatus(ServiceControllerStatus.Stopped, ServiceTimeout);
                if (sc.Status != ServiceControllerStatus.Running)
                {
                    if (sc.Status != ServiceControllerStatus.StartPending) sc.Start();
                    sc.WaitForStatus(ServiceControllerStatus.Running, ServiceTimeout);
                }
                Log($"Started {name}");
                return;
            }
            catch (Exception ex) when (attempt < 3 && ex is InvalidOperationException or System.ServiceProcess.TimeoutException)
            {
                Log($"{name} didn't start (try {attempt}): {ex.InnerException?.Message ?? ex.Message}");
                Thread.Sleep(5000);
            }
        }
    }

    /// <summary>Each by itself, so that one that can't start doesn't keep the other from it.</summary>
    private static void TryStartServices()
    {
        foreach (var name in new[] { ServiceRoles.EnforcerServiceName, ServiceRoles.GuardServiceName })
        {
            try { StartService(name); }
            catch (Exception ex) { Log($"Could not start {name}: {ex.Message}"); }
        }
    }

    private static void EndMaintenance(Store store)
    {
        try
        {
            var before = store.LoadState();
            var after = before with { MaintenanceUntil = null };
            // Keep the fingerprint in step, but only if the file was FocusGuard's own, so a change made by someone else still shows.
            if (OperatingSystem.IsWindows() && ConfigVault.LoadStateHash() == ConfigVault.StateHash(before))
                ConfigVault.SaveStateHash(after, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
            store.SaveState(after);
            Log("Maintenance mode ended");
        }
        catch (Exception ex)
        {
            Log($"Could not end maintenance mode; it ends by itself within 20 minutes ({ex.Message})");
        }
    }

    /// <summary>Keeps the name and version shown in Settings > Apps in step.</summary>
    private static void UpdateAppsListVersion()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\FocusGuard", writable: true);
            key?.SetValue("DisplayVersion", LimiterRuntime.AppVersion);
            key?.SetValue("DisplayName", "FocusCollie");
            key?.SetValue("Publisher", "FocusCollie");
        }
        catch (Exception ex)
        {
            Log($"Could not update the version in the Apps list: {ex.Message}");
        }
    }

    private static void Log(string message)
    {
        try { File.AppendAllText(_logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}"); }
        catch { /* logging must never stop the update */ }
    }
}
