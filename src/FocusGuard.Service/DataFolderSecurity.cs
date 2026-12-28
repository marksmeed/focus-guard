using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Locks FocusGuard's data folder (C:\ProgramData\FocusGuard) so only the service can change it: SYSTEM has full
/// control, administrators can list it but not read the files, and other users can't open it at all. The files hold the
/// parent PIN's hash and the connected phones' keys. The "tray" subfolder is the one place
/// the tray app (running as the signed-in user) may read, and where Setup leaves its "open the Parent panel" note.
/// Applied each time the enforcer starts, so updates pick it up without re-running the installer.
/// Groups are given by SID so this works on Windows in any language.
/// </summary>
[SupportedOSPlatform("windows")]
public static class DataFolderSecurity
{
    public static void Apply(Store store, ILogger log)
    {
        try { RegistryAccess.OwnWhatIsMade(); }
        catch (Exception ex) { log.LogWarning(ex, "Could not make SYSTEM the owner of new files"); }
        try
        {
            Directory.CreateDirectory(store.Directory);
            Directory.CreateDirectory(store.TrayDirectory);
            // The folder's list is built from scratch, so entries left by older versions (such as Users: read) go.
            SetOnly(store.Directory, (WellKnownSidType.LocalSystemSid, FileSystemRights.FullControl, Everything, PropagationFlags.None),
                (WellKnownSidType.BuiltinAdministratorsSid, FileSystemRights.ReadAndExecute, InheritanceFlags.ContainerInherit, PropagationFlags.None),
                (WellKnownSidType.BuiltinAdministratorsSid, FileSystemRights.ReadAttributes | FileSystemRights.ReadExtendedAttributes | FileSystemRights.ReadPermissions,
                    InheritanceFlags.ObjectInherit, PropagationFlags.InheritOnly));
            // Everything inside takes the folder's list, dropping any entries of its own.
            Icacls(log, Path.Combine(store.Directory, "*"), "/reset", "/T", "/C");
            RegistryAccess.EnablePrivilege("SeRestorePrivilege");
            RegistryAccess.EnablePrivilege("SeTakeOwnershipPrivilege");
            Icacls(log, store.Directory, "/setowner", "*S-1-5-18", "/T", "/C");
            SetOnly(store.TrayDirectory, (WellKnownSidType.LocalSystemSid, FileSystemRights.FullControl, Everything, PropagationFlags.None),
                (WellKnownSidType.BuiltinAdministratorsSid, FileSystemRights.Modify, Everything, PropagationFlags.None),
                (WellKnownSidType.BuiltinUsersSid, FileSystemRights.ReadAndExecute, Everything, PropagationFlags.None));
            PhoneKeyFolder.Lock(store.PhoneDirectory, log); // The reset above let administrators list it.
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Could not lock the data folder");
        }
    }

    /// <summary>
    /// Gives the folder back to administrators, after a parent has typed the PIN to pause FocusGuard, so any version's
    /// uninstaller can delete it. It is locked again when the pause ends or FocusGuard starts.
    /// </summary>
    public static void Unlock(Store store, ILogger log)
    {
        try
        {
            SetOnly(store.Directory, (WellKnownSidType.LocalSystemSid, FileSystemRights.FullControl, Everything, PropagationFlags.None),
                (WellKnownSidType.BuiltinAdministratorsSid, FileSystemRights.FullControl, Everything, PropagationFlags.None));
            // The phone keys have a list of their own that lets only SYSTEM in; they take the folder's instead.
            if (Directory.Exists(store.PhoneDirectory)) Icacls(log, store.PhoneDirectory, "/reset", "/T", "/C");
            Icacls(log, store.Directory, "/setowner", "*S-1-5-32-544", "/T", "/C");
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Could not unlock the data folder");
        }
    }

    private const InheritanceFlags Everything = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

    private static void SetOnly(string folder, params (WellKnownSidType Sid, FileSystemRights Rights, InheritanceFlags Inside, PropagationFlags How)[] entries)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var (sid, rights, inside, how) in entries)
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), rights, inside, how, AccessControlType.Allow));
        new DirectoryInfo(folder).SetAccessControl(security);
    }

    private static bool _refused;

    /// <summary>
    /// Runs Windows' tool for permissions. False when it couldn't be started, as something can block it: the caller then
    /// still does the parts that need no tool.
    /// </summary>
    internal static bool Icacls(ILogger log, string path, params string[] args)
    {
        var info = new ProcessStartInfo("icacls.exe") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add(path);
        foreach (var a in args) info.ArgumentList.Add(a);
        info.ArgumentList.Add("/Q");
        Process? started;
        try { started = Process.Start(info); }
        catch (System.ComponentModel.Win32Exception ex)
        {
            if (!_refused) log.LogWarning(ex, "Could not start icacls"); // Once: it is tried every few seconds.
            _refused = true;
            return false;
        }
        _refused = false;
        if (started is null) return false;
        using var p = started;
        var error = p.StandardError.ReadToEnd();
        p.StandardOutput.ReadToEnd();
        p.WaitForExit(30_000);
        if (p.ExitCode != 0) log.LogWarning("icacls {Path} failed ({Code}): {Error}", path, p.ExitCode, error.Trim());
        return true;
    }
}
