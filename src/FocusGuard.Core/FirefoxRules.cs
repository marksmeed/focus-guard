using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;

namespace FocusGuard.Core;

/// <summary>
/// Website rules in Firefox. Firefox only reads its own list of blocked websites when it starts, so it can't follow set times.
/// Our extension (extension/firefox) asks about each page instead. Firefox installs it from FocusGuard's folder, and
/// starts FocusGuard.Service.exe beside itself to pass the questions on (<see cref="FirefoxLink"/>).
/// </summary>
public static class FirefoxRules
{
    public const string ExtensionId = "websites@focusguard.uk", ExtensionFile = "firefox.xpi";
    /// <summary>The name the extension calls FocusGuard by, and the file that tells Firefox which program that is.</summary>
    public const string LinkName = "uk.focusguard.websites", LinkFile = "firefox-link.json";

    /// <summary>Settings are under SOFTWARE\Policies.</summary>
    public const string PolicyKey = @"Mozilla\Firefox";

    public static bool IsFirefox(string exeName) => string.Equals(exeName, "firefox.exe", StringComparison.OrdinalIgnoreCase);

    private static readonly Lazy<bool> InProgramFolder = new(() => IsSigned(Path.Combine(AppContext.BaseDirectory, ExtensionFile)));

    /// <summary>
    /// This copy of FocusGuard comes with the extension, signed by Mozilla. Firefox takes no other, so without it Firefox is a
    /// browser the rules can't reach.
    /// </summary>
    public static bool Ready => InProgramFolder.Value;

    /// <summary>Only whether there is a signature. Firefox itself checks that it's right.</summary>
    public static bool IsSigned(string file)
    {
        try
        {
            using var zip = ZipFile.OpenRead(file);
            return zip.GetEntry("META-INF/mozilla.rsa") is not null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// The settings that put the extension into Firefox and keep it working, with the keys they are in. Firefox reads them when it
    /// starts. They need version 140 of Firefox, the same as the extension.
    /// </summary>
    /// <param name="signedOnly">False only in a test, where Mozilla hasn't signed the extension.</param>
    public static IReadOnlyList<(string Key, string Name, object Value)> Settings(string programFolder, bool signedOnly = true) => new (string, string, object)[]
    {
        ($@"{PolicyKey}\ExtensionSettings\{ExtensionId}", "installation_mode", "force_installed"),
        ($@"{PolicyKey}\ExtensionSettings\{ExtensionId}", "install_url", new Uri(Path.Combine(programFolder, ExtensionFile)).AbsoluteUri),
        ($@"{PolicyKey}\ExtensionSettings\{ExtensionId}", "private_browsing", 1),
        ($@"{PolicyKey}\ExtensionSettings\{ExtensionId}", "updates_disabled", 1),
        ($@"{PolicyKey}\3rdparty\Extensions\{ExtensionId}", "FocusGuard", 1),
        // Without these the extension could be left out, or kept off some websites.
        (PolicyKey, "DisableSafeMode", 1),
        (PolicyKey, "DisableDeveloperTools", 1),
        ($@"{PolicyKey}\Preferences\extensions.webextensions.restrictedDomains", "Value", MozillaSites),
        ($@"{PolicyKey}\Preferences\extensions.webextensions.restrictedDomains", "Status", "locked"),
        ($@"{PolicyKey}\Preferences\extensions.quarantineIgnoredByUser.{ExtensionId}", "Value", 1),
        ($@"{PolicyKey}\Preferences\extensions.quarantineIgnoredByUser.{ExtensionId}", "Type", "boolean"),
        ($@"{PolicyKey}\Preferences\extensions.quarantineIgnoredByUser.{ExtensionId}", "Status", "locked"),
    }.Concat(signedOnly ? SignedOnly : Array.Empty<(string, string, object)>()).ToList();

    /// <summary>Firefox takes only extensions that Mozilla has signed. The usual Firefox always does; the ones for companies and developers have this setting.</summary>
    private static readonly (string, string, object)[] SignedOnly =
    {
        ($@"{PolicyKey}\Preferences\xpinstall.signatures.required", "Value", 1),
        ($@"{PolicyKey}\Preferences\xpinstall.signatures.required", "Type", "boolean"),
        ($@"{PolicyKey}\Preferences\xpinstall.signatures.required", "Status", "locked"),
    };

    /// <summary>Mozilla's own websites, which Firefox keeps every extension off. This is its own list.</summary>
    private const string MozillaSites = "accounts-static.cdn.mozilla.net,accounts.firefox.com,addons.cdn.mozilla.net,addons.mozilla.org," +
        "api.accounts.firefox.com,content.cdn.mozilla.net,discovery.addons.mozilla.org,oauth.accounts.firefox.com," +
        "profile.accounts.firefox.com,support.mozilla.org,sync.services.mozilla.com";

    /// <summary>Whether a page may open now. The same as the lists for the other browsers (<see cref="SitePolicy"/>).</summary>
    public static bool Allows(RuleEngine engine, LimiterConfig config, string page, DateTimeOffset now)
    {
        if (!config.Enabled || !config.WebsitesOn) return true;
        var host = SiteNames.HostOf(page);
        if (config.SafeSearchOn && SafeSearch.OtherAddresses.Any(s => SiteNames.IsUnder(host, s))) return false;
        if (WithoutAi(config) && NoAiAnswers.OtherSearches.Any(s => SiteNames.IsUnder(host, s))) return false;
        return engine.EvaluateSite(page, now).Allowed;
    }

    /// <summary>Google shows only plain results.</summary>
    public static bool WithoutAi(LimiterConfig config) => config.Enabled && config.WebsitesOn && config.NoAiAnswersOn && NoAiAnswers.Extension is not null;

    /// <summary>
    /// Where to go instead for a search with safe results, or without AI answers, or null when the address is right already.
    /// The other browsers have a setting for the first.
    /// </summary>
    public static string? SearchInstead(string address, bool safeSearch, bool withoutAi)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return null;
        var host = uri.Host.StartsWith("www.", StringComparison.Ordinal) ? uri.Host[4..] : uri.Host;
        var path = uri.AbsolutePath.TrimEnd('/');
        var wanted = new List<(string Name, string Value)>();
        if (SearchWords.IsGoogle(host) || SearchWords.IsUnderGoogle(host) && path is "/search" or "/images")
        {
            if (safeSearch && path is "" or "/search" or "/images" or "/webhp" or "/imghp") wanted.AddRange(new[] { ("safe", "active"), ("ssui", "on") });
            if (withoutAi && path == "/search" && !HasOtherResults(uri.Query)) wanted.Add(("udm", "14"));
        }
        else if (safeSearch && SiteNames.IsUnder(host, "bing.com") && path.EndsWith("/search", StringComparison.OrdinalIgnoreCase)) wanted.Add(("adlt", "strict"));
        else if (safeSearch && host is "duckduckgo.com" && uri.Query.Length > 1) wanted.Add(("kp", "1"));
        if (wanted.Count == 0) return null;
        var parts = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).ToList();
        var right = wanted.All(w => parts.Count(p => NameOf(p) == w.Name) == 1 && parts.Contains($"{w.Name}={w.Value}"));
        if (right) return null;
        parts.RemoveAll(p => wanted.Any(w => NameOf(p) == w.Name));
        return $"{uri.GetLeftPart(UriPartial.Path)}?{string.Join('&', parts.Concat(wanted.Select(w => $"{w.Name}={w.Value}")))}{uri.Fragment}";
    }

    private static string NameOf(string part) => Uri.UnescapeDataString(part.Split('=')[0]);

    /// <summary>A kind of results other than the usual page and AI Mode, such as pictures or news. They have no AI answer on them.</summary>
    private static bool HasOtherResults(string query) =>
        query.TrimStart('?').Split('&').Any(p => NameOf(p) is var name && (name == "tbm" || (name == "udm" && p.Split('=').ElementAtOrDefault(1) is { Length: > 0 } kind && kind != "50")));
}

/// <summary>A question from the extension, or its list of open tabs.</summary>
public sealed record FirefoxQuestion
{
    public long Id { get; init; }
    /// <summary>The address of a page about to open.</summary>
    public string? Check { get; init; }
    public List<FirefoxTab>? Tabs { get; init; }
}

/// <param name="Showing">It's in front in its window, or playing sound.</param>
/// <param name="Front">It's the page in the window being used, if that is Firefox's.</param>
public sealed record FirefoxTab(string Url, bool Showing, bool Front = false);

public sealed record FirefoxAnswer
{
    public long Id { get; init; }
    public bool Allow { get; init; }
    /// <summary>Open this instead.</summary>
    public string? To { get; init; }
    /// <summary>The tabs that have to close, and ones that may open now, by their place in the list.</summary>
    public List<int>? Close { get; init; }
    public List<int>? Open { get; init; }
    /// <summary>Null when the service wasn't asked.</summary>
    public bool? SafeSearch { get; init; }
}

/// <summary>
/// Sits between the extension and the service. Whole addresses stay here: the service only gets what it gets from the
/// other browsers, the site and page without what follows them.
/// </summary>
public sealed class FirefoxLink
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    private const int MostBytes = 8 * 1024 * 1024;

    private readonly Func<IpcRequest, Task<IpcResponse>> _send;

    /// <param name="send">Asks the service.</param>
    public FirefoxLink(Func<IpcRequest, Task<IpcResponse>> send) => _send = send;

    /// <summary>Firefox starts the program with the path of <see cref="FirefoxRules.LinkFile"/> and the extension's id.</summary>
    public static bool IsStart(string[] args) =>
        args.Length >= 2 && args[0].EndsWith(FirefoxRules.LinkFile, StringComparison.OrdinalIgnoreCase) && args[1] == FirefoxRules.ExtensionId;

    /// <summary>
    /// Answers until Firefox closes. Also ends when the service stops answering, so that an update can replace this program;
    /// the extension blocks everything and starts it again a little later.
    /// </summary>
    public async Task RunAsync(Stream from, Stream to)
    {
        using var writing = new SemaphoreSlim(1);
        using var stop = new CancellationTokenSource();
        async Task Reply(FirefoxQuestion question)
        {
            try
            {
                if (await AnswerAsync(question) is not { } answer) { stop.Cancel(); return; }
                await writing.WaitAsync(stop.Token);
                try { await WriteAsync(to, answer); }
                finally { writing.Release(); }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { try { stop.Cancel(); } catch (ObjectDisposedException) { } }
        }
        while (!stop.IsCancellationRequested)
        {
            // A read from Firefox can't be stopped halfway, so it's left behind when the program is about to end.
            var next = ReadAsync(from);
            if (await Task.WhenAny(next, Task.Delay(Timeout.Infinite, stop.Token)) != next || await next is not { } question) return;
            _ = Reply(question);
        }
    }

    /// <summary>Null when the service doesn't answer.</summary>
    public async Task<FirefoxAnswer?> AnswerAsync(FirefoxQuestion question)
    {
        if (question.Tabs is { } tabs)
        {
            var pages = tabs.Select((t, place) => (t.Url, t.Showing, t.Front, Place: place, Page: PageOf(t.Url))).Where(t => t.Page is not null).ToList();
            var showing = pages.Where(p => p.Showing).ToList();
            var reply = await _send(new IpcRequest
            {
                Command = IpcCommands.FirefoxTabs, Sites = showing.Select(p => p.Page!).Distinct().ToList(),
                BackgroundSites = pages.Where(p => !p.Showing).Select(p => p.Page!).Distinct().ToList(),
                FirefoxFront = pages.FirstOrDefault(p => p.Front).Page,
                Searches = showing.Select(p => SearchWords.FromAddress(p.Url)).OfType<SiteSearch>().Distinct().ToList(),
            });
            if (!reply.Ok) return null;
            var verdicts = (reply.Verdicts ?? new()).GroupBy(v => v.Page).ToDictionary(g => g.Key, g => g.First());
            List<int> With(Func<SiteVerdict, bool> what) => pages.Where(p => verdicts.TryGetValue(p.Page!, out var v) && what(v)).Select(p => p.Place).ToList();
            return new FirefoxAnswer { Id = question.Id, Close = With(v => v.CloseNow), Open = With(v => v.Allowed), SafeSearch = reply.FirefoxSearch?.Safe == true };
        }
        if (question.Check is not { } address) return new FirefoxAnswer { Id = question.Id };
        // A page of Firefox's own, or a file it only shows.
        if (PageOf(address) is not { } page) return new FirefoxAnswer { Id = question.Id, Allow = true };
        var answer = await _send(new IpcRequest { Command = IpcCommands.FirefoxPage, Sites = new() { page } });
        if (!answer.Ok) return null;
        var allowed = answer.Verdicts is not { } found || found.Any(v => v.Page == page && v.Allowed);
        return new FirefoxAnswer
        {
            Id = question.Id, Allow = allowed, SafeSearch = answer.FirefoxSearch?.Safe == true,
            To = allowed && answer.FirefoxSearch is { } search ? FirefoxRules.SearchInstead(address, search.Safe, search.WithoutAi) : null,
        };
    }

    /// <summary>A web address with no website's name in it, such as a printer's, goes by the setting for pages with no website.</summary>
    private static string? PageOf(string address) => SiteNames.PageFromAddress(address, longest: int.MaxValue)
        ?? (address.StartsWith("http:", StringComparison.OrdinalIgnoreCase) || address.StartsWith("https:", StringComparison.OrdinalIgnoreCase) ? SiteNames.LocalPages : null);

    /// <summary>Each message is its length in four bytes, then JSON. Null at the end, or for one that isn't right.</summary>
    public static async Task<FirefoxQuestion?> ReadAsync(Stream from)
    {
        try
        {
            var length = new byte[4];
            await from.ReadExactlyAsync(length);
            if (BinaryPrimitives.ReadInt32LittleEndian(length) is not (> 0 and <= MostBytes and var size)) return null;
            var text = new byte[size];
            await from.ReadExactlyAsync(text);
            return JsonSerializer.Deserialize<FirefoxQuestion>(text, Json);
        }
        catch (Exception ex) when (ex is IOException or JsonException) { return null; }
    }

    public static async Task WriteAsync(Stream to, FirefoxAnswer answer)
    {
        var text = JsonSerializer.SerializeToUtf8Bytes(answer, Json);
        var message = new byte[4 + text.Length];
        BinaryPrimitives.WriteInt32LittleEndian(message, text.Length);
        text.CopyTo(message, 4);
        await to.WriteAsync(message);
        await to.FlushAsync();
    }
}

/// <summary>What Firefox's extension has to see to on search engines.</summary>
public sealed record FirefoxSearch(bool Safe, bool WithoutAi);

/// <summary>
/// The pages open in Firefox, by the Firefox they are in. They are counted and closed together with those the tray sees in the
/// other browsers, so this holds them until the tray's next look, and what was decided until the extension's.
/// </summary>
public sealed class FirefoxPages
{
    /// <summary>The extension reports every second and a half.</summary>
    private const long Fresh = 6000;
    private readonly object _gate = new();
    private readonly Dictionary<int, (int Session, long At, List<string> Showing, List<string> Background, List<SiteSearch> Searches, string? Front)> _open = new();
    private readonly Dictionary<int, (long At, Dictionary<string, SiteVerdict> Verdicts)> _decided = new();

    /// <param name="firefox">The process the extension runs in.</param>
    /// <param name="tick">Milliseconds since the PC started.</param>
    /// <returns>What was last decided about these pages.</returns>
    public List<SiteVerdict> Report(int firefox, int session, List<string> showing, List<string> background, List<SiteSearch> searches, long tick, string? front = null)
    {
        lock (_gate)
        {
            foreach (var old in _open.Where(o => tick - o.Value.At > 60_000).Select(o => o.Key).ToList()) _open.Remove(old);
            _open[firefox] = (session, tick, showing, background, searches, front);
            if (!_decided.TryGetValue(session, out var last) || tick - last.At > Fresh) return new();
            return showing.Concat(background).Distinct().Select(p => last.Verdicts.GetValueOrDefault(p)).OfType<SiteVerdict>().ToList();
        }
    }

    public (List<string> Showing, List<string> Background, List<SiteSearch> Searches) In(int session, long tick)
    {
        lock (_gate)
        {
            var now = _open.Values.Where(o => o.Session == session && tick - o.At <= Fresh).ToList();
            return (now.SelectMany(o => o.Showing).ToList(), now.SelectMany(o => o.Background).ToList(), now.SelectMany(o => o.Searches).ToList());
        }
    }

    public void Decided(int session, IEnumerable<SiteVerdict> verdicts, long tick)
    {
        lock (_gate) _decided[session] = (tick, verdicts.GroupBy(v => v.Page).ToDictionary(g => g.Key, g => g.First()));
    }

    /// <summary>The page in front in this Firefox, or null. Whether its window is the one being used is for the tray to say.</summary>
    public string? PageInFront(int firefox, long tick)
    {
        lock (_gate) return _open.TryGetValue(firefox, out var o) && tick - o.At <= Fresh ? o.Front : null;
    }

    private readonly Dictionary<int, HashSet<int>> _windows = new();

    /// <summary>The processes with a Firefox window, from the tray in this session.</summary>
    public void Windows(int session, IEnumerable<int> processes)
    {
        lock (_gate) _windows[session] = processes.ToHashSet();
    }

    public bool HasWindow(int firefox)
    {
        lock (_gate) return _windows.Values.Any(w => w.Contains(firefox));
    }

    /// <summary>When the extension in this Firefox was last heard, or null.</summary>
    public long? HeardAt(int firefox)
    {
        lock (_gate) return _open.TryGetValue(firefox, out var o) ? o.At : null;
    }
}

/// <summary>
/// Finds a Firefox in which the extension isn't working, because every website would open there. It gets half a minute to start,
/// in time that FocusGuard was looking, so a PC that was asleep doesn't count.
/// </summary>
public sealed class FirefoxWatch
{
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private const long HeardWithin = 10_000, MostBetweenLooks = 2000;
    private readonly Dictionary<(int, DateTime?), long> _silent = new();
    private long? _lookedAt;

    /// <param name="open">Every Firefox open, with when it started and when its extension was last heard.</param>
    /// <returns>The ones to close.</returns>
    public List<int> Look(IReadOnlyCollection<(int Id, DateTime? Started, long? HeardAt)> open, long tick)
    {
        var passed = _lookedAt is { } before ? Math.Clamp(tick - before, 0, MostBetweenLooks) : 0;
        _lookedAt = tick;
        foreach (var gone in _silent.Keys.Except(open.Select(o => (o.Id, o.Started))).ToList()) _silent.Remove(gone);
        foreach (var (id, started, heard) in open)
            _silent[(id, started)] = heard is { } at && tick - at <= HeardWithin ? 0 : _silent.GetValueOrDefault((id, started)) + passed;
        return _silent.Where(s => s.Value >= Patience.TotalMilliseconds).Select(s => s.Key.Item1).ToList();
    }

    /// <summary>
    /// The browsers among Firefox's processes. Each is judged by itself, also when another Firefox started it. On Windows
    /// Firefox starts a second time to open its window, so one without a window goes by the ones it started.
    /// </summary>
    public static List<(int Id, DateTime? Started, long? HeardAt)> BrowsersIn(IReadOnlyCollection<FirefoxProcess> open) =>
        open.Where(p => p.HasWindow || p.CommandLine is null || !IsNotABrowser(p.CommandLine))
            .Select(p => (p.Id, p.Started, p.HasWindow ? p.HeardAt : open.Where(o => o.Id == p.Id || o.Parent == p.Id).Max(o => o.HeardAt))).ToList();

    /// <summary>The process of a page, or one of Firefox's own jobs, such as updating. Read the way Firefox reads it.</summary>
    public static bool IsNotABrowser(IReadOnlyList<string> commandLine)
    {
        static bool Is(string part, string name) => part.Equals("-" + name, StringComparison.OrdinalIgnoreCase) || part.Equals("--" + name, StringComparison.OrdinalIgnoreCase);
        if (commandLine.Count > 1 && Is(commandLine[1], "contentproc")) return true;
        // Without the name of a job after it, Firefox opens as usual.
        return commandLine.Skip(1).Zip(commandLine.Skip(2)).Any(p => Is(p.First, "backgroundtask") && p.Second is { Length: > 0 } job && job[0] is not ('-' or '/'));
    }
}

/// <param name="HasWindow">It has a browser window, from the tray.</param>
/// <param name="HeardAt">When the extension in it was last heard.</param>
public sealed record FirefoxProcess(int Id, int? Parent, DateTime? Started, IReadOnlyList<string>? CommandLine, bool HasWindow, long? HeardAt);
