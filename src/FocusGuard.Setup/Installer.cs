using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using System.Threading;
using FocusGuard.Core;
using Microsoft.Win32;
using FocusGuard.Service;

namespace FocusGuard.Setup;

/// <summary>What Setup finds on the PC when it starts.</summary>
internal enum PcState
{
    /// <summary>Never installed, or removed along with its settings.</summary>
    Fresh,
    /// <summary>Removed earlier but the settings were kept; reinstalling needs the old PIN.</summary>
    SettingsKept,
    /// <summary>Installed and running: Setup updates it in place, or removes it.</summary>
    Installed,
}

internal sealed class InstallOptions
{
    public InstallOptions(string pin, string? childAccount, bool startBlocking, bool harden, string? parentEmail = null, bool sendUnknown = false, bool sendSites = false)
    {
        SendSites = sendSites;
        SendUnknown = sendUnknown;
        ParentEmail = parentEmail;
        Pin = pin;
        ChildAccount = childAccount;
        StartBlocking = startBlocking;
        Harden = harden;
    }

    public string Pin { get; }
    public string? ChildAccount { get; }
    /// <summary>Skip learning, and start blocking once the running programs have been checked.</summary>
    public bool StartBlocking { get; }
    /// <summary>The parent said yes to sending the names of unknown programs.</summary>
    public bool SendUnknown { get; }
    /// <summary>The parent said yes to sending the names of unknown websites.</summary>
    public bool SendSites { get; }
    public bool Harden { get; }
    public string? ParentEmail { get; }
}

/// <summary>A reply from the FocusGuard service.</summary>
internal sealed class ServiceReply
{
    public ServiceReply(bool ok, string? error, bool answered = true, bool dropped = false, bool paused = false, bool parentAccount = false)
    {
        Ok = ok; Error = error; Answered = answered; Dropped = dropped; Paused = paused; ParentAccount = parentAccount;
    }

    public bool Answered { get; }
    /// <summary>The service took the request, and closed the connection without a reply.</summary>
    public bool Dropped { get; }
    /// <summary>FocusGuard says it is paused. Only a reply to "status" tells.</summary>
    public bool Paused { get; }
    /// <summary>The parent has a Windows account of their own. Only a reply to "status" tells.</summary>
    public bool ParentAccount { get; }
    public bool Ok { get; }
    public string? Error { get; }
}

/// <summary>
/// Does the work of installing, updating and removing FocusGuard. The same steps the old install.ps1 took,
/// now behind the Setup wizard. Progress goes to <see cref="Log"/>; failures throw with a message for the parent.
/// </summary>
internal sealed class Installer
{
    private const string EnforcerName = "FocusGuard";
    private const string GuardName = "FocusGuardGuard";
    private const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\FocusGuard";

    public static string InstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "FocusGuard");
    public static string DataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FocusGuard");
    private static string RecoveryDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "FocusGuard Recovery");
    private const string StartupCheckName = "FocusGuard Startup Check";
    private static string ServiceExe => Path.Combine(InstallDir, "FocusGuard.Service.exe");
    private static string TrayExe => Path.Combine(InstallDir, "FocusGuard.Tray.exe");
    private static string ConfigPath => Path.Combine(DataDir, "config.json");

    public event Action<string>? Log;

    public static string Version
    {
        get
        {
            var v = typeof(Installer).Assembly.GetName().Version ?? new Version(0, 0, 0, 0);
            return v.Revision <= 0 ? v.ToString(3) : v.ToString();
        }
    }

    public static PcState DetectState() =>
        ServiceExists(EnforcerName) ? PcState.Installed
        : File.Exists(ConfigPath) || SettingsCopyExists() ? PcState.SettingsKept
        : PcState.Fresh;

    /// <summary>
    /// The service keeps two protected copies of the settings in the registry and restores from them if the files are
    /// lost, so settings count as kept even without config.json.
    /// </summary>
    public static bool SettingsCopyExists() => new[] { @"SOFTWARE\FocusGuard\Settings", SpareKey }.Any(path =>
    {
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hklm.OpenSubKey(path);
            // Marked for removal: a parent removed FocusGuard with an older uninstaller, which leaves the spare behind.
            return key?.GetValue("Config") is string && key.GetValue("RemovalAllowed") is null;
        }
        catch (System.Security.SecurityException)
        {
            return true; // It's there, but only the service can open it.
        }
        catch (Exception)
        {
            return false;
        }
    });

    private const string SpareKey = @"SOFTWARE\FocusGuardRecovery";

    /// <summary>The Windows accounts that people sign in with, for the "which account is your child's" list.</summary>
    public static List<string> LocalAccounts()
    {
        var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Public", "Default", "Default User", "All Users", "defaultuser0", "WDAGUtilityAccount" };
        var usersDir = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ?? @"C:\Users";
        try
        {
            return Directory.GetDirectories(usersDir).Select(d => Path.GetFileName(d))
                .Where(n => !skip.Contains(n) && !n.StartsWith(".")).OrderBy(n => n).ToList();
        }
        catch
        {
            return new();
        }
    }

    /// <summary>A Windows account as the sign-in screen shows it: its name, Microsoft email and picture where there are some.</summary>
    public sealed class AccountInfo
    {
        /// <summary>The account's folder in C:\Users, which is what FocusGuard is told.</summary>
        public string Folder { get; set; } = "";
        public string Name { get; set; } = "";
        public string? Email { get; set; }
        public string? Picture { get; set; }
        /// <summary>The account running Setup, found by its SID rather than its folder name, as the two can differ.</summary>
        public bool IsCurrent { get; set; }
    }

    /// <summary>
    /// The accounts people sign in with, named as on the sign-in screen. Built from Windows' list of profiles; any
    /// folder in C:\Users that isn't on it still shows by its folder name, as before.
    /// </summary>
    public static List<AccountInfo> Accounts()
    {
        var found = new List<AccountInfo>();
        var folders = LocalAccounts();
        var me = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var profiles = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
            using var context = TryMachineContext();
            foreach (var sid in profiles?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                // People's accounts: local and Microsoft accounts (S-1-5-21-…) and work or school ones (S-1-12-1-…).
                if (!sid.StartsWith("S-1-5-21-") && !sid.StartsWith("S-1-12-1-")) continue;
                using var profile = profiles!.OpenSubKey(sid);
                var path = profile?.GetValue("ProfileImagePath") as string;
                if (string.IsNullOrEmpty(path)) continue;
                var folder = Path.GetFileName(Environment.ExpandEnvironmentVariables(path!).TrimEnd('\\'));
                var match = folders.FirstOrDefault(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase));
                if (match is null || found.Any(a => a.Folder == match)) continue;
                var email = Read(hklm, $@"SOFTWARE\Microsoft\IdentityStore\Cache\{sid}\IdentityCache\{sid}", "UserName");
                var picture = Read(hklm, $@"SOFTWARE\Microsoft\Windows\CurrentVersion\AccountPicture\Users\{sid}", "Image96");
                found.Add(new AccountInfo
                {
                    Folder = match,
                    Name = DisplayName(context, sid) ?? match,
                    Email = email is { } e && e.Contains("@") ? e : null,
                    Picture = picture is { } p && File.Exists(p) ? p : null,
                    IsCurrent = string.Equals(sid, me, StringComparison.OrdinalIgnoreCase),
                });
            }
        }
        catch (Exception)
        {
            // Windows wouldn't say: the folder names below still work.
        }
        foreach (var folder in folders.Where(f => found.All(a => !string.Equals(a.Folder, f, StringComparison.OrdinalIgnoreCase))))
            found.Add(new AccountInfo { Folder = folder, Name = folder, IsCurrent = me is null && string.Equals(folder, Environment.UserName, StringComparison.OrdinalIgnoreCase) });
        return found.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>One value, or null if it's missing or Windows refuses it, so one refused key doesn't hide the rest.</summary>
    private static string? Read(RegistryKey root, string path, string name)
    {
        try
        {
            using var key = root.OpenSubKey(path);
            return key?.GetValue(name) as string;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static System.DirectoryServices.AccountManagement.PrincipalContext? TryMachineContext()
    {
        try { return new System.DirectoryServices.AccountManagement.PrincipalContext(System.DirectoryServices.AccountManagement.ContextType.Machine); }
        catch (Exception) { return null; }
    }

    /// <summary>The full name the sign-in screen shows for a local or Microsoft account, if it has one.</summary>
    private static string? DisplayName(System.DirectoryServices.AccountManagement.PrincipalContext? context, string sid)
    {
        if (context is null) return null;
        try
        {
            using var user = System.DirectoryServices.AccountManagement.UserPrincipal.FindByIdentity(context, System.DirectoryServices.AccountManagement.IdentityType.Sid, sid);
            return user?.DisplayName is { Length: > 0 } name ? name : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Names of the members of the local Administrators group (found by its well-known SID, so it works in any language),
    /// or null if Windows wouldn't say.
    /// </summary>
    public static HashSet<string>? LocalAdministrators()
    {
        try
        {
            using var context = new System.DirectoryServices.AccountManagement.PrincipalContext(System.DirectoryServices.AccountManagement.ContextType.Machine);
            using var group = System.DirectoryServices.AccountManagement.GroupPrincipal.FindByIdentity(
                context, System.DirectoryServices.AccountManagement.IdentityType.Sid, "S-1-5-32-544");
            if (group is null) return null;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var member in group.GetMembers())
                using (member)
                    if (member.SamAccountName is { Length: > 0 } sam) names.Add(sam);
            return names;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Leaves a note for the tray app to open the Parent panel, so the parent can sort apps straight after Setup.
    /// The tray opens it once for any note newer than when it started (less two minutes).
    /// </summary>
    public static void AskTrayToOpenParent() => LeaveNote("open-parent.flag");

    /// <summary>The same for an example of what the child sees when an app is closed. Only the tray in this Windows session shows it.</summary>
    public static void AskTrayToShowExample() => LeaveNote($"show-example-{Process.GetCurrentProcess().SessionId}.flag");

    private static void LeaveNote(string name)
    {
        try
        {
            var tray = Path.Combine(DataDir, "tray");
            Directory.CreateDirectory(tray);
            File.WriteAllText(Path.Combine(tray, name), DateTime.UtcNow.ToString("O"));
        }
        catch { /* not important enough to fail Setup over */ }
    }

    /// <summary>
    /// Checks a PIN against settings kept from an earlier install. The program files are gone by then, so this runs
    /// the check from the FocusGuard copy inside this Setup, unpacked to a temporary folder.
    /// </summary>
    public static bool KeptPinMatches(string pin)
    {
        var temp = Path.Combine(Path.GetTempPath(), "FocusGuard-Setup-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            new Installer().ExtractPayload(temp);
            return RunExit(Path.Combine(temp, "FocusGuard.Service.exe"), "verify-pin -", pin) == 0;
        }
        finally
        {
            TryDelete(temp);
        }
    }

    public void Install(InstallOptions options, bool keepExistingSettings)
    {
        using (var payload = Payload.Open())
        {
            Step("Copying FocusCollie into Program Files…");
            StopTray();
            EndLeftOver();
            UnlockProgramDir();
            try { UpdateFiles.Put(payload.Files, payload.Write, InstallDir); }
            catch (UpdateFiles.BlockedException blocked)
            {
                throw new InvalidOperationException("FocusCollie didn’t install, because another program stopped " + Names(blocked) +
                    " from being replaced." + Advice, blocked);
            }
        }
        CopySetupIn();

        if (keepExistingSettings && (File.Exists(ConfigPath) || SettingsCopyExists()))
        {
            // The service keeps this folder locked; leave it as it is.
            Step("Keeping your settings from before.");
        }
        else
        {
            Step("Creating the settings folder…");
            if (Directory.Exists(DataDir)) UnlockDataDir();
            Directory.CreateDirectory(DataDir);
            // Open to SYSTEM and administrators while Setup writes the first settings. The service locks it when it
            // starts, so after that only FocusGuard itself can change it. Groups by SID, so any Windows language works.
            Run("icacls", $"\"{DataDir}\" /inheritance:r /grant:r *S-1-5-18:(OI)(CI)F *S-1-5-32-544:(OI)(CI)F /Q");
            var args = "configure --pin -";
            if (options.ChildAccount is { Length: > 0 } child) args += $" --user \"{child.Replace("\"", "")}\"";
            if (options.ParentEmail is { Length: > 0 } email) args += $" --email \"{email.Replace("\"", "")}\"";
            args += options.StartBlocking ? " --enabled" : " --learn";
            args += options.SendUnknown ? " --send-unknown yes" : " --send-unknown no";
            args += options.SendSites ? " --send-sites yes" : " --send-sites no";
            if (options.Harden) args += " --harden";
            if (RunExit(ServiceExe, args, options.Pin) != 0) throw new InvalidOperationException("Could not save the settings.");
        }

        Step("Creating the two FocusCollie services…");
        CreateService(EnforcerName, "enforcer", "FocusGuard", "Limits which apps and websites can be used, and when.");
        CreateService(GuardName, "guard", "FocusGuard Guard", "Keeps the FocusGuard service running.");
        StartService(EnforcerName);
        StartService(GuardName);
        if (keepExistingSettings)
        {
            // Removing FocusGuard paused it, and that is in the settings kept: end it now rather than when it runs out.
            Thread.Sleep(2000);
            if (!Send("endMaintenance", options.Pin).Ok) Step("Note: maintenance mode ends by itself within 30 minutes.");
        }

        Step("Starting the tray icon for every user at sign-in…");
        using (var run = Registry.LocalMachine.CreateSubKey(RunKey)) run.SetValue("FocusGuard", $"\"{TrayExe}\"");
        RegisterInAppsList();
        StartTray();
        Step("Done.");
    }

    public void Update(string pin)
    {
        // Read through before anything is stopped, so a damaged Setup changes nothing.
        using var payload = Payload.Open();
        // A new name each time. What goes back from it is checked against what is noted in memory.
        var oldFilesDir = InstallDir + " Previous " + Guid.NewGuid().ToString("N");
        try { Replace(pin, payload, oldFilesDir); }
        finally { TryDelete(oldFilesDir); }
    }

    /// <summary>The new version's files, straight from this Setup: they are never in a folder where they could be changed first.</summary>
    private sealed class Payload : IDisposable
    {
        private readonly ZipArchive _zip;
        private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Each file's path in the program folder and its SHA-256.</summary>
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

        private Payload(Stream stream)
        {
            _zip = new ZipArchive(stream, ZipArchiveMode.Read);
            var root = Path.GetFullPath(InstallDir) + Path.DirectorySeparatorChar;
            foreach (var entry in _zip.Entries.Where(e => !string.IsNullOrEmpty(e.Name)))
            {
                var target = Path.GetFullPath(Path.Combine(root, entry.FullName));
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue; // Never outside the program folder.
                var path = target.Substring(root.Length);
                using var file = entry.Open();
                using var sha = System.Security.Cryptography.SHA256.Create();
                Files[path] = sha.ComputeHash(file);
                _entries[path] = entry;
            }
        }

        public static Payload Open() => new(Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip")
            ?? throw new FileNotFoundException("This Setup doesn't contain FocusCollie. Download it again."));

        public void Write(string path, string target) => _entries[path].ExtractToFile(target, overwrite: true);
        public void Dispose() => _zip.Dispose();
    }

    private void Replace(string pin, Payload payload, string oldFilesDir)
    {
        WaitForOwnUpdate();
        Step("Asking FocusCollie to pause for the update…");
        var reply = Send("maintenance", pin, 15);
        if (!reply.Answered)
        {
            StartStopped();
            reply = Send("maintenance", pin, 15);
        }
        if (reply.Dropped) FinishPause(pin);
        else if (!reply.Ok) throw new InvalidOperationException(reply.Error ?? "FocusCollie refused.");
        Thread.Sleep(4000); // Let both watchdogs see maintenance mode.

        Exception? failed = null;
        var whole = true; // The program folder holds one version, not parts of two.
        try
        {
            WaitForOwnUpdate(); // One can have started just before the pause.
            Step("Stopping FocusCollie…");
            StopTray();
            StopService(GuardName);
            StopService(EnforcerName);
            Thread.Sleep(1500);
            EndLeftOver();

            Step("Copying the new version…");
            UnlockProgramDir();
            var oldFiles = UpdateFiles.In(InstallDir);
            UpdateFiles.Copy(oldFiles, InstallDir, oldFilesDir);
            whole = false;
            try
            {
                UpdateFiles.Put(payload.Files, payload.Write, InstallDir);
                whole = true;
            }
            catch (Exception)
            {
                Step("Putting the old version back…");
                UpdateFiles.Copy(oldFiles, oldFilesDir, InstallDir);
                whole = true;
                throw;
            }
            CopySetupIn();
        }
        catch (Exception ex)
        {
            failed = ex;
        }

        // Parts of two versions may not work together. The startup check has a whole one, and uses it once the pause is over.
        if (!whole)
        {
            LockServices();
            throw new InvalidOperationException("The update didn’t install, and Windows wouldn’t let the old version be put back. FocusCollie does that itself within 25 minutes; nothing is blocked until then." + Advice, failed);
        }

        // Whichever version is there now, FocusGuard has to run again.
        Step("Starting FocusCollie again…");
        try
        {
            StartService(EnforcerName);
            StartService(GuardName);
        }
        catch (Exception ex) when (failed is not null)
        {
            Step($"Note: FocusCollie didn't start ({ex.Message}).");
        }
        if (failed is not null) LockServices();
        Thread.Sleep(2000);
        reply = Send("endMaintenance", pin);
        if (!reply.Ok) Step("Note: maintenance mode ends by itself within 15 minutes.");
        StartTray();
        if (failed is UpdateFiles.BlockedException blocked)
            throw new InvalidOperationException("The update didn’t install, because another program stopped " +
                Names(blocked) + " from being replaced. The version you had is still there." + Advice, blocked);
        if (failed is not null) throw new InvalidOperationException($"The update didn’t install: {failed.Message}", failed);
        RegisterInAppsList();
        Step("Done. Your settings and apps list are unchanged.");
    }

    private static string Advice => $" {AntivirusHere() ?? "Security software"} can do this: check its rules for FocusCollie, restart the PC, and run Setup again.";

    /// <summary>The antivirus on this PC by the name it gives Windows, leaving out Windows' own, and one that is on first. Only for a message.</summary>
    private static string? AntivirusHere() =>
        PcFactsReader.Antivirus()?.Where(a => a.Name.IndexOf("Defender", StringComparison.OrdinalIgnoreCase) < 0)
            .OrderBy(a => a.State == "on" ? 0 : 1).Select(a => a.Name).FirstOrDefault();

    private static string Names(UpdateFiles.BlockedException blocked) =>
        string.Join(", ", blocked.Files.Take(3).Select(f => Path.GetFileName(f)));

    /// <summary>
    /// Ends a FocusGuard program that still runs from the program folder after it was asked to stop, such as one that
    /// hangs. It would keep its own file in use, so that it couldn't be replaced.
    /// </summary>
    private void EndLeftOver()
    {
        var program = InstallDir + Path.DirectorySeparatorChar;
        // The services run as SYSTEM, and Windows only lets an administrator end those with this right turned on.
        try { Process.EnterDebugMode(); }
        catch (System.ComponentModel.Win32Exception ex) { Step($"Note: Setup may not end what hangs ({ex.Message})."); }
        try
        {
            foreach (var name in new[] { "FocusGuard.Service", "FocusGuard.Tray" })
                foreach (var p in Process.GetProcessesByName(name))
                    using (p)
                    {
                        if (PathOf(p.Id)?.StartsWith(program, StringComparison.OrdinalIgnoreCase) != true) continue;
                        try
                        {
                            if (p.WaitForExit(5000)) continue;
                            p.Kill();
                            Step($"Note: {name} was still running, so Setup ended it.");
                            p.WaitForExit(5000);
                        }
                        catch (InvalidOperationException) { /* closed already */ }
                        catch (System.ComponentModel.Win32Exception ex) { Step($"Note: {name} is still running, and Setup couldn't end it ({ex.Message})."); }
                    }
        }
        finally
        {
            try { Process.LeaveDebugMode(); } catch (System.ComponentModel.Win32Exception) { /* it wasn't on */ }
        }
    }

    /// <summary>FocusGuard may be installing an update itself. Two at once would leave parts of both.</summary>
    private void WaitForOwnUpdate()
    {
        for (var waited = 0; IsUpdatingItself(); waited++)
        {
            if (waited == 0) Step("FocusCollie is installing an update itself. Waiting for it to finish…");
            if (waited >= 300) throw new InvalidOperationException("FocusCollie is still installing an update itself. Restart the PC, wait 10 minutes, and run Setup again if it is still needed.");
            Thread.Sleep(2000);
        }
    }

    private static bool IsUpdatingItself()
    {
        var updates = Path.Combine(DataDir, "updates") + Path.DirectorySeparatorChar;
        var found = false;
        foreach (var p in Process.GetProcessesByName("FocusGuard.Service"))
            using (p) found |= PathOf(p.Id)?.StartsWith(updates, StringComparison.OrdinalIgnoreCase) == true;
        return found;
    }

    private static string? PathOf(int processId)
    {
        var handle = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, processId);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var path = new System.Text.StringBuilder(1024);
            var length = path.Capacity;
            return QueryFullProcessImageName(handle, 0, path, ref length) ? path.ToString() : null;
        }
        finally { CloseHandle(handle); }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(int access, bool inherit, int processId);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, System.Text.StringBuilder path, ref int length);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>
    /// Versions up to 0.9.5 can't finish a pause on a PC where they can't start Windows' own tools: they check the PIN and
    /// pause, but then don't answer, and leave their services locked. Setup does the rest of it, and only if FocusGuard
    /// says that it paused.
    /// </summary>
    private void FinishPause(string pin)
    {
        _lockAgain = !MayStop(EnforcerName);
        if (!Send("status", "").Paused)
            throw new InvalidOperationException("FocusCollie didn’t answer when Setup asked it to pause, so nothing was changed. Restart the PC and run Setup again.");
        Step("FocusCollie paused but couldn’t get ready for the update. Setup is doing that…");
        const string task = "FocusCollie Setup";
        var file = InstallDir + " Task " + Guid.NewGuid().ToString("N") + ".xml";
        try
        {
            var sc = Path.Combine(Environment.SystemDirectory, "sc.exe");
            // Only the SYSTEM account may do this. The same permissions as the service gives itself for a pause.
            var actions = string.Concat(new[] { EnforcerName, GuardName }.Select(name =>
                $"<Exec><Command>{sc}</Command><Arguments>sdset {name} {OpenPermissions}</Arguments></Exec>"));
            File.WriteAllText(file, $"""
                <?xml version="1.0" encoding="UTF-16"?>
                <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
                  <Principals><Principal id="Author"><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
                  <Settings>
                    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                    <ExecutionTimeLimit>PT1M</ExecutionTimeLimit>
                  </Settings>
                  <Actions Context="Author">{actions}</Actions>
                </Task>
                """, System.Text.Encoding.Unicode);
            Run("schtasks.exe", $"/Create /TN \"{task}\" /XML \"{file}\" /F", mustSucceed: true);
            Run("schtasks.exe", $"/Run /TN \"{task}\"", mustSucceed: true);
            for (var waited = 0; waited < 30 && !(MayStop(EnforcerName) && MayStop(GuardName)); waited++) Thread.Sleep(1000);
            if (!MayStop(EnforcerName) || !MayStop(GuardName)) throw new InvalidOperationException("Windows didn’t allow it.");
        }
        catch (Exception ex)
        {
            LockServices();
            Send("endMaintenance", pin); // Nothing goes in, so blocking comes back now.
            throw new InvalidOperationException("FocusCollie couldn’t get ready for the update, so nothing was changed." + Advice, ex);
        }
        finally
        {
            Run("schtasks.exe", $"/Delete /TN \"{task}\" /F");
            try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* only the text above */ }
        }
    }

    private bool _lockAgain;

    /// <summary>After an update that didn't go in: the old version can't lock its services again, so Setup does, if it opened them.</summary>
    private void LockServices()
    {
        if (!_lockAgain) return;
        foreach (var name in new[] { EnforcerName, GuardName }) Run("sc.exe", $"sdset {name} {LockedPermissions}");
    }

    /// <summary>The same as ServiceSecurity.Hardened in the service.</summary>
    private const string LockedPermissions =
        "D:(A;;CCLCSWRPWPDTLOCRSDRCWDWO;;;SY)(A;;CCLCSWLOCRRC;;;BA)(A;;CCLCSWLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)";

    /// <summary>The same as ServiceSecurity.Default in the service: Windows' usual permissions, so that Setup can stop it.</summary>
    private const string OpenPermissions =
        "D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)";

    /// <summary>Whether Windows would let Setup stop this service. It isn't stopped here.</summary>
    private static bool MayStop(string name)
    {
        var manager = OpenSCManager(null, null, 0x1 /* SC_MANAGER_CONNECT */);
        if (manager == IntPtr.Zero) return false;
        var service = OpenService(manager, name, 0x20 /* SERVICE_STOP */);
        if (service != IntPtr.Zero) CloseServiceHandle(service);
        CloseServiceHandle(manager);
        return service != IntPtr.Zero;
    }

    [System.Runtime.InteropServices.DllImport("advapi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr OpenSCManager(string? machine, string? database, uint access);
    [System.Runtime.InteropServices.DllImport("advapi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr OpenService(IntPtr manager, string name, uint access);
    [System.Runtime.InteropServices.DllImport("advapi32.dll")]
    private static extern bool CloseServiceHandle(IntPtr handle);

    /// <summary>
    /// FocusGuard isn't answering, and only it can check the PIN. Its startup check puts right what keeps it from running;
    /// it runs every few minutes anyway, so this only asks for it now.
    /// </summary>
    private void StartStopped()
    {
        Step("FocusCollie isn’t answering. Starting it again, which can take a few minutes…");
        try
        {
            StartService(EnforcerName); // Windows only lets Setup do this while FocusGuard is paused, such as after an update that failed.
            StartService(GuardName);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ServiceProcess.TimeoutException) { /* the startup check may manage */ }
        Run("schtasks.exe", $"/Run /TN \"{StartupCheckName}\"");
        for (var waited = 0; waited < 100; waited++)
        {
            Thread.Sleep(3000);
            if (Send("status", "").Answered) return;
        }
        throw new InvalidOperationException("FocusCollie isn’t answering and couldn’t be started." + Advice);
    }

    /// <summary>Whether the child's Windows account was made an ordinary one with FocusGuard. Can take a few seconds.</summary>
    public static bool HasParentAccount() => Send("status", "").ParentAccount;

    /// <param name="restoreAccounts">Make the child's Windows account an administrator again first, as only the running service knows which it was.</param>
    public void Uninstall(string pin, bool keepSettings, bool restoreAccounts = false)
    {
        if (restoreAccounts)
        {
            Step("Making your child’s account an administrator again…");
            var back = Send("undoParentAccount", pin);
            if (!back.Ok) throw new InvalidOperationException((back.Error ?? "FocusCollie couldn’t change the accounts.") + " Nothing was removed.");
        }
        Step("Asking FocusCollie to pause so it can be removed…");
        var reply = Send("maintenance", pin, 30);
        if (!reply.Answered)
        {
            // A FocusGuard that doesn't answer can't lift what it asked Windows to refuse, so that goes first.
            var program = Path.Combine(InstallDir, "FocusGuard.Service.exe");
            try { if (File.Exists(program)) Run(program, "clear-app-rules"); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException) { /* a damaged file mustn't stop the removal */ }
            StartStopped();
            reply = Send("maintenance", pin, 30);
        }
        if (reply.Dropped)
        {
            Send("endMaintenance", pin); // It can have paused all the same.
            throw new InvalidOperationException("FocusCollie couldn’t pause, so nothing was removed. Run this Setup again and choose Update, then remove FocusCollie." + Advice);
        }
        if (!reply.Ok) throw new InvalidOperationException(reply.Error ?? "FocusCollie refused.");
        Thread.Sleep(4000);

        Step("Stopping and removing the services…");
        StopTray();
        foreach (var name in new[] { GuardName, EnforcerName })
        {
            StopService(name);
            Run("sc.exe", $"delete {name}");
        }
        using (var run = Registry.LocalMachine.OpenSubKey(RunKey, writable: true)) run?.DeleteValue("FocusGuard", throwOnMissingValue: false);
        Run("schtasks.exe", "/Delete /TN \"FocusGuard Health Check\" /F");
        RemoveStartupCheck();
        // Take FocusGuard's website rules out of the browsers, and put back any lists this PC had before.
        var service = Path.Combine(InstallDir, "FocusGuard.Service.exe");
        if (File.Exists(service)) Run(service, "remove-website-rules");
        Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        Thread.Sleep(2000);
        EndLeftOver();

        Step("Deleting the program files…");
        UnlockProgramDir();
        DeleteOrNote(InstallDir);
        if (!keepSettings)
        {
            Step("Deleting your settings and apps list…");
            UnlockDataDir();
            DeleteOrNote(DataDir);
            // The service's protected copies of the settings, so a fresh install really starts fresh.
            foreach (var path in new[] { @"SOFTWARE\FocusGuard", SpareKey })
            {
                try
                {
                    using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                    hklm.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
                }
                catch (Exception) { /* not there, or not allowed */ }
            }
            SettingsLeft = SettingsCopyExists();
        }
        DeleteHomeworkSignIns();
        // The services' Safe Mode entries go whether or not settings are kept.
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            foreach (var mode in new[] { "Minimal", "Network" })
                foreach (var name in new[] { "FocusGuard", "FocusGuardGuard" })
                    hklm.DeleteSubKeyTree($@"SYSTEM\CurrentControlSet\Control\SafeBoot\{mode}\{name}", throwOnMissingSubKey: false);
        }
        catch (Exception) { /* not there, or not allowed */ }
        // The record of Windows starts goes too, or a reinstall would report every start in between as missed.
        try
        {
            var boots = Path.Combine(DataDir, "boots.json");
            if (File.Exists(boots))
            {
                // Only this file is unlocked: the rest of the folder stays locked when settings are kept.
                Run("takeown.exe", $"/F \"{boots}\" /A");
                Run("icacls.exe", $"\"{boots}\" /grant *S-1-5-32-544:F");
                File.Delete(boots);
            }
        }
        catch (Exception) { /* not there, or not allowed */ }
        if (NotDeleted.Count > 0) Step($"FocusCollie has stopped, but couldn't be deleted from {string.Join(" or ", NotDeleted)}.");
        else if (SettingsLeft) Step("FocusCollie has been removed, but Windows wouldn't delete a copy of its settings.");
        else Step(keepSettings ? "FocusCollie has been removed. Your settings were kept." : "FocusCollie has been removed.");
    }

    /// <summary>The sign-ins to homework websites, in each account's own folder. They go even when the settings are kept.</summary>
    private void DeleteHomeworkSignIns()
    {
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var profiles = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
            foreach (var sid in profiles?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                using var profile = profiles!.OpenSubKey(sid);
                if (profile?.GetValue("ProfileImagePath") is not string { Length: > 0 } home) continue;
                var own = Path.Combine(Environment.ExpandEnvironmentVariables(home), "AppData", "Local", "FocusGuard");
                var folder = Path.Combine(own, "Homework");
                // A link here could point anywhere, and this runs as an administrator.
                if (!Directory.Exists(folder) || new[] { own, folder }.Any(f => (File.GetAttributes(f) & FileAttributes.ReparsePoint) != 0)) continue;
                // Its browser can take a few seconds to close after the tray has.
                for (var tries = 0; tries < 10 && Directory.Exists(folder); tries++)
                {
                    if (tries > 0) Thread.Sleep(1000);
                    try { Directory.Delete(folder, recursive: true); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* in use, or not allowed */ }
                }
                if (Directory.Exists(folder)) NotDeleted.Add(folder);
            }
        }
        catch (Exception) { /* Windows wouldn't say where the accounts are */ }
    }

    /// <summary>
    /// Removes what puts FocusGuard back when it is removed without the PIN: a scheduled task, and the second copy of the
    /// program that it runs from.
    /// </summary>
    private void RemoveStartupCheck()
    {
        Run("schtasks.exe", $"/End /TN \"{StartupCheckName}\"");
        Run("schtasks.exe", $"/Delete /TN \"{StartupCheckName}\" /F");
        if (!Directory.Exists(RecoveryDir)) return;
        Run("takeown", $"/F \"{RecoveryDir}\" /R /A /D Y");
        Run("icacls", $"\"{RecoveryDir}\" /reset /T /C /Q");
        DeleteOrNote(RecoveryDir);
    }

    /// <summary>
    /// The service locks the data folder so only it can change the settings. To remove or replace them, Setup (as an
    /// administrator) takes ownership and puts the folder back to normal permissions.
    /// </summary>
    private void UnlockDataDir()
    {
        if (Directory.Exists(DataDir)) TakeBack(DataDir);
    }

    /// <summary>
    /// Gives a locked folder back to administrators. One level at a time, because Windows can't look inside a folder
    /// before it has been taken back.
    /// </summary>
    private void TakeBack(string folder)
    {
        Take(folder);
        try
        {
            foreach (var file in Directory.GetFiles(folder)) Take(file);
            foreach (var inside in Directory.GetDirectories(folder))
                if ((File.GetAttributes(inside) & FileAttributes.ReparsePoint) == 0) TakeBack(inside);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the rest can still go */ }

        void Take(string path)
        {
            Run("takeown", $"/F \"{path}\" /A");
            Run("icacls", $"\"{path}\" /reset /C /Q");
        }
    }

    /// <summary>
    /// The service locks the program folder so only SYSTEM can change it. Setup (as an administrator) takes ownership
    /// and puts it back to normal permissions before copying a new version or removing it. The service locks it again.
    /// </summary>
    private void UnlockProgramDir()
    {
        if (!Directory.Exists(InstallDir)) return;
        Run("takeown", $"/F \"{InstallDir}\" /R /A /D Y");
        Run("icacls", $"\"{InstallDir}\" /reset /T /C /Q");
    }

    private void Step(string message) => Log?.Invoke(message);

    internal void ExtractPayload(string target)
    {
        using var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip");
        if (payload is not null)
        {
            using var zip = new ZipArchive(payload, ZipArchiveMode.Read);
            foreach (var entry in zip.Entries)
            {
                var dest = Path.GetFullPath(Path.Combine(target, entry.FullName));
                if (!dest.StartsWith(Path.GetFullPath(target) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    continue; // Never write outside the install folder.
                if (string.IsNullOrEmpty(entry.Name)) { Directory.CreateDirectory(dest); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                Retry(() => entry.ExtractToFile(dest, overwrite: true));
            }
            return;
        }

        // A developer build without the bundled files: copy from the folder Setup runs in.
        var source = AppDomain.CurrentDomain.BaseDirectory;
        if (!File.Exists(Path.Combine(source, "FocusGuard.Service.exe")))
            throw new FileNotFoundException("This Setup doesn't contain FocusCollie. Download it again.");
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(target, file.Substring(source.TrimEnd('\\').Length + 1));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            Retry(() => File.Copy(file, dest, overwrite: true));
        }
    }

    private static void Retry(Action action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { action(); return; }
            catch (IOException) when (attempt < 10) { Thread.Sleep(1000); }
            catch (UnauthorizedAccessException) when (attempt < 10) { Thread.Sleep(1000); }
        }
    }

    private void CreateService(string name, string role, string display, string description)
    {
        if (ServiceExists(name)) Run("sc.exe", $"delete {name}");
        var binPath = $"\\\"{ServiceExe}\\\" --role {role}";
        Run("sc.exe", $"create {name} binPath= \"{binPath}\" start= auto DisplayName= \"{display}\"", mustSucceed: true);
        Run("sc.exe", $"description {name} \"{description}\"");
        Run("sc.exe", $"failure {name} reset= 60 actions= restart/1000/restart/1000/restart/1000");
    }

    private static bool ServiceExists(string name) => ServiceController.GetServices().Any(s => s.ServiceName == name);

    private static void StartService(string name)
    {
        using var sc = new ServiceController(name);
        if (sc.Status == ServiceControllerStatus.Running) return;
        if (sc.Status != ServiceControllerStatus.StartPending) sc.Start();
        sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(45));
    }

    /// <summary>
    /// Stops a service. One that hangs is ended instead. Windows starts an ended service again after a second, so it is
    /// looked at again then. If nothing helps, copying says which file is in use.
    /// </summary>
    private void StopService(string name)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (!ServiceExists(name) || TryStop(name)) return;
            EndLeftOver();
            Thread.Sleep(3000);
        }
    }

    private static bool TryStop(string name)
    {
        using var sc = new ServiceController(name);
        var limit = TimeSpan.FromSeconds(45);
        try
        {
            if (sc.Status == ServiceControllerStatus.StartPending) sc.WaitForStatus(ServiceControllerStatus.Running, limit);
            if (sc.Status is not (ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending))
            {
                // A service that works takes the request at once. Windows waits for one that hangs, on some PCs for
                // minutes, so that wait is left behind; it ends when the service is ended.
                var asked = System.Threading.Tasks.Task.Run(() =>
                {
                    using var own = new ServiceController(name);
                    own.Stop();
                });
                if (!asked.Wait(TimeSpan.FromSeconds(20))) return false;
            }
            sc.WaitForStatus(ServiceControllerStatus.Stopped, limit);
            return true;
        }
        // It hangs, or stopped by its own failure in between.
        catch (Exception ex) when (ex is InvalidOperationException or AggregateException or System.ServiceProcess.TimeoutException)
        {
            try { sc.Refresh(); return sc.Status == ServiceControllerStatus.Stopped; }
            catch (InvalidOperationException) { return false; }
        }
    }

    private static void StopTray()
    {
        foreach (var p in Process.GetProcessesByName("FocusGuard.Tray"))
        {
            try { p.Kill(); p.WaitForExit(5000); } catch { /* already closed */ }
            p.Dispose();
        }
    }

    /// <summary>Starts the tray icon as the signed-in user, not as administrator, by asking Explorer to open it.</summary>
    private static void StartTray()
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{TrayExe}\"") { UseShellExecute = false }); }
        catch { /* It starts at the next sign-in anyway. */ }
    }

    /// <summary>
    /// Copies this Setup into the program folder as the uninstaller, before the services start, so FocusGuard's record
    /// of its files is made after it (FocusGuard leaves this one file out of the record, as Setup may replace it).
    /// </summary>
    private void CopySetupIn()
    {
        try
        {
            var setupCopy = Path.Combine(InstallDir, "FocusGuard-Setup.exe");
            var self = Program.ExecutablePath;
            if (self is not null && !string.Equals(self, setupCopy, StringComparison.OrdinalIgnoreCase))
                File.Copy(self, setupCopy, overwrite: true);
        }
        catch (Exception ex)
        {
            Step($"Note: couldn't copy the uninstaller ({ex.Message}).");
        }
    }

    /// <summary>Shows FocusGuard in Settings > Apps, with this Setup (copied into Program Files) as its uninstaller.</summary>
    private void RegisterInAppsList()
    {
        try
        {
            var setupCopy = Path.Combine(InstallDir, "FocusGuard-Setup.exe");
            using var key = Registry.LocalMachine.CreateSubKey(UninstallKey);
            key.SetValue("DisplayName", "FocusCollie");
            key.SetValue("DisplayVersion", Version);
            key.SetValue("Publisher", "FocusCollie");
            key.SetValue("DisplayIcon", TrayExe);
            key.SetValue("InstallLocation", InstallDir);
            key.SetValue("UninstallString", $"\"{setupCopy}\"");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        catch (Exception ex)
        {
            Step($"Note: couldn't add FocusCollie to the Apps list ({ex.Message}).");
        }
    }

    /// <summary>Sends one command to the service over its pipe (one JSON line each way). PINs are digits only.</summary>
    private static ServiceReply Send(string command, string pin, int minutes = 0)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", "FocusGuard", PipeDirection.InOut);
            pipe.Connect(5000);
            var writer = new StreamWriter(pipe) { AutoFlush = true };
            var reader = new StreamReader(pipe);
            writer.WriteLine($"{{\"command\":\"{command}\",\"pin\":\"{pin}\",\"minutes\":{minutes}}}");
            var line = reader.ReadLine() ?? "";
            if (line.Length == 0) return new ServiceReply(false, "No reply from FocusCollie.", dropped: true);
            if (Regex.IsMatch(line, "\"ok\"\\s*:\\s*true"))
                return new ServiceReply(true, null, paused: Regex.IsMatch(line, "\"maintenanceUntil\"\\s*:\\s*\""), parentAccount: Regex.IsMatch(line, "\"parentAccountOn\"\\s*:\\s*true"));
            var error = Regex.Match(line, "\"error\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
            return new ServiceReply(false, error.Success ? Regex.Unescape(error.Groups[1].Value) : "No reply from FocusCollie.");
        }
        catch (Exception)
        {
            return new ServiceReply(false, "The FocusCollie service isn't answering. Restart the PC and run Setup again.", answered: false);
        }
    }

    /// <param name="input">A line written to the program's standard input, e.g. the PIN, so it never appears on a command line.</param>
    private static int RunExit(string file, string arguments, string? input = null)
    {
        using var p = Process.Start(new ProcessStartInfo(file, arguments)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardInput = input is not null,
        })!;
        if (input is not null)
        {
            p.StandardInput.WriteLine(input);
            p.StandardInput.Close();
        }
        p.WaitForExit(60_000);
        return p.HasExited ? p.ExitCode : -1;
    }

    private void Run(string file, string arguments, bool mustSucceed = false)
    {
        using var p = Process.Start(new ProcessStartInfo(file, arguments) { CreateNoWindow = true, UseShellExecute = false })!;
        p.WaitForExit(30_000);
        if (mustSucceed && p.ExitCode != 0) throw new InvalidOperationException($"{file} {arguments} failed (exit {p.ExitCode}).");
    }

    /// <summary>Folders that Windows wouldn't delete while removing FocusGuard.</summary>
    public List<string> NotDeleted { get; } = new();
    /// <summary>A protected copy of the settings is still there after a removal that should have deleted it.</summary>
    public bool SettingsLeft { get; private set; }

    private void DeleteOrNote(string dir)
    {
        TryDelete(dir);
        if (Directory.Exists(dir)) NotDeleted.Add(dir);
    }

    private static void TryDelete(string dir)
    {
        for (var attempt = 0; attempt < 5 && Directory.Exists(dir); attempt++)
        {
            try { Directory.Delete(dir, recursive: true); }
            catch { Thread.Sleep(1000); }
        }
    }
}
