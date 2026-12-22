using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using FocusGuard.Core;
using Microsoft.Win32;

namespace FocusGuard.Service;

/// <summary>
/// A second copy of FocusGuard's program, in C:\Program Files\FocusGuard Recovery, locked like the first. The startup
/// check (<see cref="StartupCheck"/>) runs from it, so it still works when the program folder is gone. The service
/// makes it, keeps it the same as the installed version, and puts it back if it is changed. The uninstaller removes it.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class RecoveryCopy
{
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "FocusGuard Recovery");

    /// <summary>
    /// The service's program under a name of its own, so a Windows setting that stops "FocusGuard.Service.exe" from
    /// starting doesn't stop the startup check too.
    /// </summary>
    public const string ExeName = "FocusGuard.Recovery.exe";
    private const string ServiceExeName = "FocusGuard.Service.exe";
    private const string RecordName = "recovery.json";

    public static string Exe => Path.Combine(Folder, ExeName);
    private static string RecordPath => Path.Combine(Folder, RecordName);

    /// <summary>In the data folder: the version whose copy and task were made, so that only a later change is reported.</summary>
    private static string MadePath(string dataFolder) => Path.Combine(dataFolder, "recovery-made.txt");

    public static bool WasMade(string dataFolder)
    {
        try { return File.ReadAllText(MadePath(dataFolder)).Trim() == LimiterRuntime.AppVersion; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public static void NoteMade(string dataFolder) => File.WriteAllText(MadePath(dataFolder), LimiterRuntime.AppVersion);

    /// <summary>A parent has paused FocusGuard, perhaps to remove it, so finding no copy afterwards is nothing to report.</summary>
    public static void ForgetMade(string dataFolder)
    {
        try { File.Delete(MadePath(dataFolder)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// A second mark that a parent typed the PIN to let FocusGuard be removed, beside the one in the registry. Older
    /// uninstallers don't know about this folder, so it is still here if they take the registry's away.
    /// </summary>
    private static readonly string RemovalMark = Path.Combine(Folder, "removal-allowed.txt");

    public static bool IsRemovalAllowed() => File.Exists(RemovalMark);

    public static void AllowRemoval(ILogger log)
    {
        if (!Directory.Exists(Folder)) return;
        try { File.WriteAllText(RemovalMark, ""); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.LogWarning(ex, "Could not note that FocusGuard may be removed"); }
    }

    public static void EndRemoval()
    {
        try { if (File.Exists(RemovalMark)) File.Delete(RemovalMark); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The record of the files in the copy, or null when it isn't complete.</summary>
    public static ProgramFolderGuard.Manifest? Record()
    {
        try { return File.Exists(RecordPath) ? JsonSerializer.Deserialize<ProgramFolderGuard.Manifest>(File.ReadAllText(RecordPath)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private static readonly Dictionary<string, string?> Keys = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Makes the copy the same as the installed version. Returns true when something had to be put right.</summary>
    public static bool Ensure(ProgramFolderGuard.Manifest manifest, string zipPath, ILogger log)
    {
        var changed = false;
        if (!Directory.Exists(Folder))
        {
            Directory.CreateDirectory(Folder);
            Keys.Clear();
            changed = true;
        }
        if (!ProgramFolderGuard.IsLocked(Folder))
        {
            ProgramFolderGuard.Lock(log, Folder);
            changed = true;
        }

        var files = manifest.Files.Select(f => (f.Path, From: f)).ToList();
        if (manifest.Files.FirstOrDefault(f => string.Equals(f.Path, ServiceExeName, StringComparison.OrdinalIgnoreCase)) is { } service)
            files.Add((ExeName, service));
        var wrong = files.Where(f => !IsRight(f.Path, f.From.Sha256)).ToList();
        var record = JsonSerializer.Serialize(manifest);
        var recorded = File.Exists(RecordPath) && File.ReadAllText(RecordPath) == record;
        if (wrong.Count == 0 && recorded) return changed;

        KeepAtNextStart(log);
        // Without its record the copy isn't used, so one that is half done never is.
        File.Delete(RecordPath);
        using (var zip = ZipFile.OpenRead(zipPath))
            foreach (var (path, from) in wrong)
            {
                var target = Path.Combine(Folder, path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                (zip.GetEntry(from.Path.Replace('\\', '/')) ?? throw new FileNotFoundException(from.Path)).ExtractToFile(target, overwrite: true);
                if (!IsRight(path, from.Sha256)) throw new IOException($"{path} wasn't copied correctly");
            }
        File.WriteAllText(RecordPath, record);
        return true;
    }

    /// <summary>The file has these contents. It is only read again when its stamp has changed.</summary>
    private static bool IsRight(string path, string sha256)
    {
        var full = Path.Combine(Folder, path);
        var key = ProgramFiles.KeyFor(full);
        if (key is null) return false;
        if (Keys.TryGetValue(path, out var known) && known == key + sha256) return true;
        if (!ProgramFolderGuard.HasHash(full, sha256)) return false;
        Keys[path] = key + sha256;
        return true;
    }

    /// <summary>
    /// Removes the startup check: its task and its folder. Files in use (when it is the startup check itself that does
    /// this) go the next time Windows starts.
    /// </summary>
    public static void Remove(string dataFolder)
    {
        HealthTask.RemoveStartupCheck();
        ForgetMade(dataFolder);
        if (!Directory.Exists(Folder)) return;
        foreach (var file in Directory.GetFiles(Folder, "*", SearchOption.AllDirectories))
        {
            try { File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { DeleteAtNextStart(file); }
        }
        foreach (var folder in Directory.GetDirectories(Folder, "*", SearchOption.AllDirectories).OrderByDescending(f => f.Length).Append(Folder))
        {
            try { Directory.Delete(folder); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { DeleteAtNextStart(folder); }
        }
    }

    /// <summary>
    /// Files left by an earlier removal can be waiting to be deleted at the next start, which would now delete the new
    /// ones. Takes them off Windows' list.
    /// </summary>
    private static void KeepAtNextStart(ILogger log)
    {
        const string name = "PendingFileRenameOperations";
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager", writable: true);
            if (key?.GetValue(name) is not string[] pending || WindowsSettings.WithoutFolder(pending, Folder) is not { } kept) return;
            if (kept.Length == 0) key.DeleteValue(name, throwOnMissingValue: false);
            else key.SetValue(name, kept, RegistryValueKind.MultiString);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            log.LogWarning(ex, "Could not take the second copy off the list of files to delete at the next start");
        }
    }

    private static void DeleteAtNextStart(string path) => MoveFileEx(path, null, 4 /* MOVEFILE_DELAY_UNTIL_REBOOT */);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string from, string? to, int flags);
}
