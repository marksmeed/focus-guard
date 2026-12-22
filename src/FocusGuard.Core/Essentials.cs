namespace FocusGuard.Core;

/// <summary>The folders <see cref="Essentials"/> needs to know about on this PC.</summary>
public sealed record SystemFolders(string Windows, string InstallDir, string ProgramFiles = @"C:\Program Files", string ProgramData = @"C:\ProgramData",
    string ProgramFilesX86 = @"C:\Program Files (x86)");

/// <summary>
/// Processes that are never closed, whatever the rules say, because Windows or FocusGuard itself needs them.
/// Without this list, "blocked by default" would close the desktop, drivers and installers.
/// Every exemption is tied to the folder the program really lives in, so copying or renaming a program can't use it.
/// </summary>
public static class Essentials
{
    /// <summary>
    /// Folders inside the Windows folder that ordinary users can write to. Programs there are treated like any other,
    /// because anyone could have put them there.
    /// </summary>
    private static readonly string[] WritableWindowsFolders =
    {
        @"Temp", @"Tasks", @"tracing", @"debug", @"Registration\CRMLog", @"ServiceProfiles",
        @"System32\Tasks", @"System32\spool", @"System32\com\dmp", @"System32\FxsTmp", @"System32\Microsoft\Crypto",
        @"SysWOW64\Tasks", @"SysWOW64\com\dmp", @"SysWOW64\FxsTmp",
    };

    /// <summary>
    /// Programs in the Windows folder that open another computer, a whole other Windows, or web pages outside the
    /// website rules. They are treated like any other app: blocked unless the parent allows them.
    /// </summary>
    private static readonly HashSet<string> WindowsToolsTreatedAsApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "mstsc.exe", "msrdc.exe", "msra.exe", "quickassist.exe", "WindowsSandbox.exe", "WindowsSandboxClient.exe",
        "WindowsSandboxRemoteSession.exe", "vmconnect.exe", "hh.exe", "mshta.exe", "wsl.exe", "wslhost.exe",
        "wslg.exe", "bash.exe", "iexplore.exe", "msedgewebview2.exe",
    };

    /// <summary>OneDrive and the helpers it starts for syncing, sharing files with Office, and updating.</summary>
    private static readonly HashSet<string> OneDrivePrograms = new(StringComparer.OrdinalIgnoreCase)
    {
        "OneDrive.exe", "FileCoAuth.exe", "OneDrive.Sync.Service.exe", "OneDriveLauncher.exe", "OneDriveStandaloneUpdater.exe",
    };

    /// <summary>FocusGuard's own programs, the only ones exempt in its install folder.</summary>
    public static readonly HashSet<string> OwnPrograms = new(StringComparer.OrdinalIgnoreCase) { "FocusGuard.Service.exe", "FocusGuard.Tray.exe" };

    /// <summary>
    /// True when the process must never be closed: programs in the Windows folder (but not its writable corners),
    /// FocusGuard's own folder, Microsoft Defender's folders, and OneDrive.
    /// </summary>
    /// <param name="isOneDrive">Checks a program's signature and details. Null means don't exempt OneDrive.</param>
    public static bool IsEssential(string fullPath, SystemFolders folders, Func<string, bool>? isOneDrive = null)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return true; // Unknown path: we cannot judge it, so leave it alone.
        var path = fullPath.Replace('/', '\\');

        var exe = path.Split('\\').Last();
        // FocusGuard's own programs, by name and only directly in its folder: anything else put there is an ordinary app.
        if (IsUnder(path, folders.InstallDir))
            return OwnPrograms.Contains(exe) &&
                   string.Equals(path[..path.LastIndexOf('\\')], folders.InstallDir.Replace('/', '\\').TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        if (IsUnder(path, folders.Windows))
            return !WindowsToolsTreatedAsApps.Contains(exe) &&
                   !WritableWindowsFolders.Any(w => IsUnder(path, Path.Combine(folders.Windows, w)));

        if (IsUnder(path, Path.Combine(folders.ProgramData, @"Microsoft\Windows Defender")) ||
            IsUnder(path, Path.Combine(folders.ProgramFiles, "Windows Defender")) ||
            IsUnder(path, Path.Combine(folders.ProgramFiles, "Windows Defender Advanced Threat Protection")))
            return true;

        // OneDrive installs per user (in AppData) as well as in Program Files, so its folder alone proves nothing.
        if (OneDrivePrograms.Contains(exe) &&
            (path.Contains(@"\Microsoft\OneDrive\", StringComparison.OrdinalIgnoreCase) || path.Contains(@"\Microsoft OneDrive\", StringComparison.OrdinalIgnoreCase)))
            return isOneDrive?.Invoke(fullPath) == true;

        return false;
    }

    /// <summary>Older form, for callers that only know the Windows and install folders.</summary>
    public static bool IsEssential(string fullPath, string windowsDir, string installDir) =>
        IsEssential(fullPath, new SystemFolders(windowsDir, installDir));

    private static bool IsUnder(string path, string dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return false;
        var prefix = dir.Replace('/', '\\').TrimEnd('\\') + "\\";
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
