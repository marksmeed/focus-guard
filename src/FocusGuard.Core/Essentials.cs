namespace FocusGuard.Core;

/// <summary>
/// Processes that are never closed, whatever the rules say, because Windows or FocusGuard itself needs them.
/// Without this list, "blocked by default" would close the desktop, drivers and installers.
/// </summary>
public static class Essentials
{
    /// <summary>Program names allowed wherever they live. Kept short on purpose: anything here is a way round the rules.</summary>
    private static readonly HashSet<string> ExeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "FocusGuard.Tray.exe",
        "FocusGuard.Service.exe",
        "MsMpEng.exe",      // Microsoft Defender
        "NisSrv.exe",
        "SecurityHealthSystray.exe",
        "OneDrive.exe",
    };

    /// <summary>
    /// True when the process must never be closed. Everything under the Windows folder is exempt, as is
    /// FocusGuard's own install folder and the Windows Defender platform folder.
    /// </summary>
    public static bool IsEssential(string fullPath, string windowsDir, string installDir)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return true; // Unknown path: we cannot judge it, so leave it alone.

        var exe = Path.GetFileName(fullPath.Replace('/', '\\').Split('\\').Last());
        if (ExeNames.Contains(exe)) return true;

        return IsUnder(fullPath, windowsDir)
            || IsUnder(fullPath, installDir)
            || fullPath.Contains(@"\Microsoft\Windows Defender\", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsUnder(string path, string dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return false;
        var prefix = dir.TrimEnd('\\', '/') + "\\";
        return path.Replace('/', '\\').StartsWith(prefix.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);
    }
}
