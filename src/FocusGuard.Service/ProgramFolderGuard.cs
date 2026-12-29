using System.IO.Compression;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Looks after FocusGuard's own program folder (C:\Program Files\FocusGuard). It is locked so only SYSTEM can change it,
/// and administrators and other users can only read and run it. When a build first starts, the service records
/// every file's SHA-256 and keeps a copy of the files in its own locked data folder. After that it checks once a minute,
/// puts back any file that was deleted or changed (or the whole folder), and alerts the parent.
/// While a parent has turned on maintenance with the PIN (Setup and uninstall do this first) the folder is unlocked, so
/// any version of Setup can replace or remove it. Updates run as SYSTEM, so they can always replace the files.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ProgramFolderGuard : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan LockEvery = TimeSpan.FromSeconds(5);

    /// <summary>Setup copies itself in as the uninstaller and may replace it, so it isn't part of the record.</summary>
    internal const string SetupCopy = "FocusGuard-Setup.exe";

    private static readonly SecurityIdentifier System = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);
    private static readonly string Folder = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);

    private readonly LimiterRuntime _runtime;
    private readonly Store _store;
    private readonly ILogger<ProgramFolderGuard> _log;
    private readonly Dictionary<string, string?> _keys = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _extrasTold = new(StringComparer.OrdinalIgnoreCase);

    public ProgramFolderGuard(LimiterRuntime runtime, Store store, ILogger<ProgramFolderGuard> log)
    {
        _runtime = runtime;
        _store = store;
        _log = log;
    }

    /// <summary>The time since Windows started: a steady timer for how long ago something was done.</summary>
    private static TimeSpan SteadyNow => TimeSpan.FromMilliseconds(Environment.TickCount64);

    private string CopyFolder => Path.Combine(_store.Directory, "program");
    private string ManifestPath => Path.Combine(CopyFolder, "files.json");
    private string CopyPath => Path.Combine(CopyFolder, "files.zip");

    internal sealed record Entry(string Path, long Size, string Sha256);
    /// <param name="Version">The build the files belong to (<see cref="LimiterRuntime.AppBuild"/>).</param>
    internal sealed record Manifest(string Version, List<Entry> Files);

    /// <summary>Only when installed properly: not when run from a build folder or a test copy.</summary>
    private static bool IsInstalledFolder() =>
        string.Equals(Folder, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "FocusGuard"), StringComparison.OrdinalIgnoreCase);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!IsInstalledFolder()) return;
        // The zip code is loaded now, while its file is certainly there, in case it is the one that goes missing.
        using (var warm = new ZipArchive(new MemoryStream(), ZipArchiveMode.Create, leaveOpen: false)) warm.CreateEntry("x");
        _ = typeof(ZipFile).Assembly;
        try { await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken); } catch (OperationCanceledException) { return; }

        Manifest? manifest = null;
        TimeSpan? lastFull = null;
        TimeSpan? lockTried = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!_runtime.InMaintenance(TrustedClock.Now))
                {
                    if (!Directory.Exists(Folder)) RestoreFolder(manifest);
                    // The permissions are checked every few seconds (it is cheap), so a folder taken over is locked again
                    // before much can use the gap; the files themselves each minute.
                    // With only the owner missing, Windows' tool was refused, and trying it each time would keep the PC busy.
                    if (!IsLocked(Folder) && (!HasOwnList(Folder) || lockTried is not { } tried || SteadyNow - tried >= Every))
                    {
                        lockTried = SteadyNow;
                        Lock(_log, Folder);
                    }
                    if (lastFull is not { } last || SteadyNow - last >= Every)
                    {
                        lastFull = SteadyNow;
                        manifest ??= LoadOrMake(); // tried again each minute until it works
                        if (manifest is not null)
                        {
                            CheckAndRepair(manifest);
                            KeepStartupCheck(manifest);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Could not check FocusCollie's program files");
            }
            try { await Task.Delay(LockEvery, stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>Exactly SYSTEM (owner, full control), administrators and users (read and run), and nothing inherited.</summary>
    internal static bool IsLocked(string folder) => HasOwnList(folder, anyOwner: false);

    /// <param name="anyOwner">Whether another owner will do, with the rest as it should be.</param>
    private static bool HasOwnList(string folder, bool anyOwner = true)
    {
        DirectorySecurity security;
        try { security = new DirectoryInfo(folder).GetAccessControl(); }
        catch (UnauthorizedAccessException) { return false; } // SYSTEM was shut out: not locked as it should be

        if (!security.AreAccessRulesProtected || (!anyOwner && !System.Equals(security.GetOwner(typeof(SecurityIdentifier))))) return false;
        var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
        if (rules.Count != 3 || rules.Any(r => r.AccessControlType != AccessControlType.Allow || r.IsInherited)) return false;
        bool Has(SecurityIdentifier sid, FileSystemRights rights) =>
            rules.Any(r => sid.Equals(r.IdentityReference) && (r.FileSystemRights & ~FileSystemRights.Synchronize) == (rights & ~FileSystemRights.Synchronize));
        return Has(System, FileSystemRights.FullControl) && Has(Admins, FileSystemRights.ReadAndExecute) && Has(Users, FileSystemRights.ReadAndExecute);
    }

    /// <summary>SYSTEM owns everything and has full control; administrators and users read and run. Everything inside takes the folder's list.</summary>
    internal static void Lock(ILogger log, string folder)
    {
        try
        {
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            foreach (var (sid, rights) in new[] { (System, FileSystemRights.FullControl), (Admins, FileSystemRights.ReadAndExecute), (Users, FileSystemRights.ReadAndExecute) })
                security.AddAccessRule(new FileSystemAccessRule(sid, rights,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            // If someone took ownership and shut SYSTEM out, take ownership back first. With these two privileges turned on,
            // SYSTEM may set any owner and permissions whatever the folder's list says; setting the folder's list this way
            // also passes the new inherited permissions down to everything inside.
            try { RegistryAccess.EnablePrivilege("SeTakeOwnershipPrivilege"); } catch (Exception) { }
            try { RegistryAccess.EnablePrivilege("SeRestorePrivilege"); } catch (Exception) { }
            try { RegistryAccess.EnablePrivilege("SeBackupPrivilege"); } catch (Exception) { }
            // takeown makes Administrators the owner whatever the list says; then SYSTEM is made the owner.
            RunTakeown(log, folder);
            // Without the tool, only the folder's list is set: it then doesn't count as locked, so all of this is tried again.
            if (DataFolderSecurity.Icacls(log, folder, "/setowner", "*S-1-5-18")) security.SetOwner(System);
            new DirectoryInfo(folder).SetAccessControl(security);
            DataFolderSecurity.Icacls(log, Path.Combine(folder, "*"), "/setowner", "*S-1-5-18", "/T", "/C");
            DataFolderSecurity.Icacls(log, Path.Combine(folder, "*"), "/reset", "/T", "/C");
            DataFolderSecurity.Icacls(log, Path.Combine(folder, "*"), "/setowner", "*S-1-5-18", "/T", "/C");
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Could not lock the program folder");
        }
    }

    /// <summary>
    /// Maintenance (with the PIN) gives the folder back to administrators, so Setup or an older uninstaller can replace
    /// or remove it. It is locked again when maintenance ends.
    /// </summary>
    public static void Unlock(ILogger log)
    {
        if (!IsInstalledFolder() || !Directory.Exists(Folder)) return;
        try
        {
            DataFolderSecurity.Icacls(log, Folder, "/setowner", "*S-1-5-32-544");
            DataFolderSecurity.Icacls(log, Folder, "/reset");
            DataFolderSecurity.Icacls(log, Path.Combine(Folder, "*"), "/setowner", "*S-1-5-32-544", "/T", "/C");
            DataFolderSecurity.Icacls(log, Path.Combine(Folder, "*"), "/reset", "/T", "/C");
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Could not unlock the program folder for maintenance");
        }
    }

    internal static bool HasHash(string path, string sha256)
    {
        try { return File.Exists(path) && Hash(path) == sha256; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string Hash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    /// <summary>
    /// Everything inside a folder. A link to another folder is listed but not followed, so nothing outside is ever moved
    /// or deleted.
    /// </summary>
    internal static (List<string> Files, List<string> Folders) Inside(string folder)
    {
        var files = new List<string>(Directory.GetFiles(folder));
        var folders = new List<string>();
        foreach (var inside in Directory.GetDirectories(folder))
        {
            folders.Add(inside);
            if ((File.GetAttributes(inside) & FileAttributes.ReparsePoint) != 0) continue;
            var (moreFiles, moreFolders) = Inside(inside);
            files.AddRange(moreFiles);
            folders.AddRange(moreFolders);
        }
        return (files, folders);
    }

    private static IEnumerable<string> FilesInFolder() =>
        Directory.EnumerateFiles(Folder, "*", SearchOption.AllDirectories)
            .Where(p => !NotRecorded.Contains(Path.GetRelativePath(Folder, p), StringComparer.OrdinalIgnoreCase));

    private static readonly string[] NotRecorded = { SetupCopy, SelfCheckService.TestFile, SelfCheckService.NewTestFile };

    /// <summary>The record and copy for this build, made now if there isn't one yet (just after an install or update).</summary>
    private Manifest? LoadOrMake()
    {
        // Not just the version: Setup can replace one build with another that has the same number.
        var version = LimiterRuntime.AppBuild;
        try
        {
            if (File.Exists(ManifestPath) && File.Exists(CopyPath) &&
                JsonSerializer.Deserialize<Manifest>(File.ReadAllText(ManifestPath)) is { } saved && saved.Version == version)
                return saved;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "The record of FocusCollie's program files couldn't be read; making a new one");
        }

        try
        {
            Directory.CreateDirectory(CopyFolder);
            var files = FilesInFolder().Select(p => new Entry(Path.GetRelativePath(Folder, p), new FileInfo(p).Length, Hash(p))).ToList();
            var temp = CopyPath + ".new";
            File.Delete(temp);
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
                foreach (var file in files)
                    zip.CreateEntryFromFile(Path.Combine(Folder, file.Path), file.Path.Replace('\\', '/'), CompressionLevel.Fastest);
            // The copy must match the record: if a file changed while it was being made, try again next time.
            using (var check = ZipFile.OpenRead(temp))
                foreach (var file in files)
                {
                    using var s = check.GetEntry(file.Path.Replace('\\', '/'))!.Open();
                    if (Convert.ToHexString(SHA256.HashData(s)) != file.Sha256) throw new IOException($"{file.Path} changed while being copied");
                }
            File.Move(temp, CopyPath, overwrite: true);
            var manifest = new Manifest(version, files);
            File.WriteAllText(ManifestPath, JsonSerializer.Serialize(manifest));
            _log.LogInformation("Recorded {Count} program files for version {Version}", files.Count, version);
            return manifest;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Could not record FocusCollie's program files; will try again");
            return null;
        }
    }

    /// <summary>
    /// Keeps the second copy of the program and the scheduled task that runs the startup check from it. Nothing is said
    /// the first time they are made for a build, or after a parent paused FocusGuard.
    /// </summary>
    private void KeepStartupCheck(Manifest manifest)
    {
        var made = RecoveryCopy.WasMade(_store.Directory);
        if (RecoveryCopy.Ensure(manifest, CopyPath, _log) && made)
            _runtime.Alert("recovery-copy", "FocusCollie's files",
                "Someone deleted or changed the second copy of FocusCollie that puts it back if it's removed. It was put right.", TimeSpan.FromMinutes(30));

        if (made && _taskChecked is { } last && SteadyNow - last < TimeSpan.FromMinutes(5)) return; // Checking it runs a program.
        var wrong = HealthTask.EnsureStartupCheck(_log);
        if (wrong is { Fixed: false }) return; // Tried again next time.
        _taskChecked = SteadyNow;
        if (!made) RecoveryCopy.NoteMade(_store.Directory);
        else if (wrong is { } found)
            _runtime.Alert("startup-check", "FocusCollie", $"FocusCollie's startup check was {found.What}. It was put back.", TimeSpan.FromHours(1));
    }

    private TimeSpan? _taskChecked;

    private readonly ProgramRecord.Reported _reported = new();

    private void CheckAndRepair(Manifest manifest)
    {
        var wrong = new List<Entry>();
        var hashes = new List<(string Path, string? Hash)>();
        foreach (var file in manifest.Files)
        {
            var path = Path.Combine(Folder, file.Path);
            // The file's stamp changes whenever it is written or replaced; only then is it hashed again.
            var key = ProgramFiles.KeyFor(path);
            if (key is not null && _keys.TryGetValue(file.Path, out var known) && known == key) continue;
            // A file that can't be read (its permissions were changed, say) counts as wrong, and is put back.
            string? hash;
            try { hash = key is null ? null : Hash(path); }
            catch (Exception) { hash = null; }
            if (hash != file.Sha256)
            {
                wrong.Add(file);
                hashes.Add((file.Path, hash));
            }
            else _keys[file.Path] = key;
        }

        if (wrong.Count > 0)
        {
            Lock(_log, Folder);
            var putBack = PutBack(wrong);
            // Files in use can't be put back until FocusGuard restarts, and are found wrong again every minute until then.
            if (_reported.IsNews(hashes, putBack == wrong.Count, SteadyNow)) _runtime.Alert("program-files", "FocusCollie's files",
            putBack == wrong.Count
                ? $"Someone deleted or changed FocusCollie's program files ({Names(wrong.Select(f => f.Path))}). FocusCollie put them back."
                : $"Someone deleted or changed FocusCollie's program files ({Names(wrong.Select(f => f.Path))}). Some couldn't be put back: run FocusCollie Setup again to repair it.",
            TimeSpan.Zero);
        }
        else _reported.Clear();

        var recorded = new HashSet<string>(manifest.Files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
        List<string> found;
        try { found = FilesInFolder().ToList(); }
        catch (Exception) { return; } // a folder inside can't be read yet; it is locked again next time
        var newExtras = found.Select(p => Path.GetRelativePath(Folder, p)).Where(p => !recorded.Contains(p)).Where(_extrasTold.Add).ToList();
        if (newExtras.Count > 0)
            _runtime.Alert("program-files-added", "FocusCollie's files",
                $"Files were added to FocusCollie's program folder: {Names(newExtras)}. They aren't part of FocusCollie.", TimeSpan.FromMinutes(30));
    }

    private static void RunTakeown(ILogger log, string path)
    {
        try
        {
            using var p = global::System.Diagnostics.Process.Start(new global::System.Diagnostics.ProcessStartInfo("takeown.exe", $"/F \"{path}\" /A")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true });
            p?.StandardOutput.ReadToEnd();
            p?.WaitForExit(30_000);
        }
        catch (Exception ex) { log.LogDebug(ex, "takeown failed"); }
    }

    private static string Names(IEnumerable<string> paths)
    {
        var list = paths.ToList();
        return string.Join(", ", list.Take(3).Select(Path.GetFileName)) + (list.Count > 3 ? $" and {list.Count - 3} more" : "");
    }

    private int PutBack(IEnumerable<Entry> files)
    {
        var putBack = 0;
        using var zip = ZipFile.OpenRead(CopyPath);
        foreach (var file in files)
        {
            try
            {
                var entry = zip.GetEntry(file.Path.Replace('\\', '/'));
                if (entry is null) continue;
                var target = Path.Combine(Folder, file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: true);
                if (Hash(target) != file.Sha256) continue;
                _keys[file.Path] = ProgramFiles.KeyFor(target);
                putBack++;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Could not put back {File}", file.Path);
            }
        }
        return putBack;
    }

    /// <summary>The whole folder was removed or renamed: make it again from the copy.</summary>
    private void RestoreFolder(Manifest? manifest)
    {
        manifest ??= File.Exists(ManifestPath) ? JsonSerializer.Deserialize<Manifest>(File.ReadAllText(ManifestPath)) : null;
        if (manifest is null || !File.Exists(CopyPath)) return;
        Directory.CreateDirectory(Folder);
        Lock(_log, Folder);
        var putBack = PutBack(manifest.Files);
        _runtime.Alert("program-files", "FocusCollie's files",
            $"FocusCollie's program folder was removed or renamed. FocusCollie made it again ({putBack} of {manifest.Files.Count} files).", TimeSpan.FromMinutes(30));
    }
}
