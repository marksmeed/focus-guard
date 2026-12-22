namespace FocusGuard.Core;

/// <summary>Windows settings, outside FocusGuard's own, that decide whether its programs can start.</summary>
public static class WindowsSettings
{
    private static readonly string[] Prefixes = { "DOTNET_", "COMPlus_", "CORECLR_" };

    /// <summary>Names developers' PCs often have, which change nothing for FocusGuard.</summary>
    private static readonly string[] Harmless =
    {
        "DOTNET_CLI_", "DOTNET_ROOT", "DOTNET_NOLOGO", "DOTNET_ENVIRONMENT", "DOTNET_HOST_PATH", "DOTNET_INSTALL_DIR", "DOTNET_MULTILEVEL_LOOKUP",
        "DOTNET_ROLL_FORWARD", "DOTNET_SKIP_FIRST_TIME_EXPERIENCE", "DOTNET_ADD_GLOBAL_TOOLS_TO_PATH", "DOTNET_GENERATE_ASPNET_CERTIFICATE",
        "DOTNET_USE_POLLING_FILE_WATCHER", "DOTNET_WATCH_", "DOTNET_RUNNING_IN_CONTAINER", "DOTNET_UPGRADEASSISTANT_",
    };

    /// <summary>
    /// True for an environment variable that changes how every .NET program on the PC runs, FocusGuard's included. One
    /// for the whole PC isn't something a family's PC needs.
    /// </summary>
    public static bool ChangesDotNet(string name) =>
        Prefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase)) &&
        !Harmless.Any(h => name.StartsWith(h, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Windows' list of files to move or delete at the next start, without those in a folder. The list is in pairs: a
    /// file, and where it goes (empty to delete it). Null when nothing needs to change.
    /// </summary>
    public static string[]? WithoutFolder(string[] pending, string folder)
    {
        if (pending.Length % 2 != 0) return null; // not a list this understands
        bool Inside(string path)
        {
            if (path.StartsWith(@"\??\", StringComparison.Ordinal)) path = path[4..];
            return string.Equals(path, folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder + '\\', StringComparison.OrdinalIgnoreCase);
        }
        var kept = pending.Chunk(2).Where(pair => !Inside(pair[0])).SelectMany(pair => pair).ToArray();
        return kept.Length == pending.Length ? null : kept;
    }
}
