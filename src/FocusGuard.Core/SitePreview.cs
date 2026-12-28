namespace FocusGuard.Core;

/// <summary>A website whose front page the tray should take a picture of, under a fresh id.</summary>
public sealed record PreviewAsk(string Id, string Site);

/// <summary>What came of it: a small JPEG, or why there isn't one.</summary>
public sealed record SitePreview
{
    public string Id { get; init; } = "";
    public string Site { get; init; } = "";
    public byte[]? Picture { get; init; }
    public string? Problem { get; init; }
    /// <summary>FocusGuard doesn't know what this website is, so the picture is blurred until the parent asks to see it.</summary>
    public bool Blurred { get; init; }
    /// <summary>What the look-up says about the website, if it has said anything.</summary>
    public string? About { get; init; }
}

/// <summary>
/// Pictures of a website's front page for a parent who is deciding about it. The tray takes them, because web pages can't be
/// drawn from a Windows service. They are kept in memory for a few minutes and never saved.
/// </summary>
public sealed class SitePreviews
{
    /// <summary>A picture has to fit in one sealed message to a phone.</summary>
    public const int MostBytes = 100 * 1024;
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Kept = TimeSpan.FromMinutes(5), BrowserCloses = TimeSpan.FromSeconds(30);
    private const int MostAtOnce = 3;

    public const string TooSlow = "the website didn’t load in time", NobodyHere = "nobody is signed in to the PC";
    public const string CantHere = "this PC can’t make one", KnownBad = "it may not be nice to look at", NotOnTheInternet = "it isn’t on the internet";

    private readonly object _gate = new();
    private readonly List<Asked> _asked = new();

    private sealed class Asked
    {
        public required PreviewAsk Ask;
        public required bool Blurred;
        public required DateTimeOffset At;
        public DateTimeOffset? DoneAt;
        public readonly TaskCompletionSource<SitePreview> Answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>The site a request is about, or null when it isn't about one website.</summary>
    public static string? SiteOf(LimiterConfig config, string? ruleId) =>
        SiteNames.FromId(ruleId) ?? config.Rules.FirstOrDefault(r => r.Kind == RuleKind.Site && r.Id == ruleId)?.Domains.Select(SiteNames.Key).FirstOrDefault();

    /// <summary>Why no picture will be made of a website, or null when one can be.</summary>
    public static string? WhyNot(string site, RuleEngine engine)
    {
        if (SiteNames.IsOnThisPc(site) || !SiteNames.HostOf(site).Contains('.') || !PageLook.IsPublicName(SiteNames.HostOf(site))) return NotOnTheInternet;
        return engine.ListGroupOf(site) is { } group && group.Serious || PageLook.HasAdultName(SiteNames.HostOf(site)) ? KnownBad : null;
    }

    /// <summary>A website FocusGuard knows to be fine for a child: a school one, or one in its own list of well-known websites.</summary>
    public static bool IsKnown(string site) => SchoolSites.Current.EntryFor(site) is not null || SiteCatalog.Find(site) is not null;

    /// <summary>Asks the tray for a picture. A second question about the same website gets the same one.</summary>
    public async Task<SitePreview> AskAsync(string site, bool trayIsThere, DateTimeOffset now, TimeSpan? wait = null, bool looksFine = false, CancellationToken ct = default)
    {
        Asked asked;
        lock (_gate)
        {
            Tidy(now);
            var known = _asked.FirstOrDefault(a => a.Ask.Site == site && (!a.Answer.Task.IsCompleted || a.Answer.Task.Result.Picture is not null));
            if (known is null)
            {
                if (!trayIsThere) return new SitePreview { Site = site, Problem = NobodyHere };
                if (_asked.Count(a => a.DoneAt is null) >= MostAtOnce) return new SitePreview { Site = site, Problem = "others are being made. Try again in a moment" };
                _asked.Add(known = new Asked { Ask = new PreviewAsk(Guid.NewGuid().ToString("N"), site), Blurred = !looksFine && !IsKnown(site), At = now });
            }
            asked = known;
        }
        try { return await asked.Answer.Task.WaitAsync(wait ?? Wait, ct); }
        catch (TimeoutException) { return Finish(asked, new SitePreview { Problem = TooSlow }, now + (wait ?? Wait)); }
    }

    /// <summary>The next picture for the tray to take.</summary>
    public PreviewAsk? Wanted(DateTimeOffset now)
    {
        lock (_gate)
        {
            Tidy(now);
            return _asked.FirstOrDefault(a => a.DoneAt is null)?.Ask;
        }
    }

    /// <summary>The pictures being taken, whose web pages FocusGuard leaves open. A browser needs a moment to close afterwards.</summary>
    public List<string> InUse(DateTimeOffset now)
    {
        lock (_gate) return _asked.Where(a => a.DoneAt is not { } done || now - done < BrowserCloses).Select(a => a.Ask.Id).ToList();
    }

    /// <summary>The tray's answer. One nobody asked for, or that isn't a small JPEG, is ignored.</summary>
    public bool Take(SitePreview? taken, DateTimeOffset now)
    {
        Asked? asked;
        lock (_gate) asked = _asked.FirstOrDefault(a => a.Ask.Id == taken?.Id && a.DoneAt is null);
        if (asked is null) return false;
        var fine = taken!.Picture is { Length: > 100 and <= MostBytes } p && p[0] == 0xFF && p[1] == 0xD8;
        Finish(asked, fine ? new SitePreview { Picture = taken.Picture } : new SitePreview { Problem = taken.Problem is CantHere or KnownBad ? taken.Problem : TooSlow }, now);
        return true;
    }

    private SitePreview Finish(Asked asked, SitePreview result, DateTimeOffset now)
    {
        lock (_gate)
        {
            asked.DoneAt ??= now;
            asked.Answer.TrySetResult(result with { Id = asked.Ask.Id, Site = asked.Ask.Site, Blurred = asked.Blurred });
        }
        return asked.Answer.Task.Result;
    }

    private void Tidy(DateTimeOffset now) => _asked.RemoveAll(a => a.DoneAt is not null && now - a.At > Kept);

    // ---------- The browser that takes them ----------

    /// <summary>Where the tray keeps the browser's files for one picture, under the person's own AppData\Local. Deleted straight after.</summary>
    public static string FolderFor(string id) => $@"FocusGuard\Preview\{id}";

    /// <summary>The proxy the browser goes through: the tray's own, which reaches only the internet and never this PC or the home network.</summary>
    public static string Switches(int port) => $"--proxy-server=http://127.0.0.1:{port} --proxy-bypass-list=<-loopback> --force-webrtc-ip-handling-policy=disable_non_proxied_udp";

    /// <summary>Whether a WebView2 was started for a picture that is being taken now.</summary>
    public static bool IsOwnBrowser(IReadOnlyList<string>? words, IReadOnlyCollection<string> inUse) =>
        inUse.Count > 0 && ChildHomework.OwnFolder(words, ProxySwitches) is { } folder &&
        inUse.Any(id => folder.EndsWith($@"\AppData\Local\{FolderFor(id)}\EBWebView", StringComparison.OrdinalIgnoreCase));

    private static bool ProxySwitches(string name, string value) =>
        name == "proxy-bypass-list" ? value == "<-loopback>" : name == "proxy-server" && value.StartsWith("http://127.0.0.1:", StringComparison.Ordinal) && int.TryParse(value["http://127.0.0.1:".Length..], out _);
}
