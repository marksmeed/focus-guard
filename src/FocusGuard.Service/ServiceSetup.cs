using System.Diagnostics;
using System.ServiceProcess;

namespace FocusGuard.Service;

/// <summary>Creates FocusGuard's Windows services, or puts their settings right, the way Setup makes them.</summary>
internal static class ServiceSetup
{
    /// <summary>
    /// The service is set up. One that was deleted while another program had it open stays in Windows' list until that
    /// program closes, and doesn't count.
    /// </summary>
    public static bool Exists(string name)
    {
        if (!IsListed(name)) return false;
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}");
        return key?.GetValue("DeleteFlag") is not 1;
    }

    private static bool IsListed(string name) => ServiceController.GetServices().Any(s => string.Equals(s.ServiceName, name, StringComparison.OrdinalIgnoreCase));

    public static void Create(string name, string exe, ILogger log) => Set("create", name, exe, log);

    /// <summary>
    /// For a service that is there but was changed: the right program, the system account, started with Windows, and
    /// waiting for no other service. Its permissions must allow this (see <see cref="ServiceSecurity.Default"/>).
    /// </summary>
    public static void Repair(string name, string exe, ILogger log) => Set("config", name, exe, log, "obj=", "LocalSystem", "depend=", "/");

    private static void Set(string verb, string name, string exe, ILogger log, params string[] more)
    {
        var (role, display, description) = name == ServiceRoles.EnforcerServiceName
            ? ("enforcer", "FocusGuard", "Limits which apps and websites can be used, and when.")
            : ("guard", "FocusGuard Guard", "Keeps the FocusGuard service running.");
        Sc(log, new[] { verb, name, "binPath=", $"\"{exe}\" --role {role}", "start=", "auto", "DisplayName=", display }.Concat(more).ToArray());
        Sc(log, "description", name, description);
        Sc(log, "failure", name, "reset=", "60", "actions=", "restart/1000/restart/1000/restart/1000");
    }

    private static void Sc(ILogger log, params string[] args)
    {
        var info = new ProcessStartInfo("sc.exe") { CreateNoWindow = true, UseShellExecute = false };
        foreach (var a in args) info.ArgumentList.Add(a);
        using var p = Process.Start(info);
        p?.WaitForExit(10_000);
        if (p is { HasExited: true, ExitCode: not 0 }) log.LogWarning("sc.exe {Args} exited with {Code}", string.Join(' ', args), p.ExitCode);
    }
}
