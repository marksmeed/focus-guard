using System.Security.AccessControl;
using System.Security.Principal;

namespace FocusGuard.Service;

/// <summary>
/// Keeps the phone keys where only SYSTEM (this service) can read or change them. Administrators can list the
/// rest of FocusGuard's data folder. A PIN-approved pause opens it (DataFolderSecurity.Unlock), so an uninstaller can delete it.
/// </summary>
public static class PhoneKeyFolder
{
    public static void Lock(string folder, ILogger log)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            Directory.CreateDirectory(folder).SetAccessControl(security);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            log.LogError(ex, "Could not set the permissions on the phone keys");
        }
    }
}
