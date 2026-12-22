using System.Runtime.Versioning;
using System.ServiceProcess;
using FocusGuard.Core;
using Microsoft.Win32;

namespace FocusGuard.Service;

/// <summary>
/// "startup-check": run as SYSTEM by the scheduled task "FocusGuard Startup Check" when Windows starts and every five
/// minutes, from the second copy of the program (<see cref="RecoveryCopy"/>). If FocusGuard was removed or turned off
/// without the parent PIN, it puts the program files and both services back and leaves a note for the parent. After a
/// parent has removed FocusGuard with the PIN it puts nothing back, and removes itself if an older uninstaller left it.
/// </summary>
[SupportedOSPlatform("windows")]
public static class StartupCheck
{
    private static readonly string[] Services = { ServiceRoles.EnforcerServiceName, ServiceRoles.GuardServiceName };
    private static readonly string ProgramFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "FocusGuard");
    private static readonly string ServiceExe = Path.Combine(ProgramFolder, "FocusGuard.Service.exe");
    private const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";

    public static string NotePath(string dataFolder) => Path.Combine(dataFolder, "put-back.json");

    public static int Run()
    {
        var store = new Store(Store.DefaultDirectory);
        var log = new FileLog(Path.Combine(store.Directory, "startup-check.log"));
        try
        {
            var watched = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                switch (Recovery.Decide(Look(store), watched.Elapsed))
                {
                    case Recovery.Step.Nothing: return 0;
                    case Recovery.Step.RemoveItself: RecoveryCopy.Remove(store.Directory); return 0;
                    case Recovery.Step.PutBack: return PutBack(store, log) ? 0 : 1;
                }
                Thread.Sleep(TimeSpan.FromSeconds(3));
            }
        }
        catch (Exception ex)
        {
            log.LogError(ex, "The startup check failed; it tries again in a few minutes");
            return 1;
        }
    }

    private static Recovery.Found Look(Store store)
    {
        var there = Services.Where(ServiceSetup.Exists).ToList();
        return new Recovery.Found(
            Running: there.Contains(ServiceRoles.EnforcerServiceName) && IsRunning(ServiceRoles.EnforcerServiceName),
            AnyService: there.Count > 0,
            Broken: there.Count < Services.Length || there.Any(IsTurnedOff) || !File.Exists(ServiceExe),
            Paused: IsPaused(store),
            Settings: SettingsFound(store));
    }

    private static bool IsRunning(string name)
    {
        using var sc = new ServiceController(name);
        try { return sc.Status == ServiceControllerStatus.Running; }
        catch (InvalidOperationException) { return false; } // removed a moment ago
    }

    private static bool IsTurnedOff(string name)
    {
        using var sc = new ServiceController(name);
        try { return sc.StartType != ServiceStartMode.Automatic; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    /// <summary>Only a pause FocusGuard itself saved counts: its fingerprint is where only SYSTEM can write.</summary>
    private static bool IsPaused(Store store)
    {
        var (state, _) = store.TryLoad<LimiterState>(store.StatePath);
        return Recovery.IsPaused(state, DateTimeOffset.UtcNow) && ConfigVault.LoadStateHash() == ConfigVault.StateHash(state!);
    }

    private static Recovery.Settings SettingsFound(Store store)
    {
        if (ConfigVault.Unreadable()) return Recovery.Settings.Unreadable;
        if (ConfigVault.IsRemovalAllowed()) return Recovery.Settings.RemovalAllowed;
        var kept = ConfigVault.Exists() || store.TryLoad<LimiterConfig>(store.ConfigPath).Value?.ParentPin is not null;
        return kept ? Recovery.Settings.Kept : Recovery.Settings.None;
    }

    private static bool PutBack(Store store, ILogger log)
    {
        log.LogWarning("FocusGuard isn't running and wasn't removed with the PIN; putting it back");
        try { RegistryAccess.OwnWhatIsMade(); }
        catch (System.ComponentModel.Win32Exception ex) { log.LogWarning(ex, "Could not make SYSTEM the owner of new files"); }
        var files = PutFilesBack(log);
        AllowToStart(log);

        var services = false;
        foreach (var name in Services)
        {
            if (!ServiceSetup.Exists(name))
            {
                ServiceSetup.Create(name, ServiceExe, log);
                services = true;
                continue;
            }
            services |= IsTurnedOff(name);
        }
        // Locked services can't be changed, even by SYSTEM. The service locks them again when it starts.
        ServiceSecurity.Apply(ServiceSecurity.Default, log);
        foreach (var name in Services) ServiceSetup.Repair(name, ServiceExe, log);

        // Before the services start, because the service reads it then.
        Directory.CreateDirectory(store.Directory);
        var note = NotePath(store.Directory);
        new Recovery.Note(DateTimeOffset.UtcNow, files, services).With(Recovery.Note.Load(note)).Save(note);

        var started = true;
        foreach (var name in Services)
        {
            try
            {
                using var sc = new ServiceController(name);
                if (sc.Status == ServiceControllerStatus.Stopped) sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(45));
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ServiceProcess.TimeoutException)
            {
                log.LogError(ex, "{Service} didn't start", name);
                started = false;
            }
        }
        log.LogWarning("Put back: files {Files}, services {Services}, started {Started}", files, services, started);
        return started;
    }

    /// <summary>Puts back every program file that is missing or different. Returns true when there were any.</summary>
    private static bool PutFilesBack(ILogger log)
    {
        if (RecoveryCopy.Record() is not { } record)
        {
            log.LogError("The second copy of the program isn't complete, so the program files weren't checked");
            return false;
        }
        var wrong = record.Files.Where(f => !ProgramFolderGuard.HasHash(Path.Combine(ProgramFolder, f.Path), f.Sha256)).ToList();
        if (wrong.Count == 0) return false;
        // Never part of one version and part of another.
        if (wrong.FirstOrDefault(f => !ProgramFolderGuard.HasHash(Path.Combine(RecoveryCopy.Folder, f.Path), f.Sha256)) is { } bad)
        {
            log.LogError("{File} in the second copy is damaged, so the program files weren't put back", bad.Path);
            return false;
        }
        Directory.CreateDirectory(ProgramFolder);
        ProgramFolderGuard.Lock(log, ProgramFolder);
        foreach (var file in wrong)
        {
            var target = Path.Combine(ProgramFolder, file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(RecoveryCopy.Folder, file.Path), target, overwrite: true);
        }
        log.LogWarning("Put back {Count} of {All} program files", wrong.Count, record.Files.Count);
        return true;
    }

    /// <summary>Takes away a "debugger" set to keep the program from starting, and puts the tray icon back in the sign-in list.</summary>
    private static void AllowToStart(ILogger log)
    {
        try
        {
            ServiceHealth.ClearDebuggers(log);
            using var run = Registry.LocalMachine.CreateSubKey(RunKey);
            run.SetValue("FocusGuard", $"\"{Path.Combine(ProgramFolder, "FocusGuard.Tray.exe")}\"");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            log.LogWarning(ex, "Could not put back what starts FocusGuard");
        }
    }

    /// <summary>Notes in a file in the data folder. Only written to when something had to be put back.</summary>
    private sealed class FileLog : ILogger
    {
        private readonly string _path;
        public FileLog(string path) => _path = path;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level >= LogLevel.Warning;

        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> format)
        {
            if (!IsEnabled(level)) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                if (File.Exists(_path) && new FileInfo(_path).Length > 200_000) File.Delete(_path);
                File.AppendAllText(_path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {format(state, ex)}{(ex is null ? "" : $" ({ex})")}{Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* logging must never stop the check */ }
        }
    }
}
