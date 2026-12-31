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
            Running: there.Contains(ServiceRoles.EnforcerServiceName) && Is(ServiceControllerStatus.Running),
            Starting: there.Contains(ServiceRoles.EnforcerServiceName) && Is(ServiceControllerStatus.StartPending),
            AnyService: there.Count > 0,
            Broken: there.Count < Services.Length || there.Any(IsTurnedOff) || !File.Exists(ServiceExe),
            Paused: IsPaused(store) || IsUpdating(store),
            Settings: SettingsFound(store));
    }

    /// <summary>The state of the service that does the blocking.</summary>
    private static bool Is(ServiceControllerStatus status)
    {
        using var sc = new ServiceController(ServiceRoles.EnforcerServiceName);
        try { return sc.Status == status; }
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

    /// <summary>
    /// An update is being put in, by the new version's program running from the updates folder. The pause for it can be
    /// over already, if the PC slept in between. One that has been going for an hour isn't getting anywhere.
    /// </summary>
    private static bool IsUpdating(Store store)
    {
        var updates = Path.Combine(store.Directory, "updates") + Path.DirectorySeparatorChar;
        var found = false;
        foreach (var p in System.Diagnostics.Process.GetProcessesByName("FocusGuard.Service"))
            using (p)
            {
                if (NativeMethods.GetProcessPath(p.Id)?.StartsWith(updates, StringComparison.OrdinalIgnoreCase) != true) continue;
                try { found |= (DateTime.Now - p.StartTime).Duration() < TimeSpan.FromHours(1); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { } // it has just ended
            }
        return found;
    }

    private static Recovery.Settings SettingsFound(Store store)
    {
        if (ConfigVault.Unreadable()) return Recovery.Settings.Unreadable;
        if (ConfigVault.IsRemovalAllowed() || RecoveryCopy.IsRemovalAllowed()) return Recovery.Settings.RemovalAllowed;
        var kept = ConfigVault.Exists() || store.TryLoad<LimiterConfig>(store.ConfigPath).Value?.ParentPin is not null;
        return kept ? Recovery.Settings.Kept : Recovery.Settings.None;
    }

    private static bool PutBack(Store store, ILogger log)
    {
        log.LogWarning("FocusCollie isn't running and wasn't removed with the PIN; putting it back");
        try { RegistryAccess.OwnWhatIsMade(); }
        catch (System.ComponentModel.Win32Exception ex) { log.LogWarning(ex, "Could not make SYSTEM the owner of new files"); }
        // Whatever happens to the files, the services are started: one file that is held shouldn't keep blocking off.
        var files = false;
        try { files = PutFilesBack(log); }
        catch (Exception ex) { log.LogError(ex, "Could not put the program files back"); }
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
        var extra = Extras(record);
        if (wrong.Count == 0 && extra.Count == 0) return false;
        // Never part of one version and part of another.
        if (wrong.FirstOrDefault(f => !ProgramFolderGuard.HasHash(Path.Combine(RecoveryCopy.Folder, f.Path), f.Sha256)) is { } bad)
        {
            log.LogError("{File} in the second copy is damaged, so the program files weren't put back", bad.Path);
            return false;
        }
        Directory.CreateDirectory(ProgramFolder);
        ProgramFolderGuard.Lock(log, ProgramFolder);
        SetAside(extra, log);
        try { UpdateFiles.Copy(wrong.ToDictionary(f => f.Path, f => Convert.FromHexString(f.Sha256)), RecoveryCopy.Folder, ProgramFolder, rounds: 10); }
        catch (UpdateFiles.BlockedException ex)
        {
            log.LogError(ex, "{Count} program files couldn't be put back", ex.Files.Count);
            return ex.Files.Count < wrong.Count;
        }
        log.LogWarning("Put back {Count} of {All} program files, and set aside {Extra} others", wrong.Count, record.Files.Count, extra.Count);
        return true;
    }

    /// <summary>
    /// Files in the program folder that aren't FocusGuard's, which could keep it from starting. Setup's own copy isn't in
    /// the record, and stays.
    /// </summary>
    private static List<string> Extras(ProgramFolderGuard.Manifest record)
    {
        if (!Directory.Exists(ProgramFolder)) return new();
        var ours = record.Files.Select(f => f.Path).Append(ProgramFolderGuard.SetupCopy).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return ProgramFolderGuard.Inside(ProgramFolder).Files
            .Select(f => Path.GetRelativePath(ProgramFolder, f)).Where(f => !ours.Contains(f)).ToList();
    }

    /// <summary>Moves them out rather than deleting them, in case someone wants them.</summary>
    private static void SetAside(List<string> files, ILogger log)
    {
        if (files.Count == 0) return;
        var to = Path.Combine(Store.DefaultDirectory, "set-aside", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        foreach (var file in files)
        {
            try
            {
                var target = Path.Combine(to, file);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(Path.Combine(ProgramFolder, file), target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.LogWarning(ex, "Could not move {File} out of the program folder", file);
            }
        }
    }

    /// <summary>Takes away a "debugger" set to keep the program from starting, and puts the tray icon back in the sign-in list.</summary>
    private static void AllowToStart(ILogger log)
    {
        try
        {
            ServiceHealth.ClearDebuggers(log);
            ServiceHealth.ClearDotNetSettings(log);
            using var run = Registry.LocalMachine.CreateSubKey(RunKey);
            run.SetValue("FocusGuard", $"\"{Path.Combine(ProgramFolder, "FocusGuard.Tray.exe")}\"");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            log.LogWarning(ex, "Could not put back what starts FocusCollie");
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
