using System.Text.Json;

namespace FocusGuard.Core;

/// <summary>
/// Reads and writes the config and state JSON files. Writes go to a temp file that is flushed to disk first, and the
/// previous copy is kept as .bak, so a crash or power cut never leaves FocusGuard without readable settings.
/// </summary>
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
    public string SeenSitesPath => Path.Combine(Directory, "seen-sites.json");
    public string FoundSitesPath => Path.Combine(Directory, "found-sites.json");
    public string SiteVisitsPath => Path.Combine(Directory, "site-visits.jsonl");
    public string ActivityPath => Path.Combine(Directory, "activity.jsonl");
    /// <summary>A newer app list from the update feed, with its signature beside it (.sig).</summary>
    public string CategoriesPath => Path.Combine(Directory, "app-categories.json");

    public string SchoolSitesPath => Path.Combine(Directory, "school-sites.json");
    public string AiSitesPath => Path.Combine(Directory, "ai-sites.json");
    public string HomeworkProvidersPath => Path.Combine(Directory, "homework-providers.json");
    /// <summary>The homework on the child's page. Only there while a parent has that list on.</summary>
    public string HomeworkPath => Path.Combine(Directory, "homework.json");
    public string KnownProgramsPath => Path.Combine(Directory, "known-programs.json");
    /// <summary>Microsoft Store categories already looked up, by Store package.</summary>
    public string StoreCategoriesPath => Path.Combine(Directory, "store-categories-2.json");
    /// <summary>What was found out about programs, with its signature inside (see <see cref="ProgramAnswers"/>).</summary>
    public string ProgramAnswersPath => Path.Combine(Directory, "program-answers.json");
    public string SentProgramsPath => Path.Combine(Directory, "sent-programs.json");

    /// <summary>The phone link's keys, in files only the service can read.</summary>
    public string PhoneDirectory => Path.Combine(Directory, "phone");
    public string PhoneLinkPath => Path.Combine(PhoneDirectory, "phones.json");

    public Store(string directory)
    {
        Directory = directory;
    }

    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FocusGuard");

    /// <summary>Folder the tray app (running as the signed-in user) may read, e.g. for open-parent.flag.</summary>
    public string TrayDirectory => Path.Combine(Directory, "tray");

    public LimiterConfig LoadConfig() => Load(ConfigPath, DefaultConfig.Create);

    public LimiterState LoadState() => Load(StatePath, () => new LimiterState());

    /// <summary>How a settings file was read.</summary>
    public enum LoadSource { File, Backup, Missing }

    /// <summary>
    /// Reads a settings file, falling back to its .bak copy when it is missing, empty or damaged. Returns null with
    /// <see cref="LoadSource.Missing"/> when neither can be read.
    /// </summary>
    public (T? Value, LoadSource Source) TryLoad<T>(string path) where T : class
    {
        if (TryRead<T>(path) is { } value) return (value, LoadSource.File);
        if (TryRead<T>(path + ".bak") is { } backup) return (backup, LoadSource.Backup);
        return (null, LoadSource.Missing);
    }

    /// <summary>
    /// Opens a file this program isn't allowed to read. Set by the commands Setup runs as an administrator: only the
    /// service can read the data folder the ordinary way.
    /// </summary>
    public static Func<string, Stream?>? OpenLocked { get; set; }

    private static Stream OpenShared(string path)
    {
        // Shared fully, so reading never stops the other service from saving.
        try { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
        catch (UnauthorizedAccessException) when (OpenLocked is not null) { return OpenLocked(path) ?? throw new UnauthorizedAccessException(path); }
    }

    private static byte[] ReadAll(string path)
    {
        using var stream = OpenShared(path);
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }

    private static T? TryRead<T>(string path) where T : class
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var stream = OpenShared(path);
            if (stream.Length == 0) return null;
            return JsonSerializer.Deserialize<T>(stream, JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>True when FocusGuard has run here before (so missing settings mean they were lost, not a new install).</summary>
    public bool LooksUsed() =>
        File.Exists(ConfigPath + ".bak") || File.Exists(StatePath) || File.Exists(SeenAppsPath) || File.Exists(ActivityPath);

    /// <summary>The JSON text a value is saved as, for comparing what's on disk with what's in memory.</summary>
    public static string ToJson<T>(T value) => JsonSerializer.Serialize(value, JsonOptions);

    public void SaveConfig(LimiterConfig config) => Save(ConfigPath, config);

    public void SaveState(LimiterState state) => Save(StatePath, state);

    public List<SeenApp> LoadSeenApps() => Load(SeenAppsPath, () => new List<SeenApp>());

    public void SaveSeenApps(List<SeenApp> apps) => Save(SeenAppsPath, apps);

    public List<SeenSite> LoadSeenSites() => Load(SeenSitesPath, () => new List<SeenSite>());

    public void SaveSeenSites(List<SeenSite> sites) => Save(SeenSitesPath, sites);

    /// <summary>The websites whose names were sent to be looked up (see <see cref="UnknownSites"/>).</summary>
    public string SentSitesPath => Path.Combine(Directory, "sent-sites.json");

    public SentSitesData LoadSentSites() => Load(SentSitesPath, () => new SentSitesData());

    public void SaveSentSites(SentSitesData sites) => Save(SentSitesPath, sites);

    /// <summary>What this PC worked out about websites on no list (see <see cref="FoundSites"/>).</summary>
    public FoundSitesData LoadFoundSites() => Load(FoundSitesPath, () => new FoundSitesData());

    public void SaveFoundSites(FoundSitesData sites) => Save(FoundSitesPath, sites);

    public Dictionary<string, string> LoadStoreCategories() => Load(StoreCategoriesPath, () => new Dictionary<string, string>());

    public void SaveStoreCategories(Dictionary<string, string> categories) => Save(StoreCategoriesPath, categories);

    /// <summary>The unknown programs already sent from this PC (see <see cref="UnknownPrograms.Key"/>).</summary>
    public List<string> LoadSentPrograms() => Load(SentProgramsPath, () => new List<string>());

    public void SaveSentPrograms(List<string> keys) => Save(SentProgramsPath, keys);

    public HomeworkBook LoadHomework() => TryRead<HomeworkBook>(HomeworkPath) ?? new();

    /// <summary>Saved without a spare copy, so deleting it leaves nothing behind. Null deletes it.</summary>
    public void SaveHomework(HomeworkBook? book)
    {
        var temp = HomeworkPath + ".tmp";
        if (book is null)
        {
            File.Delete(temp);
            File.Delete(HomeworkPath);
            return;
        }
        System.IO.Directory.CreateDirectory(Directory);
        File.WriteAllText(temp, ToJson(book));
        File.Move(temp, HomeworkPath, overwrite: true);
    }

    public PhoneLinkData LoadPhoneLink() => Load(PhoneLinkPath, () => new PhoneLinkData());

    public void SavePhoneLink(PhoneLinkData data)
    {
        System.IO.Directory.CreateDirectory(PhoneDirectory);
        Save(PhoneLinkPath, data);
    }

    /// <summary>The downloaded app list, if there is one and its signature is still valid.</summary>
    public CategoryList? LoadDownloadedCategories() => LoadSigned(CategoriesPath, AppCategories.Parse);

    /// <summary>The downloaded list of known programs, if there is one, its signature is still valid and it is sound.</summary>
    public KnownPrograms? LoadDownloadedKnownPrograms(string publicKey = Updates.PublicKey) =>
        LoadSigned(KnownProgramsPath, KnownPrograms.Parse, publicKey);

    public SchoolSites? LoadDownloadedSchoolSites() => LoadSigned(SchoolSitesPath, SchoolSites.Parse);

    public AiSites? LoadDownloadedAiSites() => LoadSigned(AiSitesPath, AiSites.Parse);

    public HomeworkProviders? LoadDownloadedHomeworkProviders(string publicKey = Updates.PublicKey) => LoadSigned(HomeworkProvidersPath, HomeworkProviders.Parse, publicKey);

    /// <summary>The downloaded answers about programs, if there are any and their signature is still valid.</summary>
    public ProgramAnswers? LoadProgramAnswers(string publicKey = ProgramAnswers.PublicKey)
    {
        try { return File.Exists(ProgramAnswersPath) ? ProgramAnswers.Read(ReadAll(ProgramAnswersPath), publicKey) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public void SaveProgramAnswers(byte[] file)
    {
        System.IO.Directory.CreateDirectory(Directory);
        File.WriteAllBytes(ProgramAnswersPath, file);
    }

    private static T? LoadSigned<T>(string path, Func<byte[], T> parse, string publicKey = Updates.PublicKey) where T : class
    {
        try
        {
            if (!File.Exists(path) || !File.Exists(path + ".sig")) return null;
            var data = ReadAll(path);
            return Updates.VerifySignature(data, ReadAll(path + ".sig"), publicKey) ? parse(data) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void SaveDownloadedCategories(byte[] data, byte[] signature) => SaveSigned(CategoriesPath, data, signature);

    public void SaveDownloadedKnownPrograms(byte[] data, byte[] signature) => SaveSigned(KnownProgramsPath, data, signature);

    public void SaveDownloadedSchoolSites(byte[] data, byte[] signature) => SaveSigned(SchoolSitesPath, data, signature);

    public void SaveDownloadedAiSites(byte[] data, byte[] signature) => SaveSigned(AiSitesPath, data, signature);

    public void SaveDownloadedHomeworkProviders(byte[] data, byte[] signature) => SaveSigned(HomeworkProvidersPath, data, signature);

    private void SaveSigned(string path, byte[] data, byte[] signature)
    {
        System.IO.Directory.CreateDirectory(Directory);
        File.WriteAllBytes(path + ".sig", signature);
        File.WriteAllBytes(path, data);
    }

    private static T Load<T>(string path, Func<T> fallback) where T : class
    {
        if (!File.Exists(path) && !File.Exists(path + ".bak")) return fallback();
        if (TryRead<T>(path) is { } value) return value;
        if (TryRead<T>(path + ".bak") is { } backup) return backup;
        // Neither copy is readable: say so rather than quietly starting from defaults.
        throw new InvalidDataException($"{Path.GetFileName(path)} and its backup can't be read.");
    }

    private void Save<T>(string path, T value)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var temp = path + ".tmp";
        using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, JsonOptions));
            file.Write(bytes);
            file.Flush(flushToDisk: true);
        }
        // Keep the previous good copy as .bak, then swap the new file in.
        try
        {
            if (File.Exists(path) && TryRead<object>(path) is not null) File.Copy(path, path + ".bak", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // No fresh .bak this time; the save itself matters more.
        }
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(temp, path, overwrite: true);
                return;
            }
            catch (Exception ex) when (attempt < 10 && ex is (IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(100); // Another program, such as a virus checker, has the file open for a moment.
            }
        }
    }
}
