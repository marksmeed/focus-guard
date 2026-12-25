using System.Runtime.Versioning;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Looks for the extension against AI answers (<see cref="NoAiAnswers"/>) in the profiles in use, because Chrome needs the
/// internet and a moment to add it. Google's results stay blocked in a browser until all of them have it.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ExtensionCheck
{
    private readonly Dictionary<string, (DateTime At, IReadOnlyList<string> Profiles)> _profiles = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="ownFolders">Folders that open browsers were told to use in place of the usual one.</param>
    /// <returns>The browsers (by policy key) that have it, and whether one that is open doesn't.</returns>
    public (List<string> Installed, bool Waiting) Look(string id, IEnumerable<int> sessions, IReadOnlyCollection<(string Browser, string Folder)> ownFolders)
    {
        var homes = sessions.Select(NativeMethods.GetSessionUserSid).OfType<string>().Distinct().Select(StartupItems.ProfileFolder).ToList();
        var installed = new List<string>();
        var waiting = false;
        foreach (var browser in Browsers.PolicyKeys.Where(NoAiAnswers.Installs))
        {
            var used = homes.OfType<string>().Select(h => Path.Combine(h, "AppData", "Local", NoAiAnswers.ProfilesFolder(browser))).Where(Directory.Exists).ToList();
            used.AddRange(ownFolders.Where(f => f.Browser == browser).Select(f => f.Folder));
            if (used.Count == 0 || homes.Contains(null)) continue;
            if (used.All(folder => Has(folder, id))) installed.Add(browser);
            else waiting |= IsOpen(browser);
        }
        return (installed, waiting);
    }

    private static bool IsOpen(string browser)
    {
        var open = System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Browsers.Controlled.FirstOrDefault(b => b.PolicyKey == browser).ExeName ?? "chrome"));
        foreach (var p in open) p.Dispose();
        return open.Length > 0;
    }

    private bool Has(string folder, string id)
    {
        if (folder.Length < 3 || folder[1] != ':' || !Path.IsPathFullyQualified(folder)) return false; // Only a folder on this PC.
        try
        {
            // A version of it, with its manifest: Chrome makes the folder first.
            return Profiles(folder).All(p => Directory.Exists(Path.Combine(folder, p, "Extensions", id)) &&
                Directory.EnumerateDirectories(Path.Combine(folder, p, "Extensions", id)).Any(v => File.Exists(Path.Combine(v, "manifest.json"))));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private IReadOnlyList<string> Profiles(string folder)
    {
        var path = Path.Combine(folder, "Local State");
        var at = File.GetLastWriteTimeUtc(path);
        if (_profiles.TryGetValue(path, out var known) && known.At == at) return known.Profiles;
        // The browser may be writing it.
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.Length > 20_000_000) throw new IOException("Too big for a browser's own file.");
        using var reader = new StreamReader(file);
        var profiles = NoAiAnswers.ProfilesInUse(reader.ReadToEnd());
        _profiles[path] = (at, profiles);
        return profiles;
    }
}
