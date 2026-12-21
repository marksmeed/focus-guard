using System.Text.Json;

namespace FocusGuard.Core;

/// <summary>Reads and writes the config and state JSON files. Writes go to a temp file first so a crash never leaves half a file.</summary>
public sealed class Store
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    public string Directory { get; }
    public string ConfigPath => Path.Combine(Directory, "config.json");
    public string StatePath => Path.Combine(Directory, "state.json");
    public string SeenAppsPath => Path.Combine(Directory, "seen-apps.json");
    public string ActivityPath => Path.Combine(Directory, "activity.jsonl");
    /// <summary>A newer app list from the update feed, with its signature beside it (.sig).</summary>
    public string CategoriesPath => Path.Combine(Directory, "app-categories.json");
    /// <summary>Microsoft Store categories already looked up, by Store package.</summary>
    public string StoreCategoriesPath => Path.Combine(Directory, "store-categories-2.json");

    /// <summary>The phone link's keys, in a folder only SYSTEM and administrators can read.</summary>
    public string PhoneDirectory => Path.Combine(Directory, "phone");
    public string PhoneLinkPath => Path.Combine(PhoneDirectory, "phones.json");

    public Store(string directory)
    {
        Directory = directory;
    }

    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FocusGuard");

    public LimiterConfig LoadConfig() => Load(ConfigPath, DefaultConfig.Create);

    public LimiterState LoadState() => Load(StatePath, () => new LimiterState());

    public void SaveConfig(LimiterConfig config) => Save(ConfigPath, config);

    public void SaveState(LimiterState state) => Save(StatePath, state);

    public List<SeenApp> LoadSeenApps() => Load(SeenAppsPath, () => new List<SeenApp>());

    public void SaveSeenApps(List<SeenApp> apps) => Save(SeenAppsPath, apps);

    public Dictionary<string, string> LoadStoreCategories() => Load(StoreCategoriesPath, () => new Dictionary<string, string>());

    public void SaveStoreCategories(Dictionary<string, string> categories) => Save(StoreCategoriesPath, categories);

    public PhoneLinkData LoadPhoneLink() => Load(PhoneLinkPath, () => new PhoneLinkData());

    public void SavePhoneLink(PhoneLinkData data) => Save(PhoneLinkPath, data);

    /// <summary>The downloaded app list, if there is one and its signature is still valid.</summary>
    public CategoryList? LoadDownloadedCategories()
    {
        try
        {
            if (!File.Exists(CategoriesPath) || !File.Exists(CategoriesPath + ".sig")) return null;
            var data = File.ReadAllBytes(CategoriesPath);
            return Updates.VerifySignature(data, File.ReadAllBytes(CategoriesPath + ".sig")) ? AppCategories.Parse(data) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void SaveDownloadedCategories(byte[] data, byte[] signature)
    {
        System.IO.Directory.CreateDirectory(Directory);
        File.WriteAllBytes(CategoriesPath + ".sig", signature);
        File.WriteAllBytes(CategoriesPath, data);
    }

    private static T Load<T>(string path, Func<T> fallback)
    {
        if (!File.Exists(path)) return fallback();
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<T>(stream, JsonOptions) ?? fallback();
    }

    private void Save<T>(string path, T value)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, JsonOptions));
        File.Move(temp, path, overwrite: true);
    }
}
