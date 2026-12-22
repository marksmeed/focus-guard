using System.IO.Compression;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Looks after FocusGuard's own program folder (C:\Program Files\FocusGuard). It is locked so only SYSTEM can change it,
/// and administrators and other users can only read and run it. When this version first starts, the service records
/// every file's size and time and keeps a copy of them in its own locked data folder. After that it checks once a minute,
/// and puts back any file that was deleted or changed, with an alert. Setup and uninstall unlock the folder first
/// (as an administrator, by taking ownership); updates run as SYSTEM, so they can always replace the files.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ProgramFolderGuard : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    private readonly LimiterRuntime _runtime;
    private readonly Store _store;
    private readonly ILogger<ProgramFolderGuard> _log;
    private readonly string _folder = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);

    public ProgramFolderGuard(LimiterRuntime runtime, Store store, ILogger<ProgramFolderGuard> log)
    {
        _runtime = runtime;
        _store = store;
        _log = log;
    }

    private string CopyFolder => Path.Combine(_store.Directory, "program");
    private string ManifestPath => Path.Combine(CopyFolder, "files.json");
    private string CopyPath => Path.Combine(CopyFolder, "files.zip");

    internal sealed record Entry(string Path, long Size, DateTime WrittenUtc);
    internal sealed record Manifest(string Version, List<Entry> Files);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Only when installed properly: not when run from a build folder or a test copy.
        if (!IsInstalledFolder()) return;
        try { await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken); } catch (OperationCanceledException) { return; }

        Lock();
        var manifest = LoadOrMake();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!_runtime.InMaintenance(TrustedClock.Now))
                {
                    // Setup unlocks the folder to copy itself in; lock it again once it's done.
                    if (!IsLocked()) Lock();
                    if (manifest is not null) CheckAndRepair(manifest);
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Could not check FocusGuard's program files");
            }
            try { await Task.Delay(Every, stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }

    private bool IsInstalledFolder()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return string.Equals(_folder, Path.Combine(programFiles, "FocusGuard"), StringComparison.OrdinalIgnoreCase);
    }

    private bool IsLocked()
    {
        var security = new DirectoryInfo(_folder).GetAccessControl();
        return security.AreAccessRulesProtected &&
               security.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner && owner.IsWellKnown(WellKnownSidType.LocalSystemSid);
    }

    /// <summary>SYSTEM full control; administrators and users read and run. Everything inside takes the folder's list.</summary>
    private void Lock()
    {
        try
        {
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            foreach (var (sid, rights) in new[]
                     {
                         (WellKnownSidType.LocalSystemSid, FileSystemRights.FullControl),
                         (WellKnownSidType.BuiltinAdministratorsSid, FileSystemRights.ReadAndExecute),
                         (WellKnownSidType.BuiltinUsersSid, FileSystemRights.ReadAndExecute),
                     })
                security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), rights,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            security.SetOwner(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null));
            new DirectoryInfo(_folder).SetAccessControl(security);
            DataFolderSecurity.Icacls(_log, Path.Combine(_folder, "*"), "/reset", "/T", "/C");
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Could not lock the program folder");
        }
    }

    /// <summary>The record and copy for this version, made now if there isn't one yet (just after an install or update).</summary>
    private Manifest? LoadOrMake()
    {
        var version = LimiterRuntime.AppVersion;
        try
        {
            if (File.Exists(ManifestPath) && File.Exists(CopyPath) &&
                JsonSerializer.Deserialize<Manifest>(File.ReadAllText(ManifestPath)) is { } saved && saved.Version == version)
                return saved;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "The record of FocusGuard's program files couldn't be read; making a new one");
        }

        try
        {
            Directory.CreateDirectory(CopyFolder);
            var files = new List<Entry>();
            foreach (var path in Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories))
            {
                var info = new FileInfo(path);
                files.Add(new Entry(Path.GetRelativePath(_folder, path), info.Length, info.LastWriteTimeUtc));
            }
            var temp = CopyPath + ".new";
            File.Delete(temp);
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
                foreach (var file in files)
                    zip.CreateEntryFromFile(Path.Combine(_folder, file.Path), file.Path.Replace('\\', '/'), CompressionLevel.Fastest);
            File.Move(temp, CopyPath, overwrite: true);
            var manifest = new Manifest(version, files);
            File.WriteAllText(ManifestPath, JsonSerializer.Serialize(manifest));
            _log.LogInformation("Recorded {Count} program files for version {Version}", files.Count, version);
            return manifest;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Could not record FocusGuard's program files");
            return null;
        }
    }

    private void CheckAndRepair(Manifest manifest)
    {
        var wrong = manifest.Files.Where(f =>
        {
            var info = new FileInfo(Path.Combine(_folder, f.Path));
            return !info.Exists || info.Length != f.Size || info.LastWriteTimeUtc != f.WrittenUtc;
        }).ToList();
        if (wrong.Count == 0) return;

        var putBack = 0;
        using (var zip = ZipFile.OpenRead(CopyPath))
            foreach (var file in wrong)
            {
                try
                {
                    var entry = zip.GetEntry(file.Path.Replace('\\', '/'));
                    if (entry is null) continue;
                    var target = Path.Combine(_folder, file.Path);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    entry.ExtractToFile(target, overwrite: true);
                    File.SetLastWriteTimeUtc(target, file.WrittenUtc);
                    putBack++;
                }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "Could not put back {File}", file.Path);
                }
            }
        Lock();
        var names = string.Join(", ", wrong.Take(3).Select(f => Path.GetFileName(f.Path))) + (wrong.Count > 3 ? $" and {wrong.Count - 3} more" : "");
        _runtime.Alert("program-files", "FocusGuard's files",
            putBack == wrong.Count
                ? $"Someone deleted or changed FocusGuard's program files ({names}). FocusGuard put them back."
                : $"Someone deleted or changed FocusGuard's program files ({names}). Some couldn't be put back: run FocusGuard Setup again to repair it.",
            TimeSpan.FromMinutes(30));
    }
}
