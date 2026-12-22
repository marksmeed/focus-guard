using System.Collections.Concurrent;
using System.Diagnostics;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>Reads who signed a program, what its file details say and who owns it, remembering the answers until the file changes.</summary>
internal static class ProgramFiles
{
    public static readonly SystemFolders Folders = new(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows), AppContext.BaseDirectory,
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));

    private static readonly ProgramLookup Lookup = new(FactsFor, NativeMethods.TrustedPackageFolder);
    private static readonly ConcurrentDictionary<string, ProgramFacts> Facts = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, bool> Placed = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ProgramFacts Unknown = new(null, "");

    /// <summary>True for a background program Windows or the hardware needs (see <see cref="PcHelpers"/>).</summary>
    public static bool IsHelper(string path) => PcHelpers.IsHelper(path, Folders, Lookup);

    /// <summary>The same for a running program, which in a Store package must have been started as part of that package.</summary>
    public static bool IsHelper(int processId, string path) =>
        IsHelper(path) && (PcHelpers.PackageOf(path, Folders) is not { } package ||
                           string.Equals(NativeMethods.PackageOfProcess(processId), package, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The program a running WebView2 belongs to, when that is one whose web content may be shown: one of Windows' own, a
    /// helper, or an app that <paramref name="isAllowed"/> says the rules allow now. Null otherwise.
    /// </summary>
    public static string? AllowedWebViewHost(int processId, Func<string, bool> isAllowed)
    {
        var parents = NativeMethods.ParentIds();
        var hostId = 0;
        RunningProgram? Look(int id)
        {
            hostId = id;
            return parents.TryGetValue(id, out var parent) && NativeMethods.GetProcessStart(id) is { } started
                ? new RunningProgram(parent, started, NativeMethods.GetProcessPath(id)) : null;
        }
        if (PcHelpers.WebViewHost(processId, Look)?.Path is not { } host) return null;
        var fine = PcHelpers.IsWindowsWebViewHost(host, Folders) ? !PlacedByPerson(host) : IsHelper(hostId, host) || isAllowed(host);
        return fine ? host : null;
    }

    /// <summary>
    /// Windows' own files belong to TrustedInstaller or SYSTEM. True for one that belongs to an administrator or a user,
    /// so was put there by a person. False when the owner can't be read. Only for the Windows folder: Store packages that
    /// an administrator installed belong to Administrators, however genuine they are.
    /// </summary>
    public static bool PlacedByPerson(string path)
    {
        if (KeyFor(path) is not { } key) return false;
        if (Placed.TryGetValue(key, out var known)) return known;
        var placed = false;
        try
        {
            var owner = new FileInfo(path).GetAccessControl().GetOwner(typeof(System.Security.Principal.SecurityIdentifier))?.Value;
            placed = owner is not null && (owner == "S-1-5-32-544" || owner.StartsWith("S-1-5-21-", StringComparison.Ordinal) ||
                                           owner.StartsWith("S-1-12-1-", StringComparison.Ordinal));
        }
        catch
        {
            // Can't read the owner: say nothing.
        }
        if (Placed.Count > 5000) Placed.Clear();
        return Placed[key] = placed;
    }

    public static ProgramFacts FactsFor(string path)
    {
        if (KeyFor(path) is not { } key) return Unknown;
        if (Facts.TryGetValue(key, out var known)) return known;
        var details = "";
        try
        {
            var v = FileVersionInfo.GetVersionInfo(path);
            details = string.Join(" | ", v.FileDescription, v.ProductName, v.OriginalFilename, v.InternalName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // No details to read.
        }
        if (Facts.Count > 5000) Facts.Clear();
        return Facts[key] = new ProgramFacts(NativeMethods.TrustedPublisher(path), details);
    }

    /// <summary>Changes when the file is replaced: its path, size and dates. Null when there is no such file.</summary>
    private static string? KeyFor(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? $"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{info.CreationTimeUtc.Ticks}" : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
