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
