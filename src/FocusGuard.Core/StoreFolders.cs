namespace FocusGuard.Core;

/// <summary>Works out which folders in Program Files\WindowsApps hold the apps themselves.</summary>
public static class StoreFolders
{
    /// <summary>
    /// The folder of the newest version of each app, from folders named Name_Version_Architecture_Resource_Publisher.
    /// An app's languages and picture sizes are in folders of their own with the same name and version
    /// (Resource is e.g. "split.language-en-gb"). There is no program in those.
    /// </summary>
    public static List<string> Newest(IEnumerable<string> folders)
    {
        var newest = new Dictionary<string, (Version Version, string Folder)>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in folders)
        {
            var parts = folder.TrimEnd('\\').Split('\\')[^1].Split('_');
            if (parts.Length < 5 || !Version.TryParse(parts[1], out var version)) continue;
            if (parts[3].StartsWith("split.", StringComparison.OrdinalIgnoreCase)) continue;
            if (!newest.TryGetValue(parts[0], out var known) || version > known.Version) newest[parts[0]] = (version, folder);
        }
        return newest.Values.Select(n => n.Folder).ToList();
    }
}
