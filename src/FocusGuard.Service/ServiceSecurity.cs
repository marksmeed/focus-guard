using System.ComponentModel;
using System.Runtime.InteropServices;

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

    /// <summary>
    /// Asks Windows directly rather than through sc.exe: a parent's pause and an update both need this, also on a PC where
    /// another program can't be started. A failure is noted, and never stops the caller.
    /// </summary>
    /// <returns>Whether both services have these permissions now.</returns>
    public static bool Apply(string sddl, ILogger log)
    {
        var both = true;
        foreach (var name in new[] { ServiceRoles.EnforcerServiceName, ServiceRoles.GuardServiceName })
        {
            try { Set(name, sddl); }
            catch (Win32Exception ex)
            {
                both = false;
                log.LogWarning(ex, "Could not set permissions on {Service}", name);
            }
        }
        return both;
    }

    private static void Set(string name, string sddl)
    {
        var manager = OpenSCManager(null, null, 0x1 /* SC_MANAGER_CONNECT */);
        if (manager == IntPtr.Zero) throw new Win32Exception();
        try
        {
            var service = OpenService(manager, name, 0x40000 /* WRITE_DAC */);
            if (service == IntPtr.Zero) throw new Win32Exception();
            try
            {
                if (!ConvertStringSecurityDescriptorToSecurityDescriptor(sddl, 1, out var descriptor, IntPtr.Zero)) throw new Win32Exception();
                try
                {
                    if (!SetServiceObjectSecurity(service, 0x4 /* DACL_SECURITY_INFORMATION */, descriptor)) throw new Win32Exception();
                }
                finally { LocalFree(descriptor); }
            }
            finally { CloseServiceHandle(service); }
        }
        finally { CloseServiceHandle(manager); }
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr OpenSCManager(string? machine, string? database, uint access);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr OpenService(IntPtr manager, string name, uint access);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool SetServiceObjectSecurity(IntPtr service, uint what, IntPtr descriptor);
    [DllImport("advapi32.dll")] private static extern bool CloseServiceHandle(IntPtr handle);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string sddl, uint revision, out IntPtr descriptor, IntPtr size);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
}
