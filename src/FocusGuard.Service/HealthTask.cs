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
            if (state.MaintenanceUntil is { } until && until > DateTimeOffset.UtcNow) return 0;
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
            var processes = ServiceProcesses(service);
            if (File.Exists(woken))
            {
                // Woken a minute ago and still not answering: end it, and Windows starts it again.
                foreach (var p in processes) using (p) try { p.Kill(); } catch (Exception) { }
                TryDelete(woken);
            }
            else
            {
                foreach (var p in processes) using (p) Wake(p.Id);
                try { File.WriteAllText(woken, awake.ToString(System.Globalization.CultureInfo.InvariantCulture)); } catch (Exception) { }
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

    private static int ProcessIdOf(System.ServiceProcess.ServiceController sc)
    {
        var buffer = new byte[36]; // SERVICE_STATUS_PROCESS
        using var handle = sc.ServiceHandle;
        if (!QueryServiceStatusEx(handle.DangerousGetHandle(), 0 /* SC_STATUS_PROCESS_INFO */, buffer, buffer.Length, out _)) return 0;
        return BitConverter.ToInt32(buffer, 28); // dwProcessId
    }

    private static void Wake(int pid)
    {
        var handle = OpenProcess(0x0800 /* PROCESS_SUSPEND_RESUME */, false, pid);
        if (handle == IntPtr.Zero) return;
        try
        {
            // Each resume undoes one suspend, and a process can be suspended more than once.
            for (var i = 0; i < 32; i++) NtResumeProcess(handle);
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
    /// Creates the task if it is missing and turns it back on if it was turned off. Returns what was wrong, or null.
    /// </summary>
    public static string? Ensure(ILogger log)
    {
        var (code, output) = Schtasks("/Query", "/TN", TaskName, "/FO", "CSV", "/NH");
        if (code != 0)
        {
            var (made, error) = Schtasks("/Create", "/TN", TaskName, "/TR", $"\"{Exe}\" health-check", "/SC", "MINUTE", "/MO", "1",
                "/RU", "SYSTEM", "/RL", "HIGHEST", "/F");
            if (made != 0) log.LogWarning("Could not create the health check task: {Error}", error.Trim());
            return "removed";
        }
        if (output.Contains("Disabled", StringComparison.OrdinalIgnoreCase))
        {
            Schtasks("/Change", "/TN", TaskName, "/ENABLE");
            return "turned off";
        }
        return null;
    }

    public static void Remove() => Schtasks("/Delete", "/TN", TaskName, "/F");

    private static (int Code, string Output) Schtasks(params string[] args)
    {
        try
        {
            var info = new ProcessStartInfo("schtasks.exe") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) info.ArgumentList.Add(a);
            using var p = Process.Start(info);
            if (p is null) return (-1, "");
            var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(30_000);
            return (p.ExitCode, output);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool QueryServiceStatusEx(IntPtr service, int level, byte[] buffer, int size, out int needed);
    [DllImport("ntdll.dll")] private static extern int NtResumeProcess(IntPtr handle);
}
