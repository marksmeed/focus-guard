using System.Diagnostics;

namespace FocusGuard.Service;

/// <summary>
/// Windows service permissions (SDDL). Hardened: only SYSTEM can stop, change or delete the services, so an
/// administrator can't simply stop them from Services or Task Manager. Default: the normal Windows permissions,
/// restored in maintenance mode so the uninstaller can remove them.
/// </summary>
public static class ServiceSecurity
{
    public const string Hardened =
        "D:(A;;CCLCSWRPWPDTLOCRSDRCWDWO;;;SY)(A;;CCLCSWLOCRRC;;;BA)(A;;CCLCSWLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)";

    public const string Default =
        "D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)";

    public static void Apply(string sddl, ILogger log)
    {
        foreach (var name in new[] { ServiceRoles.EnforcerServiceName, ServiceRoles.GuardServiceName })
        {
            using var p = Process.Start(new ProcessStartInfo("sc.exe", $"sdset {name} \"{sddl}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
            });
            p?.WaitForExit(10_000);
            if (p is { ExitCode: not 0 }) log.LogWarning("Could not set permissions on {Service} (exit {Code})", name, p.ExitCode);
        }
    }
}
