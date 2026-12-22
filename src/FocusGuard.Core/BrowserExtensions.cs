using System.Collections.Concurrent;
using System.Text.Json;

namespace FocusGuard.Core;

/// <summary>
/// What a browser extension is called, from the browser's own files, so a parent sees "Momentum" and not a row of
/// letters. An extension names itself, so the name is only for show: rules go by its id.
/// </summary>
public static class BrowserExtensions
{
    private const int MostNames = 500, LongestName = 60;
    private static readonly ConcurrentDictionary<string, string> Names = new(StringComparer.Ordinal);

    /// <summary>Where Chrome, Edge and Brave keep people's profiles, under the person's local app data.</summary>
    private static readonly string[] Profiles = { @"Google\Chrome\User Data", @"Microsoft\Edge\User Data", @"BraveSoftware\Brave-Browser\User Data" };

    public static string? NameOf(string id) => Names.TryGetValue(id, out var name) ? name : null;

    public static void Remember(string id, string? name)
    {
        name = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (name.Length == 0 || !SiteNames.IsExtensionId(id) || (Names.Count >= MostNames && !Names.ContainsKey(id))) return;
        Names[id] = name.Length <= LongestName ? name : name[..LongestName].TrimEnd() + "…";
    }

    /// <summary>Looks an extension up in the browsers' files. Null when it isn't there, e.g. one loaded from a folder.</summary>
    public static string? Find(string localAppData, string id)
    {
        if (!SiteNames.IsExtensionId(id)) return null;
        foreach (var browser in Profiles)
        {
            try
            {
                var root = Path.Combine(localAppData, browser.Replace('\\', Path.DirectorySeparatorChar));
                if (!Directory.Exists(root)) continue;
                foreach (var profile in Directory.GetDirectories(root))
                {
                    var versions = Path.Combine(profile, "Extensions", id);
                    if (!Directory.Exists(versions)) continue;
                    foreach (var version in Directory.GetDirectories(versions).OrderByDescending(Directory.GetLastWriteTimeUtc))
                        if (NameIn(version) is { Length: > 0 } name) return name;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The browser is busy with it. It's looked for again later.
            }
        }
        return null;
    }

    private static string? NameIn(string folder)
    {
        try
        {
            using var manifest = Read(Path.Combine(folder, "manifest.json"));
            if (Text(manifest.RootElement, "name") is not { } name) return null;
            if (!name.StartsWith("__MSG_", StringComparison.Ordinal) || !name.EndsWith("__", StringComparison.Ordinal) || name.Length <= 8) return name;
            // The name is kept in a file for each language.
            if (Text(manifest.RootElement, "default_locale") is not { } language || language.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')) return null;
            using var messages = Read(Path.Combine(folder, "_locales", language, "messages.json"));
            foreach (var message in messages.RootElement.EnumerateObject())
                if (message.Name.Equals(name[6..^2], StringComparison.OrdinalIgnoreCase)) return Text(message.Value, "message");
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static JsonDocument Read(string file) =>
        JsonDocument.Parse(File.ReadAllBytes(file).AsMemory() is var bytes && bytes.Span.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ? bytes[3..] : bytes,
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
