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
    public static void Restore(params string[] keys) => Restore(Registry.LocalMachine, keys);

    /// <summary>The same under another root, such as a user's own settings.</summary>
    public static void Restore(RegistryKey root, params string[] keys)
    {
        EnablePrivilege("SeTakeOwnershipPrivilege");
        EnablePrivilege("SeRestorePrivilege");
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        foreach (var path in keys.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            using (var key = root.OpenSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.TakeOwnership))
            {
                if (key is null) continue;
                var owner = new RegistrySecurity();
                owner.SetOwner(system);
                key.SetAccessControl(owner);
            }
            using (var key = root.OpenSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ChangePermissions))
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

    /// <summary>Opens a key to read as a backup program does, which administrators may even where they aren't on its list. Null when it can't be.</summary>
    internal static RegistryKey? OpenForBackup(string path)
    {
        EnablePrivilege("SeBackupPrivilege");
        const uint backupRestore = 4, read = 0x20019;
        // Only called for a key that is there: Windows would make one that isn't.
        if (RegCreateKeyEx(new IntPtr(unchecked((int)0x80000002)), path, 0, null, backupRestore, read, IntPtr.Zero, out var key, out _) != 0) return null;
        return RegistryKey.FromHandle(key);
    }

    /// <summary>The same for a file.</summary>
    internal static Stream? OpenFileForBackup(string path)
    {
        EnablePrivilege("SeBackupPrivilege");
        var file = CreateFile(path, 0x80000000, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero); // read, shared fully, only if it exists, backup
        if (!file.IsInvalid) return new FileStream(file, FileAccess.Read);
        file.Dispose();
        return null;
    }

    /// <summary>
    /// Files and keys this program makes from now on belong to SYSTEM. Otherwise Windows gives them to the
    /// Administrators group, and an owner can always change who may open something. Only for the service itself.
    /// </summary>
    internal static void OwnWhatIsMade()
    {
        var sid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var bytes = new byte[sid.BinaryLength];
        sid.GetBinaryForm(bytes, 0);
        const uint adjustDefault = 0x80;
        const int tokenOwner = 4;
        if (!OpenProcessToken(GetCurrentProcess(), adjustDefault | TokenQuery, out var token)) throw new Win32Exception();
        var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            var owner = pinned.AddrOfPinnedObject();
            if (!SetTokenInformation(token, tokenOwner, ref owner, IntPtr.Size)) throw new Win32Exception();
        }
        finally
        {
            pinned.Free();
            CloseHandle(token);
        }
    }

    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool SetTokenInformation(IntPtr token, int what, ref IntPtr value, int size);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegCreateKeyEx(IntPtr parent, string path, int reserved, string? type, uint options, uint access, IntPtr security,
        out Microsoft.Win32.SafeHandles.SafeRegistryHandle key, out uint made);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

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
