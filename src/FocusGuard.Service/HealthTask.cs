using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// A third starter, outside the two services: a Windows scheduled task that runs as SYSTEM every minute and checks
/// both services are still answering. A service that is listed as running but whose heartbeat has stopped (it was
/// frozen, for example in Resource Monitor) is woken up; if it is still not answering a minute later it is ended, and
/// Windows starts it again. When the services wake they note in Activity how long they were paused.
/// The enforcer puts the task back if it is removed or turned off, and says so.
/// </summary>
[SupportedOSPlatform("windows")]
public static class HealthTask
{
    public const string TaskName = "FocusGuard Health Check";
    private static readonly TimeSpan Stale = TimeSpan.FromSeconds(60);

    private static string Exe => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "FocusGuard.Service.exe");

    /// <summary>The scheduled task's run: wake or end a service that has stopped answering. Exit code 0 when all is well.</summary>
    public static int Run()
    {
        var store = new Store(Store.DefaultDirectory);
        try
        {
            var state = store.LoadState();
            if (Recovery.IsPaused(state, DateTimeOffset.UtcNow)) return 0;
        }
        catch (Exception) { /* can't read the state: check anyway */ }

        var awake = NativeMethods.AwakeTime();
        var found = 0;
        foreach (var role in new[] { "enforcer", "guard" })
        {
            var heartbeat = Path.Combine(store.Directory, $"heartbeat-{role}.txt");
            var woken = Path.Combine(store.Directory, $"woken-{role}.txt");
            if (!IsStale(heartbeat, awake))
            {
                TryDelete(woken);
                continue;
            }
            found++;
            var service = role == "enforcer" ? ServiceRoles.EnforcerServiceName : ServiceRoles.GuardServiceName;
            // A service that has only just started hasn't had time to write its heartbeat.
            var processes = ServiceProcesses(service).Where(p =>
            {
                try { var age = DateTime.Now - p.StartTime; if (age < TimeSpan.Zero || age >= TimeSpan.FromMinutes(2)) return true; } catch (Exception) { } // a clock turned back gives a negative age
                p.Dispose();
                return false;
            }).ToList();
            if (processes.Count == 0) { TryDelete(woken); continue; }
            if (File.Exists(woken))
            {
                // Woken a minute ago and still not answering: end it, and Windows starts it again.
                foreach (var p in processes) using (p) try { p.Kill(); } catch (Exception) { }
                TryDelete(woken);
            }
            else
            {
                var wokeOne = false;
                foreach (var p in processes) using (p) wokeOne |= Wake(p.Id);
                if (wokeOne) try { File.WriteAllText(woken, awake.ToString(System.Globalization.CultureInfo.InvariantCulture)); } catch (Exception) { }
            }
        }
        return found;
    }

    private static bool IsStale(string heartbeat, ulong awake)
    {
        try
        {
            if (!File.Exists(heartbeat)) return false;
            if (!ulong.TryParse(File.ReadAllText(heartbeat).Trim(), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var beat) || beat > awake) return false;
            return TimeSpan.FromTicks((long)(awake - beat)) > Stale;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>The service's own process, found through the service manager so a look-alike isn't touched.</summary>
    private static List<Process> ServiceProcesses(string service)
    {
        var list = new List<Process>();
        try
        {
            using var sc = new System.ServiceProcess.ServiceController(service);
            if (sc.Status != System.ServiceProcess.ServiceControllerStatus.Running) return list;
            var pid = ProcessIdOf(sc);
            if (pid > 0) list.Add(Process.GetProcessById(pid));
        }
        catch (Exception) { /* not there */ }
        return list;
    }

    /// <summary>Asks the service manager with "query status" only: FocusGuard's locked services allow no more than that.</summary>
    private static int ProcessIdOf(System.ServiceProcess.ServiceController sc)
    {
        var manager = OpenSCManager(null, null, 0x0001 /* SC_MANAGER_CONNECT */);
        if (manager == IntPtr.Zero) return 0;
        try
        {
            var service = OpenService(manager, sc.ServiceName, 0x0004 /* SERVICE_QUERY_STATUS */);
            if (service == IntPtr.Zero) return 0;
            try
            {
                var buffer = new byte[36]; // SERVICE_STATUS_PROCESS
                if (!QueryServiceStatusEx(service, 0 /* SC_STATUS_PROCESS_INFO */, buffer, buffer.Length, out _)) return 0;
                return BitConverter.ToInt32(buffer, 28); // dwProcessId
            }
            finally { CloseServiceHandle(service); }
        }
        finally { CloseServiceHandle(manager); }
    }

    private static bool Wake(int pid)
    {
        var handle = OpenProcess(0x0800 /* PROCESS_SUSPEND_RESUME */, false, pid);
        if (handle == IntPtr.Zero) return false;
        try
        {
            // Each resume undoes one suspend, and a process can be suspended more than once.
            for (var i = 0; i < 32; i++) NtResumeProcess(handle);
            return true;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception) { }
    }

    /// <summary>
    /// A task, as Windows' Task Scheduler XML: at start-up and then again and again, as SYSTEM, on battery too.
    /// </summary>
    private static string TaskXml(Job job) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo><Description>{job.Description}</Description></RegistrationInfo>
          <Triggers>
            <BootTrigger><Enabled>true</Enabled></BootTrigger>
            <TimeTrigger>
              <Repetition><Interval>{job.Interval}</Interval><StopAtDurationEnd>false</StopAtDurationEnd></Repetition>
              <StartBoundary>2026-01-01T00:00:00</StartBoundary>
              <Enabled>true</Enabled>
            </TimeTrigger>
          </Triggers>
          <Principals><Principal id="Author"><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
          <Settings>
            <MultipleInstancesPolicy>{job.IfStillRunning}</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <StartWhenAvailable>true</StartWhenAvailable>
            <ExecutionTimeLimit>{job.TimeLimit}</ExecutionTimeLimit>
            <Enabled>true</Enabled>
            <Hidden>false</Hidden>
          </Settings>
          <Actions Context="Author"><Exec><Command>{System.Security.SecurityElement.Escape(job.Exe)}</Command><Arguments>{job.Arguments}</Arguments></Exec></Actions>
        </Task>
        """;

    private sealed record Job(string Name, string Description, string Exe, string Arguments, string Interval, string IfStillRunning, string TimeLimit);

    /// <summary>Every minute. One still running after a minute is stopped or replaced.</summary>
    private static Job HealthCheck => new(TaskName, "Keeps FocusCollie's two services answering.", Exe, "health-check", "PT1M", "StopExisting", "PT1M");

    /// <summary>Every five minutes, and never stopped halfway by the next one.</summary>
    private static Job StartupCheckJob => new(StartupCheckName, "Puts FocusCollie back if it is removed without the parent PIN. Removing FocusCollie with the PIN removes this too.",
        RecoveryCopy.Exe, "startup-check", "PT5M", "IgnoreNew", "PT15M");

    public const string StartupCheckName = "FocusGuard Startup Check";

    /// <summary>Windows' own tool for tasks couldn't be started, so nothing is known about the task.</summary>
    public const string CouldNotLook = "not looked at";
    private const int NotStarted = -1;

    public static (string What, bool Fixed)? Ensure(ILogger log) => Ensure(HealthCheck, log);
    public static (string What, bool Fixed)? EnsureStartupCheck(ILogger log) => Ensure(StartupCheckJob, log);

    /// <summary>
    /// Makes sure the task is there as FocusGuard made it: present, turned on, with the same command and timing.
    /// Returns what was wrong and whether it was put back, or null when it was fine.
    /// </summary>
    private static (string What, bool Fixed)? Ensure(Job job, ILogger log)
    {
        var (code, xml) = Schtasks("/Query", "/TN", job.Name, "/XML");
        string? wrong = null;
        if (code == NotStarted) return (CouldNotLook, false);
        if (code != 0) wrong = "removed";
        else if (xml.Contains("<Enabled>false</Enabled>", StringComparison.OrdinalIgnoreCase)) wrong = "turned off";
        else if (!xml.Contains($"<Command>{System.Security.SecurityElement.Escape(job.Exe)}</Command>", StringComparison.OrdinalIgnoreCase) ||
                 !xml.Contains($"<Arguments>{job.Arguments}</Arguments>", StringComparison.Ordinal) ||
                 !xml.Contains($"<Interval>{job.Interval}</Interval>", StringComparison.Ordinal) ||
                 !xml.Contains("<UserId>S-1-5-18</UserId>", StringComparison.OrdinalIgnoreCase) ||
                 !xml.Contains("<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>", StringComparison.Ordinal))
            wrong = "changed";
        if (wrong is null) return null;

        var file = Path.Combine(Path.GetTempPath(), $"focusguard-task-{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(file, TaskXml(job), System.Text.Encoding.Unicode);
            var (made, error) = Schtasks("/Create", "/TN", job.Name, "/XML", file, "/F");
            if (made != 0) log.LogWarning("Could not create the task {Name}: {Error}", job.Name, error.Trim());
            return (wrong, made == 0);
        }
        finally
        {
            try { File.Delete(file); } catch (Exception) { }
        }
    }

    public static void Remove() => Schtasks("/Delete", "/TN", TaskName, "/F");
    public static void RemoveStartupCheck() => Schtasks("/Delete", "/TN", StartupCheckName, "/F");

    private static (int Code, string Output) Schtasks(params string[] args)
    {
        try
        {
            var info = new ProcessStartInfo("schtasks.exe") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) info.ArgumentList.Add(a);
            using var p = Process.Start(info);
            if (p is null) return (NotStarted, "");
            var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(30_000);
            return (p.ExitCode, output);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return (NotStarted, ex.Message);
        }
        catch (Exception ex)
        {
            return (-2, ex.Message);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr OpenSCManager(string? machine, string? database, uint access);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr OpenService(IntPtr manager, string name, uint access);
    [DllImport("advapi32.dll")] private static extern bool CloseServiceHandle(IntPtr handle);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool QueryServiceStatusEx(IntPtr service, int level, byte[] buffer, int size, out int needed);
    [DllImport("ntdll.dll")] private static extern int NtResumeProcess(IntPtr handle);
}
