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
    private static readonly TimeSpan ServiceTimeout = TimeSpan.FromSeconds(45);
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

        try
        {
            Thread.Sleep(TimeSpan.FromSeconds(5)); // Let both watchdogs see maintenance mode.
            StopTrayIcons();
            StopService(ServiceRoles.GuardServiceName);
            StopService(ServiceRoles.EnforcerServiceName);
            WaitForOldProcesses(target);

            if (Directory.Exists(backup)) Directory.Delete(backup, recursive: true);
            CopyFolder(target, backup);
            Log("Backed up the current version");

            try
            {
                CopyFolder(source, target);
                Log("New files copied");
                StartServices();
                TryDeleteFile(Path.Combine(updatesDir, FailedVersionFile));
            }
            catch (Exception ex)
            {
                Log($"New version failed ({ex.Message}); putting the previous version back");
                StopService(ServiceRoles.GuardServiceName);
                StopService(ServiceRoles.EnforcerServiceName);
                WaitForOldProcesses(target);
                CopyFolder(backup, target);
                // The older program may not know the health check's command; the older version makes its own if it has one.
                if (OperatingSystem.IsWindows()) HealthTask.Remove();
                // Nor would it look after the startup check, whose copy could be the version that just failed.
                if (OperatingSystem.IsWindows()) RecoveryCopy.Remove(store.Directory);
                StartServices();
                Log("Previous version restored");
                NoteFailed(updatesDir);
            }
        }
        catch (Exception ex)
        {
            Log($"Update failed: {ex}");
            NoteFailed(updatesDir);
            TryStartServices();
        }
        finally
        {
            EndMaintenance(store);
            UpdateAppsListVersion();
            if (args.Contains("--open-parent")) AskTrayToOpenParent(store);
            SessionLauncher.StartInEverySession(Path.Combine(target, "FocusGuard.Tray.exe"), Log);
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

    private static void NoteFailed(string updatesDir)
    {
        try { File.WriteAllText(Path.Combine(updatesDir, FailedVersionFile), LimiterRuntime.AppVersion); }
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

    private static void StopService(string name)
    {
        using var sc = new ServiceController(name);
        try
        {
            if (sc.Status is ServiceControllerStatus.Stopped) return;
            if (sc.Status is not ServiceControllerStatus.StopPending) sc.Stop();
            sc.WaitForStatus(ServiceControllerStatus.Stopped, ServiceTimeout);
            Log($"Stopped {name}");
        }
        catch (InvalidOperationException ex)
        {
            Log($"Could not stop {name}: {ex.Message}");
        }
    }

    /// <summary>Waits until nothing runs from the install folder, so its files can be replaced.</summary>
    private static void WaitForOldProcesses(string target)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        var self = Environment.ProcessId;
        while (DateTime.UtcNow < deadline)
        {
            var running = Process.GetProcessesByName("FocusGuard.Service").Concat(Process.GetProcessesByName("FocusGuard.Tray"))
                .Where(p => p.Id != self && IsUnder(NativeMethods.GetProcessPath(p.Id), target)).ToList();
            if (running.Count == 0) return;
            if (DateTime.UtcNow > deadline.AddSeconds(-10))
                foreach (var p in running) { try { p.Kill(); } catch { /* already gone */ } }
            Thread.Sleep(500);
        }
    }

    private static bool IsUnder(string? path, string folder) =>
        path is not null && path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static void CopyFolder(string from, string to)
    {
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(to, Path.GetRelativePath(from, file));
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Copy(file, dest, overwrite: true);
                    break;
                }
                catch (IOException) when (attempt < 10)
                {
                    Thread.Sleep(1000); // A file still in use; try again.
                }
            }
        }
    }

    private static void StartServices()
    {
        foreach (var name in new[] { ServiceRoles.EnforcerServiceName, ServiceRoles.GuardServiceName })
        {
            using var sc = new ServiceController(name);
            if (sc.Status != ServiceControllerStatus.Running)
            {
                if (sc.Status != ServiceControllerStatus.StartPending) sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, ServiceTimeout);
            }
            Log($"Started {name}");
        }
        // A service that crashes straight after starting would otherwise look fine.
        Thread.Sleep(TimeSpan.FromSeconds(10));
        using var enforcer = new ServiceController(ServiceRoles.EnforcerServiceName);
        if (enforcer.Status != ServiceControllerStatus.Running)
            throw new InvalidOperationException("FocusCollie stopped soon after starting");
    }

    private static void TryStartServices()
    {
        try { StartServices(); }
        catch (Exception ex) { Log($"Could not start the services: {ex.Message}"); }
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
