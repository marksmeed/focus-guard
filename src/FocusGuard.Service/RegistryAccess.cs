using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace FocusGuard.Service;

/// <summary>Puts registry keys' permissions back to the usual ones, so the service can write to them.</summary>
[SupportedOSPlatform("windows")]
internal static class RegistryAccess
{
    /// <summary>Makes SYSTEM the owner of each key that exists and puts the usual permissions back, from the top down.</summary>
    public static void Restore(params string[] keys)
    {
        EnablePrivilege("SeTakeOwnershipPrivilege");
        EnablePrivilege("SeRestorePrivilege");
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        foreach (var path in keys.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            using (var key = Registry.LocalMachine.OpenSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.TakeOwnership))
            {
                if (key is null) continue;
                var owner = new RegistrySecurity();
                owner.SetOwner(system);
                key.SetAccessControl(owner);
            }
            using (var key = Registry.LocalMachine.OpenSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ChangePermissions))
            {
                if (key is null) continue;
                var access = new RegistrySecurity();
                access.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                foreach (var (sid, rights) in new[]
                         {
                             (WellKnownSidType.LocalSystemSid, RegistryRights.FullControl),
                             (WellKnownSidType.BuiltinAdministratorsSid, RegistryRights.FullControl),
                             (WellKnownSidType.BuiltinUsersSid, RegistryRights.ReadKey),
                         })
                    access.AddAccessRule(new RegistryAccessRule(new SecurityIdentifier(sid, null), rights,
                        InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
                key.SetAccessControl(access);
            }
        }
    }

    internal static void EnablePrivilege(string name)
    {
        if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out var token)) throw new Win32Exception();
        try
        {
            var change = new TokenPrivileges { Count = 1, Attributes = PrivilegeEnabled };
            if (!LookupPrivilegeValue(null, name, out change.Luid)) throw new Win32Exception();
            if (!AdjustTokenPrivileges(token, false, ref change, 0, IntPtr.Zero, IntPtr.Zero)) throw new Win32Exception();
        }
        finally
        {
            CloseHandle(token);
        }
    }

    private const uint TokenAdjustPrivileges = 0x20, TokenQuery = 0x8, PrivilegeEnabled = 0x2;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TokenPrivileges { public uint Count; public long Luid; public uint Attributes; }

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool LookupPrivilegeValue(string? system, string name, out long luid);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivileges change, uint length, IntPtr previous, IntPtr returned);
}
