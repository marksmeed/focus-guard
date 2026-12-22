using System.Collections.Concurrent;
using System.Diagnostics;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>Reads who signed a program and what its file details say, remembering the answer until the file changes.</summary>
internal static class ProgramFiles
{
    public static readonly SystemFolders Folders = new(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows), AppContext.BaseDirectory,
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));

    private static readonly ConcurrentDictionary<string, ProgramFacts> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ProgramFacts Unknown = new(null, "");

    /// <summary>True for a background program Windows or the hardware needs (see <see cref="PcHelpers"/>).</summary>
    public static bool IsHelper(string path) => PcHelpers.IsHelper(path, Folders, FactsFor);

    public static ProgramFacts FactsFor(string path)
    {
        string key;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return Unknown;
            key = $"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{info.CreationTimeUtc.Ticks}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Unknown;
        }
        if (Cache.TryGetValue(key, out var known)) return known;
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
        if (Cache.Count > 5000) Cache.Clear();
        return Cache[key] = new ProgramFacts(NativeMethods.TrustedPublisher(path), details);
    }
}
