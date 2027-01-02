using System.Collections.Concurrent;
using System.Text.Json;
using FocusGuard.Core;

namespace FocusGuard.Service;

/// <summary>
/// Holds the live config and state, reloads them when the files change on disk, and applies changes
/// from the tray app. All access goes through one lock; the enforcer reads a fresh engine each scan.
/// </summary>
public sealed class LimiterRuntime
{
    private const int MaxRecentBlocks = 50;

    private readonly Store _store;
    private readonly ActivityLog _activity;
    private readonly ILogger<LimiterRuntime> _log;
    private readonly object _gate = new();
    private readonly LinkedList<BlockEvent> _recentBlocks = new();
    private LimiterConfig _config;
    private LimiterState _state;
    private DateTime _configStamp;
    private DateTime _stateStamp;
    private readonly SeenAppsTracker _seen;
    private bool _seenDirty;
    private DateTimeOffset _seenSavedAt = DateTimeOffset.MinValue;

    public PinAttemptLimiter PinAttempts { get; private set; } = new();
    public PinAttemptLimiter WordAttempts { get; private set; } = MemorableWord.Limiter(null);

    /// <summary>
    /// The settings and every copy of them were lost after FocusGuard had been set up, so there is no PIN. A new
    /// PIN can't then be chosen from the tray, or anyone at the PC could choose it.
    /// </summary>
    public bool SettingsLost { get; private set; }

    /// <summary>The data folder (C:\ProgramData\FocusGuard).</summary>
    public string DataDirectory => _store.Directory;

    /// <summary>No closing countdowns until then, e.g. after FocusGuard was ended without a clean stop.</summary>
    public DateTimeOffset NoGraceUntil { get; set; } = DateTimeOffset.MinValue;

    /// <summary>The running version, e.g. "0.2.0".</summary>
    public static string AppVersion
    {
        get
        {
            var v = Updates.Normalize(typeof(LimiterRuntime).Assembly.GetName().Version ?? new Version(0, 0));
            return v.Revision == 0 ? v.ToString(3) : v.ToString();
        }
    }

    /// <summary>The running build. Differs between two builds of one version (see <see cref="ProgramRecord"/>).</summary>
    public static readonly string AppBuild = ProgramRecord.BuildOf(typeof(LimiterRuntime).Assembly);

    private volatile string _updateStatus = "Not checked yet";

    /// <summary>A short line for the Parent panel, set by the updater.</summary>
    public string UpdateStatus { get => _updateStatus; set => _updateStatus = value; }
    public int? UpdatePercent { get; set; }
    public string? UpdatingTo { get; set; }

    private volatile IReadOnlyList<string> _startupStopped = Array.Empty<string>();

    /// <summary>Names of the apps kept from starting with the PC, set by <see cref="StartupAppsService"/>.</summary>
    public IReadOnlyList<string> StartupStopped { get => _startupStopped; set => _startupStopped = value; }

    private volatile IReadOnlyList<string> _startupStoppedPrograms = Array.Empty<string>();

    /// <summary>The program files of the same apps.</summary>
    public IReadOnlyList<string> StartupStoppedPrograms { get => _startupStoppedPrograms; set => _startupStoppedPrograms = value; }

    /// <summary>A new PIN typed with an emailed code, until a parent allows it on a phone.</summary>
    public PinApproval PinApproval { get; } = new();

    /// <summary>A Windows account for the parent, until a parent allows it on a phone.</summary>
    public AccountApproval AccountApproval { get; } = new();
    /// <summary>Held while this PC's accounts are changed or looked at, so a look can't fall halfway through a change.</summary>
    public object AccountsLock { get; } = new();

    /// <summary>The connected phones, set by the phone link.</summary>
    public Func<List<PhoneSummary>>? PhonesSource { get; set; }
    /// <summary>The names of the PCs with the same rules as this one, the same way.</summary>
    public Func<List<string>?>? SharedWithSource { get; set; }

    private readonly List<(ActivityEntry Entry, bool Again, string? Kind)> _notedEarly = new();
    private Action<ActivityEntry, bool, string?>? _tellPhones;

    /// <summary>
    /// Sends <see cref="ActivityType.Protected"/> and <see cref="ActivityType.Alert"/> entries to parents' phones as
    /// alerts, starting with any made before the phone link was ready.
    /// </summary>
    public void TellPhonesWith(Action<ActivityEntry, bool, string?> tell)
    {
        List<(ActivityEntry Entry, bool Again, string? Kind)> early;
        lock (_notedEarly)
        {
            _tellPhones = tell;
            early = _notedEarly.ToList();
            _notedEarly.Clear();
        }
        early.ForEach(e => tell(e.Entry, e.Again, e.Kind));
    }

    /// <summary>Adds an entry to Activity and tells the phones.</summary>
    /// <param name="kind">A later one of the same kind takes its place on the phone.</param>
    /// <param name="again">Whether they are told even if they heard the same in the last few hours (<see cref="PhoneLink.SameNewsGap"/>).</param>
    private void NoteForPhones(ActivityEntry entry, bool again = false, string? kind = null)
    {
        _activity.Add(entry);
        lock (_notedEarly)
        {
            if (_tellPhones is null)
            {
                if (_notedEarly.Count < 20) _notedEarly.Add((entry, again, kind));
                return;
            }
        }
        _tellPhones(entry, again, kind);
    }

    /// <summary>
    /// True in the enforcer service, which owns the settings files: it is the only writer, and changes made to them
    /// from outside are undone. The guard service only reads them.
    /// </summary>
    private readonly bool _owner;

    public LimiterRuntime(Store store, ServiceRoles role, ILogger<LimiterRuntime> log)
    {
        _store = store;
        _owner = role.IsEnforcer;
        _activity = new ActivityLog(store.ActivityPath, tidy: _owner);
        if (_owner) _siteVisits = new SiteVisitLog(store.SiteVisitsPath, TrustedClock.Now);
        _log = log;
        if (_owner && OperatingSystem.IsWindows()) DataFolderSecurity.Apply(store, log);

        var (config, configSource) = store.TryLoad<LimiterConfig>(store.ConfigPath);
        var (state, stateSource) = store.TryLoad<LimiterState>(store.StatePath);
        var restored = false;
        var changedWhileStopped = false;
        var choice = new SettingsCopies.Choice(config);
        if (_owner && OperatingSystem.IsWindows())
        {
            var (first, spare) = ConfigVault.LoadBoth(log);
            choice = SettingsCopies.Choose(config, first, spare);
        }
        if (choice.FileMissing)
        {
            // Both settings files are gone, but a protected copy is there: carry on with the parent's own settings.
            config = choice.Config!;
            configSource = Store.LoadSource.Backup;
            _log.LogWarning("The settings files were missing or unreadable; restored them from the protected copy");
            restored = true;
        }
        else if (config is null)
        {
            config = DefaultConfig.Create();
            if (store.LooksUsed() || (OperatingSystem.IsWindows() && ConfigVault.Exists()))
            {
                // The settings were deleted or destroyed after FocusGuard had been set up. Don't fall back to an open
                // state: keep blocking on, so the parent notices and sets things up again.
                config = config with { Enabled = true, WebsitesOn = true };
                SettingsLost = true;
                _log.LogWarning("The settings file was missing or unreadable; starting with blocking on");
                restored = true;
            }
        }
        else if (configSource == Store.LoadSource.Backup)
        {
            _log.LogWarning("The settings file was missing or unreadable; using the backup copy");
            restored = true;
        }
        if (choice.FileChanged)
        {
            // The settings file was changed while FocusGuard wasn't running. The protected copy is the parent's.
            config = choice.Config!;
            _log.LogWarning("The settings file differed from the protected copy; using the protected copy");
            restored = true;
            changedWhileStopped = true;
        }
        if (stateSource == Store.LoadSource.Backup) _log.LogWarning("state.json was unreadable; using the backup copy");
        _config = SiteRules.Ensure(DefaultConfig.AddKnownFolders(AppGroups.Ensure(config)));
        if (_owner && OperatingSystem.IsWindows() && _config.ExemptUserSids is null && _config.EnforcedUsers.Count > 0)
        {
            try { _config = Accounts.MigrateToSids(_config, Accounts.LocalProfiles(), log); }
            catch (Exception ex) { log.LogWarning(ex, "Could not read this PC's accounts"); }
        }
        UseLanguage();
        _state = state ?? new LimiterState();
        var stateChangedWhileStopped = false;
        if (_owner && OperatingSystem.IsWindows() && state is not null && ConfigVault.LoadStateHash() is { } hash &&
            hash != ConfigVault.StateHash(state))
        {
            // state.json was changed while FocusGuard wasn't running: don't trust its free time, unlocks or maintenance.
            _state = _state with { Overrides = new List<Override>(), MaintenanceUntil = null, HomeworkEndedUntil = null };
            stateChangedWhileStopped = true;
        }
        if (_owner && OperatingSystem.IsWindows()) _state = Rewards.Restore(_state, ConfigVault.LoadRewards());
        // Compared once the clock is right, below.
        var (hadConfig, hadState) = (config, state is not null && config.ParentPin is not null);
        WordAttempts = MemorableWord.Limiter(_state.WordAttempts);
        WordAttempts.Changed = attempts => UpdateState(s => s with { WordAttempts = attempts });
        PinAttempts = new PinAttemptLimiter(saved: _state.PinAttempts);
        PinAttempts.Changed = attempts =>
        {
            UpdateState(s => s with { PinAttempts = attempts });
            if (attempts.LockedUntil is { } until && attempts.Failures == 0)
                Alert("pin-lockout", "Parent PIN", $"Several wrong PINs were typed at this PC. The PIN can't be used until {until.ToLocalTime():HH:mm}.", TimeSpan.Zero);
        };
        TrustedClock.Start(TimeSpan.FromSeconds(_state.ClockCorrectionSeconds));
        if (_owner)
        {
            TrustedClock.CorrectionChanged += c => UpdateState(s => s with { ClockCorrectionSeconds = c.TotalSeconds });
            TrustedClock.Jumped += ClockSync.JumpSeen; // reported by ClockMoved once the server's time has been checked
            if (_config.TimeZoneId is null)
            {
                _config = _config with { TimeZoneId = TimeZoneInfo.Local.Id };
                if (_config.ParentPin is not null) _configSavePending = !TrySave(() => store.SaveConfig(_config), "settings");
            }
        }
        // Windows can start this service again in the middle of a removal. Locking the settings then would leave them behind.
        // Asked before the first save, which takes the mark away.
        var removing = _owner && OperatingSystem.IsWindows() && ConfigVault.MarkedForRemoval() && Recovery.IsPaused(_state, DateTimeOffset.Now);
        if (removing && OperatingSystem.IsWindows()) UnlockSettings();
        if (_owner && (restored || !ReferenceEquals(_config, config) || configSource != Store.LoadSource.File)) SaveConfigNow();
        // At every start, so a copy from an older version gets the newer lock.
        else if (_owner && OperatingSystem.IsWindows() && !SettingsLost && _config.ParentPin is not null) ConfigVault.Save(_config, log);
        if (_owner && !removing && OperatingSystem.IsWindows()) RecoveryCopy.EndRemoval(); // As the registry's mark is, when the settings are saved.
        _accountsSeen = new HashSet<string>(_config.ExemptUserSids ?? new List<string>());
        if (_owner && stateSource == Store.LoadSource.Backup) SaveStateNow();
        if (_owner) NoteUpdate(hadConfig, hadState);
        if (_owner && stateChangedWhileStopped)
        {
            SaveStateNow();
            Alert("state-changed", "FocusCollie", "FocusCollie's saved state was changed while it wasn't running, so any extra time and unlocks were cancelled.");
        }
        if (_owner && changedWhileStopped)
            Alert("settings-changed", "FocusCollie settings", "The settings file was changed while FocusCollie wasn't running, so the change was undone.");
        else if (_owner && restored)
            NoteForPhones(new ActivityEntry(TrustedClock.Now, ActivityType.Protected, "FocusCollie settings",
                "The settings file was missing or damaged, so FocusCollie restored it"));
        _configStamp = Stamp(store.ConfigPath);
        _stateStamp = Stamp(store.StatePath);
        _seen = new SeenAppsTracker(TryLoadSeenApps(store, log));
        _seenSites = new SeenSitesTracker(TryLoadSeenSites(store, log));
        try { _foundSites = new FoundSites(store.LoadFoundSites()); }
        catch (Exception ex) { log.LogWarning(ex, "Could not read what was found out about websites; starting again"); _foundSites = new(); }
        SchoolSites.Use(store.LoadDownloadedSchoolSites());
        AiSites.Use(store.LoadDownloadedAiSites());
        HomeworkProviders.Use(store.LoadDownloadedHomeworkProviders());
        if (_config.HomeworkList is { On: true }) _homework = ChildHomework.Keep(store.LoadHomework(), _config);
        else if (_owner) SaveHomework(new());
        ProgramAnswers.Use(store.LoadProgramAnswers());
        try { _unknownSites = new UnknownSites(store.LoadSentSites()); }
        catch (Exception ex) { log.LogWarning(ex, "Could not read which websites were sent; starting again"); _unknownSites = new(); }
        _categories = AppCategories.Newest(store.LoadDownloadedCategories());
        if (OperatingSystem.IsWindows()) KnownPrograms.Use(store.LoadDownloadedKnownPrograms(), ConfigVault.LoadKnownProgramsVersion());
        try { _storeCategories = store.LoadStoreCategories(); }
        catch (Exception ex) { log.LogWarning(ex, "Could not read the Store categories; starting again"); _storeCategories = new(); }
    }

    /// <summary>Notes that a new version is running, and what it added to the parent's lists.</summary>
    /// <param name="inUse">FocusGuard was already set up and running before this start.</param>
    private void NoteUpdate(LimiterConfig before, bool inUse)
    {
        var last = _state.RanVersion;
        if (last == AppVersion) return;
        var now = TrustedClock.Now;
        // Nothing was counted before this was noted, so what happened until now isn't news.
        _state = _state with { RanVersion = AppVersion, ChangesSeenUpTo = _state.ChangesSeenUpTo ?? (inUse ? now.AddSeconds(-1) : null) };
        SaveStateNow();
        if (!inUse) return;
        if (OwnChanges.NewVersion(last, AppVersion, now) is { } version) RecordActivity(version);
        if (OwnChanges.NewInLists(before, _config, now) is { } added) RecordActivity(added);
    }

    // ---------- Sorting new apps into groups ----------

    private CategoryList _categories;
    private Dictionary<string, string> _storeCategories;
    private readonly HashSet<string> _sortTried = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The list that apps are sorted by: the built-in one, or a newer one that was downloaded.</summary>
    public CategoryList Categories { get { lock (_gate) return _categories; } }
    public int CategoriesVersion { get { lock (_gate) return _categories.Version; } }

    /// <summary>Store packages ("\WindowsApps\Name_") whose category hasn't been looked up yet.</summary>
    public bool HasStoreCategory(string package)
    {
        lock (_gate) return _storeCategories.ContainsKey(package);
    }

    /// <summary>Saves Store categories found online ("" when the Store doesn't know the app).</summary>
    public void AddStoreCategories(IReadOnlyDictionary<string, string> found)
    {
        if (found.Count == 0) return;
        lock (_gate)
        {
            foreach (var (package, category) in found) _storeCategories[package] = category;
            try { _store.SaveStoreCategories(_storeCategories); }
            catch (Exception ex) { _log.LogWarning(ex, "Could not save the Store categories"); }
        }
    }

    /// <summary>Uses a newer app list from the update feed, then sorts any apps it now knows.</summary>
    public void SetCategories(CategoryList list)
    {
        CategoryList before;
        lock (_gate) (before, _categories) = (_categories, AppCategories.Newest(list));
        RecordActivity(OwnChanges.NewList(before, list, TrustedClock.Now));
        AutoSortKnownApps();
    }

    /// <summary>The Store's category for a Store app: "" when the Store doesn't know it, null when it hasn't been looked up.</summary>
    private string? StoreAnswerFor(string path)
    {
        lock (_gate) return AppCategories.StorePackage(path) is { } package && _storeCategories.TryGetValue(package, out var c) ? c : null;
    }

    /// <summary>
    /// Homework mode while learning: a program on no list that the guide knows and would leave open, such as the sound
    /// or laptop maker's own, isn't closed. The guide goes by the maker's signature or Store package, not by the name alone.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public bool GuideLeavesOpen(string path, string? displayName)
    {
        CategoryList categories;
        LimiterConfig config;
        lock (_gate) (categories, config) = (_categories, _config);
        var known = ProgramGuide.Explain(new ProgramToExplain(path, displayName, ProgramFiles.FactsFor(path), ProgramFiles.TrustedPackage(path), StoreAnswerFor(path), false, false,
            AppCategories.MayBeTool(categories, path) ? ProgramFiles.Sha256(path) : null), categories, ProgramFiles.Folders);
        // An everyday tool such as 7-Zip goes by its group: the parent may have taken that out of homework mode.
        return known.Advice == Advice.LeaveOpen && (known.GroupId is null || config.Groups.Any(g => g.Id == known.GroupId && g.InHomework));
    }

    private string? StoreCategoryFor(string path) =>
        AppCategories.StorePackage(path) is { } package && _storeCategories.TryGetValue(package, out var c) && c.Length > 0 ? c : null;

    /// <summary>
    /// A running app that no rule covers: if it is a known game, video or social app, put it in that group now.
    /// Each path is only tried once per run. Returns true if the rules changed.
    /// </summary>
    public bool TryAutoSort(string path, string? displayName, DateTimeOffset now)
    {
        lock (_gate)
        {
            // A tool known by its fingerprint is tried again once its file changes.
            var tried = AppCategories.MayBeTool(_categories, path) && OperatingSystem.IsWindows() ? ProgramFiles.KeyFor(path) ?? path : path;
            if (!_config.AutoSortApps || !_sortTried.Add(tried)) return false;
        }
        return AutoSort(new[] { (path, displayName) }, now);
    }

    /// <summary>When the lists were last looked for on focusguard.uk.</summary>
    public DateTimeOffset? ListsCheckedAt { get; set; }
    /// <summary>A parent asked for newer lists and the check hasn't finished; and what the last one they asked for found.</summary>
    public bool ListsChecking { get; set; }

    // For the self-check. Null until it has been tried.
    private volatile SelfCheckInfo _selfCheck = new(null, false);
    public SelfCheckInfo SelfCheck { get => _selfCheck; set => _selfCheck = value; }
    /// <summary>Whether the phones' relay could be reached lately. Null without a phone.</summary>
    public bool? RelayWorks { get; set; }
    /// <summary>Whether updates or lists could be fetched the last time.</summary>
    public (bool Ok, DateTimeOffset At)? UpdatesReached { get; private set; }
    public void NoteUpdatesReached(bool ok) => UpdatesReached = (ok, TrustedClock.Now);
    public bool WebsiteRulesFailing { get; set; }
    public string? ListsResult { get; set; }

    public List<ListInUse> ListsInUse()
    {
        DateTimeOffset? Downloaded(bool inUse, string path) => inUse && File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null;
        return new()
        {
            new("Known programs", KnownPrograms.Current.Version, Downloaded(KnownPrograms.Current.Version > KnownPrograms.BuiltIn.Version, _store.KnownProgramsPath)),
            new("App groups", _categories.Version, Downloaded(_categories.Version > AppCategories.BuiltIn.Version, _store.CategoriesPath)),
            new("School websites", SchoolSites.Current.Version, Downloaded(SchoolSites.Current.Version > SchoolSites.BuiltIn.Version, _store.SchoolSitesPath)),
            new("AI helpers", AiSites.Current.Version, Downloaded(AiSites.Current.Version > AiSites.BuiltIn.Version, _store.AiSitesPath)),
            new("Homework websites", HomeworkProviders.Current.Version, Downloaded(HomeworkProviders.Current.Version > HomeworkProviders.BuiltIn.Version, _store.HomeworkProvidersPath)),
        };
    }

    /// <summary>Sorts every app on the list (running before, or installed) that no rule covers yet.</summary>
    public bool AutoSortKnownApps()
    {
        List<(string, string?)> apps;
        lock (_gate)
        {
            if (!_config.AutoSortApps) return false;
            apps = _seen.Snapshot().Select(a => (a.Path, (string?)a.DisplayName)).ToList();
        }
        return AutoSort(apps, TrustedClock.Now);
    }

    private bool AutoSort(IEnumerable<(string Path, string? Name)> apps, DateTimeOffset now)
    {
        List<SortedApp> sorted;
        CategoryList list;
        lock (_gate) list = _categories;
        // Outside the lock, because the first look at a program reads its whole file.
        var ai = AiSites.Current;
        var toSort = apps.Select(a =>
        {
            var app = new AppToSort(a.Path, a.Name ?? "");
            if (!OperatingSystem.IsWindows()) return app;
            if (AppCategories.MayBeTool(list, a.Path)) return app with { Publisher = ProgramFiles.Publisher(a.Path), Sha256 = ProgramFiles.Sha256(a.Path) };
            var package = ProgramFiles.TrustedPackage(a.Path);
            return ai.AppFor(a.Path, a.Name, package) is not null ? app with { Package = package, Publisher = package is null ? ProgramFiles.Publisher(a.Path) : null } : app;
        }).ToList();
        lock (_gate)
        {
            var (next, done) = AppCategories.AutoSort(_config, toSort.Select(a => a with { StoreCategory = StoreCategoryFor(a.Path) }), list);
            if (done.Count == 0) return false;
            _config = next;
            SaveConfigNow();
            _configStamp = Stamp(_store.ConfigPath);
            sorted = done;
        }
        foreach (var app in sorted)
        {
            _log.LogInformation("Sorted {Name} into {Group}", app.Name, app.GroupName);
            RecordActivity(new ActivityEntry(now, ActivityType.Sorted, app.Name, OwnChanges.WhySorted(app.GroupName, app.Source)) { RuleId = app.RuleId });
        }
        return true;
    }

    // ---------- Websites ----------

    private readonly SeenSitesTracker _seenSites;
    /// <summary>Only in the enforcer service, which is the one the tray talks to.</summary>
    private readonly SiteVisitLog? _siteVisits;
    private readonly SiteWatch _siteWatch = new();
    private DateTimeOffset _seenSitesSavedAt = DateTimeOffset.MinValue;
    private bool _seenSitesDirty;
    private List<ClosingSoon> _sitesClosingSoon = new();
    private HashSet<string> _siteGroupsInUse = new();
    private HashSet<string> _siteGroupsOpen = new();
    private DateTimeOffset _sitesReportedAt = DateTimeOffset.MinValue;
    /// <summary>A tray that stops reporting (closed, or the PC slept) shouldn't leave old sites counting.</summary>
    private static readonly TimeSpan SiteReportLife = TimeSpan.FromSeconds(6);

    /// <summary>
    /// The tray says which sites are showing in the child's browser windows. Notes them for the parent's list and,
    /// when website rules are on, works out warnings, countdowns and which tabs to close.
    /// </summary>
    /// <param name="inUse">The one of them in the window in front, while someone is using the PC. Only this can count as revision.</param>
    public List<SiteVerdict> SitesOpen(IEnumerable<string> showing, IEnumerable<string> background, DateTimeOffset now, bool locked = false,
        IReadOnlyList<SiteSearch>? searches = null, string? inUse = null)
    {
        SiteScan scan;
        var verdicts = new List<SiteVerdict>();
        lock (_gate)
        {
            var hosts = showing.Where(SiteNames.IsPage).Distinct().Take(50).ToList();
            foreach (var host in hosts) _seenSitesDirty |= _seenSites.Observe(host, now, _siteLists);
            // A page in a minimised window can be closed too, so a parent has to be able to find it.
            foreach (var host in background.Where(SiteNames.IsPage).Distinct().Take(100)) _seenSitesDirty |= _seenSites.Observe(host, now, _siteLists, open: false);
            if (_seenSitesDirty && now - _seenSitesSavedAt >= TimeSpan.FromSeconds(30)) SaveSeenSitesNow(now);

            if (!_config.Enabled || !_config.WebsitesOn || InMaintenance(now))
            {
                _sitesClosingSoon = new();
                _siteGroupsInUse = new();
                _siteGroupsOpen = new();
                if (!locked) NoteVisits(hosts, searches, now);
                return verdicts;
            }
            PruneExpired(now);
            var engine = new RuleEngine(_config, _state, RulesZone(_config), _siteLists);
            _siteWatch.Notice = ClosingNotice.Time(_config);
            scan = _siteWatch.Check(engine, hosts, now, LatestRequestAt, (id, name) => WantsCloseNow(id, name, now));
            _sitesClosingSoon = scan.ClosingSoon;
            _siteGroupsInUse = scan.GroupsInUse;
            if (!locked && inUse is not null && Rewards.Active(_config) is var (plan, _) && Rewards.Counts(plan, inUse) && scan.Verdicts.Any(v => v.Page == inUse && v.Allowed)) _siteGroupsInUse.Add(Rewards.UsageKey);
            _siteGroupsOpen = scan.GroupsOpen;
            _sitesReportedAt = now;
            verdicts.AddRange(scan.Verdicts);
            // The browser's own "blocked" page isn't a visit. Those are on the Activity page.
            if (!locked) NoteVisits(scan.Verdicts.Where(v => !v.CloseNow).Select(v => v.Page).ToList(), searches, now);
            foreach (var host in background.Where(SiteNames.IsPage).Distinct().Take(100).Except(hosts))
            {
                // The same countdown applies whether or not the tab is showing.
                var decision = engine.EvaluateSite(host, now);
                var id = SiteWatch.IdOf(decision, host);
                verdicts.Add(new SiteVerdict(host, decision.Allowed, !decision.Allowed && scan.ClosingSoon.All(c => c.RuleId != id)));
            }
            QueueLooks(engine, verdicts.Where(v => v.Allowed).Select(v => v.Page), now);
            if (_config.SendSites == true) foreach (var v in verdicts) _unknownSites.Saw(v.Page, engine);
        }
        foreach (var block in scan.Blocked)
        {
            RecordBlock(block);
            RecordActivity(new ActivityEntry(now, ActivityType.Blocked, block.ItemName, $"{block.Reason}. It's on the Parent panel's Websites page", Site: true) { RuleId = block.RuleId });
            _log.LogInformation("Blocked website {Name}: {Reason}", block.ItemName, block.Reason);
        }
        return verdicts;
    }

    /// <summary>The pages open in Firefox, from its extension.</summary>
    public FirefoxPages Firefox { get; } = new();

    /// <summary>What Firefox's extension has to see to on search engines.</summary>
    public FirefoxSearch FirefoxSearch
    {
        get { var config = Config; return new(config.Enabled && config.WebsitesOn && config.SafeSearchOn, FirefoxRules.WithoutAi(config)); }
    }

    /// <summary>Whether Firefox may open this page now.</summary>
    public bool FirefoxAllows(string page, DateTimeOffset now)
    {
        lock (_gate) return FirefoxRules.Allows(new RuleEngine(_config, _state, RulesZone(_config), _siteLists), _config, page, now);
    }

    private void NoteVisits(List<string> pages, IReadOnlyList<SiteSearch>? searches, DateTimeOffset now)
    {
        if (!_config.SiteHistoryOn) return;
        static (string, string, string?) Row(string page, string? words) => SiteNames.MainSite(SiteNames.HostOf(page)) is var site ? (site, SiteNames.Display(site), words) : default;
        var words = _config.SearchWordsOn ? (searches ?? Array.Empty<SiteSearch>()).Take(20).Where(s => s is { Page: not null, Words: not null } && pages.Contains(s.Page)) : Array.Empty<SiteSearch>();
        _siteVisits?.Note(pages.Select(p => Row(p, null)).Concat(words.Select(s => Row(s.Page, SearchWords.Clean(s.Words)))), now);
    }

    public bool DeleteSiteVisits(bool onlySearches) => _siteVisits?.Delete(onlySearches) ?? true;

    /// <summary>Keeps the list to 30 days, also when it's off or no website is opened.</summary>
    public void DropOldSiteVisits(DateTimeOffset now) => _siteVisits?.DropOld(now);

    public List<SiteVisit> RecentSiteVisits(DateTimeOffset now) => _siteVisits?.Recent(now - SiteVisitLog.KeepFor, 2000) ?? new();

    /// <summary>App groups whose daily time an open website is using.</summary>
    public IReadOnlyCollection<string> SiteGroupsInUse(DateTimeOffset now)
    {
        lock (_gate) return now - _sitesReportedAt <= SiteReportLife ? _siteGroupsInUse : Array.Empty<string>();
    }

    /// <summary>App groups with an open website, for the weekly summary.</summary>
    public IReadOnlyCollection<string> SiteGroupsOpen(DateTimeOffset now)
    {
        lock (_gate) return now - _sitesReportedAt <= SiteReportLife ? _siteGroupsOpen : Array.Empty<string>();
    }

    /// <summary>This week and the last one, for parents' phones. Not part of the status, which the child's own page also gets.</summary>
    public Weeks WeeksFor(DateTimeOffset now)
    {
        LimiterConfig config;
        LimiterState state;
        lock (_gate) (config, state) = (_config, _state);
        // Two weeks, and a day more for the time zone.
        return Weeks.Of(state, config, _activity.Recent(now.AddDays(-15), int.MaxValue), RulesZone(config), now);
    }

    /// <summary>
    /// A parent has stopped this PC taking the parent PIN. Without a phone to turn it back on, the PIN works. Until the
    /// phone link is ready it isn't known, so a restart is no way round it.
    /// </summary>
    public bool PinOff => Config.PinOffSince is not null && PhonesSource?.Invoke() is not { Count: 0 };

    private volatile Dictionary<int, PcTimeLeft> _pcTime = new();

    /// <summary>Which Windows sessions are about to be locked, set by <see cref="PcHoursService"/>.</summary>
    public void SetPcTime(Dictionary<int, PcTimeLeft> sessions) => _pcTime = sessions;

    private readonly ConcurrentDictionary<int, long> _coverSeen = new();

    /// <summary>The tray says the cover is on this session's screen.</summary>
    public void CoverUp(int session) => _coverSeen[session] = Environment.TickCount64;

    public long? CoverSeen(int session) => _coverSeen.TryGetValue(session, out var at) ? at : null;

    // ---------- Pictures of websites ----------

    public SitePreviews Previews { get; } = new();
    /// <summary>When a tray last asked for the status, so when there is one to take a picture.</summary>
    private long _statusAskedAt = long.MinValue;

    public PreviewAsk? PreviewFor(int? session, DateTimeOffset now)
    {
        if (session is null or 0) return null;
        Interlocked.Exchange(ref _statusAskedAt, Environment.TickCount64);
        return Previews.Wanted(now);
    }

    public async Task<SitePreview> PreviewAsync(string? ruleId, string? wanted)
    {
        var now = TrustedClock.Now;
        string? site;
        RuleEngine engine;
        string? kind;
        lock (_gate)
        {
            site = SitePreviews.SiteOf(_config, ruleId) ?? SiteNames.FromAddress(wanted);
            engine = new RuleEngine(_config, _state, RulesZone(_config), _siteLists);
            kind = site is null ? null : _unknownSites.KindOf(SiteNames.MainSite(SiteNames.HostOf(site)));
        }
        if (site is null) return new SitePreview { Problem = SitePreviews.NotOnTheInternet };
        if (SitePreviews.WhyNot(site, engine) is { } problem) return new SitePreview { Site = site, Problem = problem };
        var picture = await Previews.AskAsync(site, Environment.TickCount64 - Interlocked.Read(ref _statusAskedAt) is >= 0 and < 20_000, now, looksFine: SiteKinds.CanAsk(kind));
        return picture with { About = SiteKinds.About(kind) };
    }

    /// <summary>A session with a blocked app that keeps refusing to close, with the app named for the cover, stamped so a stale set is ignored.</summary>
    public readonly record struct StuckSession(string App, string? RuleId, long At);

    private volatile IReadOnlyDictionary<int, StuckSession> _stuck = new Dictionary<int, StuckSession>();
    private volatile IReadOnlyDictionary<int, List<CloseNormally>> _closeNormally = new Dictionary<int, List<CloseNormally>>();

    /// <summary>
    /// Sessions a blocked app is stuck open in (something is stopping FocusGuard closing it), set by <see cref="ProcessEnforcer"/>
    /// so <see cref="PcHoursService"/> can cover them. Empty in maintenance and when blocking is off.
    /// </summary>
    public void SetStuckSessions(IReadOnlyDictionary<int, StuckSession> sessions, IReadOnlyDictionary<int, List<CloseNormally>> closeNormally)
    {
        _stuck = sessions;
        _closeNormally = closeNormally;
    }

    /// <summary>The stuck app in this session, if the set is fresh (within <paramref name="within"/> of <paramref name="tick"/>).</summary>
    public StuckSession? StuckFor(int session, long tick, long within = 5000) =>
        _stuck.TryGetValue(session, out var s) && tick - s.At < within ? s : null;

    public List<CloseNormally> CloseNormallyFor(int? session) =>
        session is { } id && _closeNormally.TryGetValue(id, out var list) ? list : new();

    // ---------- A short reprieve from the stuck-app cover after a correct PIN ----------

    private static readonly long ReprieveMs = (long)TimeSpan.FromMinutes(10).TotalMilliseconds;
    private readonly ConcurrentDictionary<string, long> _stuckReprieve = new();

    /// <summary>
    /// A correct parent PIN at the stuck-app cover, or opening the Parent panel, gives this person 10 minutes free of the
    /// stuck-app cover/lock (the app stays blocked; this is not account time, and it never lifts an hours or parent lock).
    /// </summary>
    public void ReprieveStuck(string? sid)
    {
        if (!string.IsNullOrEmpty(sid)) _stuckReprieve[sid] = Environment.TickCount64;
    }

    public bool StuckReprieved(string? sid, long tick) =>
        !string.IsNullOrEmpty(sid) && _stuckReprieve.TryGetValue(sid, out var at) && tick - at < ReprieveMs;

    private volatile HashSet<int> _cannotLock = new();

    /// <summary>
    /// Sessions that should be locked but Windows won't. Only always-allowed apps stay open in them, so there is nothing
    /// to gain (see <see cref="ProcessEnforcer"/>).
    /// </summary>
    public void SetCannotLock(HashSet<int> sessions) => _cannotLock = sessions;

    public bool CannotLock(int session) => _cannotLock.Contains(session);

    /// <summary>
    /// The rules as they are in homework mode, without anything a parent has unlocked or allowed for homework:
    /// only always-allowed apps.
    /// </summary>
    public RuleEngine CreateStrictEngine(DateTimeOffset now)
    {
        lock (_gate)
            return new RuleEngine(_config with
            {
                Homework = null,
                Groups = _config.Groups.Select(g => g with { AllowInHomework = g.AlwaysAllowed }).ToList(),
                Rules = _config.Rules.Select(r => r.AllowInHomework is null ? r : r with { AllowInHomework = null }).ToList(),
            }, new LimiterState { Overrides = new() { new Override { Kind = OverrideKind.HomeworkMode, Until = now.AddMinutes(1) } } }, RulesZone(_config));
    }

    public PcTimeLeft? PcTimeFor(int? session) => session is { } id ? _pcTime.GetValueOrDefault(id) : null;

    private readonly ConcurrentDictionary<int, DateTimeOffset> _trayHeard = new();

    /// <summary>The tray in this session has just reported.</summary>
    public void TrayHeard(int session, DateTimeOffset now) => _trayHeard[session] = now;

    public DateTimeOffset? TrayLastHeard(int session) => _trayHeard.TryGetValue(session, out var at) ? at : null;

    /// <summary>Chrome or Brave is still adding the extension that keeps AI answers out of Google.</summary>
    public bool NoAiAnswersWaiting { get; set; }

    public SitePolicy CurrentSitePolicy(DateTimeOffset now)
    {
        lock (_gate)
        {
            var policy = SitePolicy.Build(_config, _state, now, RulesZone(_config), _siteLists,
                _siteLists is null ? null : _seenSites.Snapshot(now).Select(s => s.Site));
            if (_checker is not { } checker) return policy;
            _safeOnly = !policy.ChecksLists || _siteLists is null;
            if (_safeOnly || _siteLists is not { } lists)
            {
                // Nothing is blocked by this one, so the browser may do without it.
                return !policy.RedirectsSearch ? policy : policy with
                {
                    ProxySettings = JsonSerializer.Serialize(new { ProxyMode = "pac_script", ProxyPacUrl = checker.ScriptUrl("safe"), ProxyPacMandatory = false }),
                };
            }
            if (_scriptFor.Lists != lists || !ReferenceEquals(_scriptFor.Rules, _config.Rules) || _scriptFor.Own != (SchoolSites.Current.Version, AiSites.Current.Version))
                _scriptFor = (lists, _config.Rules, (SchoolSites.Current.Version, AiSites.Current.Version), $"{lists.Version}-{Math.Abs(string.Join(",", RuledSites()).GetHashCode()):x}");
            return policy with
            {
                // "Mandatory": if FocusGuard isn't answering, the browser waits for it rather than doing without the check.
                ProxySettings = JsonSerializer.Serialize(new { ProxyMode = "pac_script", ProxyPacUrl = checker.ScriptUrl(_scriptFor.Version + (policy.SafeSearch ? "-safe" : "")), ProxyPacMandatory = true }),
            };
        }
    }

    /// <summary>
    /// Closes browsers with a window whose website the tray couldn't work out. Only browsers in the child's own session,
    /// whatever the tray says.
    /// </summary>
    public void CloseUnreadable(IEnumerable<int> processIds, int session, DateTimeOffset now)
    {
        if (CurrentSitePolicy(now).IsNone || InMaintenance(now)) return;
        foreach (var id in processIds.Distinct().Take(10))
        {
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(id);
                if (process.SessionId != session || !Browsers.IsControlled(process.ProcessName + ".exe")) continue;
                process.Kill();
                Alert("browser-unreadable", "Website rules", "A browser was closed because FocusCollie couldn't see which website was open in it");
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Already closed.
            }
        }
    }

    // ---------- Ready-made website groups ----------

    private SiteLists? _siteLists;
    private SiteChecker? _checker;
    /// <summary>The browsers only need the script for safe search, not for the lists.</summary>
    private bool _safeOnly;
    private (SiteLists? Lists, List<Rule>? Rules, (int School, int Ai) Own, string Version) _scriptFor = (null, null, (0, 0), "");

    public SiteLists? SiteLists { get { lock (_gate) return _siteLists; } }

    /// <summary>When every list was last known to be up to date.</summary>
    public DateTimeOffset? SiteListsChecked { get; private set; }

    /// <summary>Why the ready-made groups aren't working, for the parent, or null.</summary>
    public string? SiteListsProblem { get; set; }

    public void UseSiteLists(SiteLists lists, DateTimeOffset? checkedAt)
    {
        lock (_gate)
        {
            _siteLists = lists.WithFound(_foundSites.Keys());
            SiteListsChecked = checkedAt;
        }
    }

    private readonly FoundSites _foundSites;
    /// <summary>Open websites on no list, for <see cref="SiteLookService"/> to look at.</summary>
    private readonly HashSet<string> _toLookAt = new();

    /// <summary>Only matters while a parent has porn blocked or at set times, and only for pages that aren't blocked anyway.</summary>
    private void QueueLooks(RuleEngine engine, IEnumerable<string> open, DateTimeOffset now)
    {
        if (_siteLists is null || SiteListGroups.Find("porn") is not { } porn || SiteListGroups.ChoiceFor(_config, porn).Group == Group.Always) return;
        foreach (var page in open)
            if (_toLookAt.Count < 20 && _foundSites.ToCheck(page, engine, now) is { } site) _toLookAt.Add(site);
    }

    /// <summary>The next website to look at, or null.</summary>
    public string? NextToLookAt()
    {
        lock (_gate)
        {
            if (_toLookAt.FirstOrDefault() is not { } site) return null;
            _toLookAt.Remove(site);
            return site;
        }
    }

    public void CouldNotLookAt(string site)
    {
        lock (_gate) _foundSites.CouldNotLook(site, TrustedClock.Now);
    }

    /// <summary>Notes what a website is. If it belongs in a blocked group, the page closes at the tray's next look.</summary>
    public void NoteLook(string site, (string Group, FoundBy By)? what)
    {
        FoundSite? found;
        lock (_gate)
        {
            found = _foundSites.Note(site, what, TrustedClock.Now);
            FoundSitesChanged();
        }
        if (found is null) return;
        RecordActivity(FoundSites.Entry(found));
        _log.LogInformation("Found what {Site} is: {Group}, by its {How}", found.Site, found.Group, found.By);
    }

    private readonly UnknownSites _unknownSites;

    /// <summary>The next website whose name may be sent, or null. Never one with the name of somebody here or of the PC in it.</summary>
    public (string Site, bool Again)? NextSiteToSend(DateTimeOffset now)
    {
        lock (_gate) if (_config.SendSites != true || !_unknownSites.HasNext) return null;
        var people = People();
        lock (_gate) return _config.SendSites == true ? _unknownSites.Next(people, now) : null;
    }

    public void NoteSiteSent(string site, DateTimeOffset now)
    {
        lock (_gate) { _unknownSites.NoteSent(site, now); SaveSentSites(); }
    }

    public void NoteSiteRefused(string site)
    {
        lock (_gate) { _unknownSites.NoteRefused(site); SaveSentSites(); }
    }

    private (LimiterConfig Config, SiteLists? Lists, List<SiteQuestion> Questions)? _questions;

    /// <summary>Only worked out again when something changed, as every status asks for it. Call while holding the lock.</summary>
    private List<SiteQuestion> SiteQuestionsNow()
    {
        if (_questions is { } q && ReferenceEquals(q.Config, _config) && ReferenceEquals(q.Lists, _siteLists)) return q.Questions;
        var questions = _unknownSites.Questions(_config, new RuleEngine(_config, _state, RulesZone(_config), _siteLists), s => _foundSites.Find(s) is { By: FoundBy.LookUp } f ? f.Group : null);
        _questions = (_config, _siteLists, questions);
        return questions;
    }

    /// <summary>Names were sent that have no answer yet.</summary>
    public bool SitesWaiting { get { lock (_gate) return _unknownSites.Waiting; } }

    public List<SentSite> SentSites { get { lock (_gate) return _unknownSites.List(); } }

    /// <summary>Uses the answers about websites. One in a group a parent blocks closes at the tray's next look.</summary>
    public void TakeSiteAnswers(SiteAnswers answers)
    {
        List<SentSite> news;
        lock (_gate)
        {
            news = _unknownSites.Take(answers);
            if (news.Count == 0) return;
            SaveSentSites();
        }
        foreach (var s in news)
        {
            // An answer never takes back what was found before, as that could open the website. It only counts instead of an
            // earlier one when nothing is stricter. A parent is asked about the others (see UnknownSites.Questions).
            if (SiteKinds.GroupOf(s.Kind) is not { } group) continue;
            lock (_gate) if (_foundSites.Find(s.Site) is not null && !(group.Serious && SiteListGroups.ChoiceFor(_config, group).Group == Group.Blocked)) continue;
            NoteLook(s.Site, (group.Id, FoundBy.LookUp));
        }
        _log.LogInformation("Collected answers about {Count} websites", news.Count);
    }

    /// <summary>A parent says that a website isn't what FocusGuard found it to be: it is allowed here, and looked up once more.</summary>
    public string? SayWrong(string site, DateTimeOffset now)
    {
        string? group;
        lock (_gate) group = SiteListGroups.Find(_foundSites.Find(site)?.Group)?.OneOf;
        if (group is null) return null;
        UpdateConfig(c => SiteRules.Set(c, site, Group.Always));
        lock (_gate)
        {
            _foundSites.Forget(site);
            FoundSitesChanged();
            _unknownSites.SayWrong(site, _config.SendSites == true);
            SaveSentSites();
        }
        RecordActivity(new ActivityEntry(now, ActivityType.Setting, SiteNames.Display(site), $"A parent said it isn’t {group}. It’s always allowed now", Site: true));
        return $"{SiteNames.Display(site)} is always allowed now. You can change that on the Websites page.";
    }

    public bool DismissSite(string? site)
    {
        lock (_gate)
        {
            if (!_unknownSites.Decide(site)) return false;
            SaveSentSites();
            return true;
        }
    }

    public void StopSendingSites()
    {
        lock (_gate) _unknownSites.Stop();
    }

    private void SaveSentSites()
    {
        _questions = null;
        try { _store.SaveSentSites(_unknownSites.Snapshot()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.LogWarning(ex, "Could not save which websites were sent"); }
    }

    private void FoundSitesChanged()
    {
        _questions = null;
        if (_siteLists is { } lists) _siteLists = lists.WithFound(_foundSites.Keys());
        try { _store.SaveFoundSites(_foundSites.Snapshot()); }
        catch (Exception ex) { _log.LogWarning(ex, "Could not save what was found out about websites"); }
    }

    public void UseChecker(SiteChecker checker)
    {
        lock (_gate) _checker = checker;
    }

    /// <summary>Whole sites a rule covers. A rule for part of a site ("bbc.co.uk/iplayer") doesn't cover the site.</summary>
    private IEnumerable<string> RuledSites() =>
        _config.Rules.Where(r => r.Kind == RuleKind.Site).SelectMany(r => r.Domains).Select(SiteNames.Key).Where(d => !d.Contains('/'))
            .Concat(SchoolSites.Current.Sites).Concat(SchoolSites.Current.SignIn).Concat(AiSites.Current.Sites.Where(s => !s.Contains('/')));

    /// <summary>The script that decides, inside the browser, which sites to have checked.</summary>
    public string? SiteScript(int port)
    {
        lock (_gate) return _safeOnly || _siteLists is null ? SafeSearch.Script(port) : _siteLists.Script(RuledSites(), port, _config.SafeSearchOn);
    }

    /// <summary>For the checker: where to connect for a search engine's safe results, or null for the site's own address.</summary>
    public string? SafeAddressOf(string host)
    {
        lock (_gate) return _config.Enabled && _config.WebsitesOn && _config.SafeSearchOn && !InMaintenance(TrustedClock.Now) ? SafeSearch.HostFor(host) : null;
    }

    /// <summary>For the checker: may this site be opened now? Null for a site the script wouldn't have sent.</summary>
    public Decision? CheckListedSite(string host)
    {
        lock (_gate)
        {
            if (SafeSearch.HostFor(host) is null && _siteLists?.MightHave(host) != true) return null;
            var now = TrustedClock.Now;
            if (!_config.Enabled || !_config.WebsitesOn || InMaintenance(now)) return Decision.Allow("Website rules are off", null);
            return new RuleEngine(_config, _state, RulesZone(_config), _siteLists).EvaluateSite(host, now);
        }
    }

    private void SaveSeenSitesNow(DateTimeOffset now)
    {
        try
        {
            _store.SaveSeenSites(_seenSites.Snapshot(now));
            _seenSitesDirty = false;
            _seenSitesSavedAt = now;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Could not save the websites list");
        }
    }

    private static List<SeenSite> TryLoadSeenSites(Store store, ILogger log)
    {
        try { return store.LoadSeenSites(); }
        catch (Exception ex) { log.LogWarning(ex, "Could not read the websites list; starting a new one"); return new(); }
    }

    private static List<SeenApp> TryLoadSeenApps(Store store, ILogger log)
    {
        try { return store.LoadSeenApps(); }
        catch (Exception ex) { log.LogWarning(ex, "Could not read the seen apps list; starting a new one"); return new(); }
    }

    /// <summary>Notes a running app for the parent's list. Saved to disk at most every 30 seconds.</summary>
    public void ObserveApp(int processId, string path, Rule? rule, Group group, DateTimeOffset now, string? displayName, bool keptOpen = false, string? partOf = null)
    {
        if (OperatingSystem.IsWindows() && ProgramFiles.IsAnyOwnSetup(path)) return;
        lock (_gate) _seenDirty |= _seen.Observe(processId, path, rule, group, now, displayName, keptOpen, partOf);
    }

    private List<ClosingSoon> _closingSoon = new();

    public void SetClosingSoon(List<ClosingSoon> items)
    {
        lock (_gate) _closingSoon = items;
    }

    /// <summary>The time zone the rules go by.</summary>
    public TimeZoneInfo Zone { get { lock (_gate) return RulesZone(_config); } }

    /// <summary>
    /// When something open now closes, or the account locks, if the child has been warned about it. Null when a daily limit is what closes it: that
    /// time waits while a parent allows it, so nothing of it is lost.
    /// </summary>
    public DateTimeOffset? OpenUntil(string ruleId, DateTimeOffset now)
    {
        if (ruleId == PcHours.RuleId) return CreateEngine(now).PcAllowedUntil(now, TimeSpan.FromMinutes(ClosingNotice.Choices[^1]));
        lock (_gate)
            return _closingSoon.Concat(now - _sitesReportedAt <= SiteReportLife ? _sitesClosingSoon : new())
                .Where(c => c is { Grace: false, Limit: false } && c.At > now && string.Equals(c.RuleId, ruleId, StringComparison.OrdinalIgnoreCase)).Max(c => (DateTimeOffset?)c.At);
    }

    /// <summary>Adds programs found in the Start menu and Store apps to the list.</summary>
    public void AddInstalledApps(IReadOnlyList<InstalledApp> installed)
    {
        lock (_gate)
        {
            var engine = new RuleEngine(_config, _state, RulesZone(_config));
            var config = _config;
            if (!_seen.AddInstalled(installed, path => { var r = engine.MatchApp(AppForPath(path, config)); return (r, r?.Group ?? config.DefaultGroup); }, TrustedClock.Now))
                return;
            _seenDirty = true;
            SaveSeenNow();
        }
    }

    /// <summary>Takes FocusGuard's own Setup and the old versions of updated apps off the apps list.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void TidySeenApps()
    {
        List<string> paths;
        lock (_gate) paths = _seen.Snapshot().Select(a => a.Path).ToList();
        var gone = SeenAppsTracker.Leftovers(paths, ProgramFiles.IsAnyOwnSetup, File.Exists);
        lock (_gate)
            if (_seen.Forget(gone)) SaveSeenNow();
    }

    /// <summary>Writes the apps list now, e.g. when the service stops.</summary>
    public void FlushSeenApps()
    {
        lock (_gate)
        {
            if (_seenDirty) SaveSeenNow();
            if (_seenSitesDirty) SaveSeenSitesNow(TrustedClock.Now);
            _siteVisits?.Flush();
        }
    }

    private void SaveSeenNow()
    {
        try
        {
            _store.SaveSeenApps(_seen.Snapshot());
            _seenDirty = false;
            _seenSavedAt = TrustedClock.Now;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Could not save the seen apps list");
        }
    }

    /// <summary>
    /// The time zone the rules go by: the one saved when FocusGuard was set up, so changing Windows' time zone
    /// doesn't move the allowed times. A change is noted.
    /// </summary>
    internal TimeZoneInfo RulesZone(LimiterConfig config)
    {
        if (config.TimeZoneId is not { } id) return TimeZoneInfo.Local;
        if (id != TimeZoneInfo.Local.Id)
            Alert("timezone", "Windows time zone", $"The PC's time zone was changed to {TimeZoneInfo.Local.DisplayName}. FocusCollie keeps to the times it was set up with.", TimeSpan.FromHours(12));
        // Always the zone's own rules, so turning off Windows' automatic daylight saving doesn't move the times.
        if (_zone?.Id == id) return _zone;
        try { return _zone = TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception) { return TimeZoneInfo.Local; }
    }

    private TimeZoneInfo? _zone;

    /// <summary>A parent has typed the PIN to pause FocusGuard: administrators may delete its settings until the pause ends.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void UnlockSettings()
    {
        ConfigVault.AllowRemoval(_log);
        RecoveryCopy.AllowRemoval(_log);
        DataFolderSecurity.Unlock(_store, _log);
    }

    /// <summary>The pause is over: only the service can open the settings again.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void LockSettings()
    {
        if (ConfigVault.EndRemoval(_log)) DataFolderSecurity.Apply(_store, _log);
        RecoveryCopy.EndRemoval();
    }

    /// <summary>Puts back a protected settings copy if someone removed or changed it (checked every 30 seconds).</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void EnsureVault()
    {
        lock (_gate)
        {
            if (!_owner || SettingsLost || _config.ParentPin is null || InMaintenance(TrustedClock.Now)) return;
            LockSettings(); // The pause ran out without FocusGuard being removed.
            // An end left in the saved state would count again if the PC's clock were turned back.
            if (_state.MaintenanceUntil is not null) UpdateState(s => s with { MaintenanceUntil = null });
            if (ConfigVault.Holds(_config)) return;
            ConfigVault.Save(_config, _log);
            ConfigVault.SaveStateHash(_state, _log);
            ConfigVault.SaveRewards(Rewards.Keep(_state), _log);
        }
        CopyMissing?.Invoke();
        Alert("vault-removed", "FocusCollie settings", "FocusCollie's protected copy of the settings was removed or changed. It was put back.");
    }

    /// <summary>Saves the settings file and, on Windows, the protected copy (only once a PIN is set).</summary>
    private void SaveConfigNow()
    {
        // The protected copy first: if power is lost in between, the parent's change is kept rather than undone.
        if (OperatingSystem.IsWindows() && _config.ParentPin is not null)
        {
            ConfigVault.Save(_config, _log);
            SettingsLost = false;
        }
        _configSavePending = !TrySave(() => _store.SaveConfig(_config), "settings");
    }

    /// <summary>Saves state.json, with its fingerprint in the protected key first so changes made while stopped show.</summary>
    private void SaveStateNow()
    {
        if (_owner && OperatingSystem.IsWindows())
        {
            ConfigVault.SaveStateHash(_state, _log);
            ConfigVault.SaveRewards(Rewards.Keep(_state), _log);
        }
        _stateSavePending = !TrySave(() => _store.SaveState(_state), "state");
    }

    /// <summary>Called after a protected copy was put back, for whoever keeps something else in it.</summary>
    public Action? CopyMissing { get; set; }

    private bool _configSavePending, _stateSavePending;
    private long _lastSaveFailure;

    /// <summary>
    /// A save that keeps failing (the file held open by another program) mustn't stop FocusGuard: it carries on with
    /// what it has in memory, notes it, and tries again on the next check.
    /// </summary>
    private bool TrySave(Action save, string what)
    {
        try
        {
            save();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _lastSaveFailure = Environment.TickCount64;
            _log.LogWarning(ex, "Could not save the {What} file; will try again", what);
            Alert("save-failed", "FocusCollie settings", "FocusCollie couldn't save its settings because another program had the file open. It carries on and will try again.", TimeSpan.FromHours(1));
            return false;
        }
    }

    /// <summary>Retries saves that failed earlier.</summary>
    private void RetryPendingSaves()
    {
        // At most every 30 seconds: each try can take about a second while the main lock is held.
        if (Environment.TickCount64 - _lastSaveFailure < 30_000) return;
        if (_configSavePending) SaveConfigNow();
        if (_stateSavePending) SaveStateNow();
    }

    /// <summary>The app at a path, with its signer when a rule for its file name needs one (e.g. Chrome).</summary>
    private static AppInfo AppForPath(string path, LimiterConfig config)
    {
        if (OperatingSystem.IsWindows()) return ProgramFiles.AppFor(path, config);
        return new AppInfo(path);
    }

    private (Rule? Rule, Group Group)? Classify(RuleEngine engine, SeenApp app)
    {
        var rule = engine.MatchApp(AppForPath(app.Path, _config));
        if (rule is null && app.RuleId is { } id && _config.Rules.FirstOrDefault(r => r.Id == id) is { } was && was.Publishers.Count > 0)
            return null; // Matched on its publisher while running; can't re-check that from the path alone.
        // While learning, apps on no list are left open, but the Apps page still shows them as new and unsorted.
        if (rule is null && _config.UnlistedGroup != _config.DefaultGroup) engine = WithoutLearning(_config, _state);
        return (rule, engine.GroupForPath(rule, app.Path));
    }

    /// <summary>The rules as they will be once learning ends: what blocking would close.</summary>
    private RuleEngine WithoutLearning(LimiterConfig config, LimiterState state) =>
        new(config with { Learning = null, CheckFirst = false }, state, RulesZone(config));

    private SeenApp WithGroup(SeenApp app)
    {
        var own = _config.Rules.FirstOrDefault(r => r.Id == app.RuleId);
        // A part with a rule of its own or a place in the Start menu, or whose app has no rule any more, is an app like any other.
        if (app.PartOf is not null && (own is not null || app.Installed || _config.Rules.All(r => r.Id != app.PartOf))) app = app with { PartOf = null };
        app = app with { InHomework = own is null ? app.Group == Group.Always : HomeworkRules.Works(_config, own) };
        app = app with { Unchecked = app.RuleId is not null && _config.Rules.FirstOrDefault(r => r.Id == app.RuleId)?.Unchecked == true };
        if (app.Group != Group.Scheduled || app.RuleId is null)
            return app is { GroupId: null, AutoSorted: false, GroupAlways: false } ? app : app with { GroupId = null, GroupName = null, GroupAlways = false, AutoSorted = false };
        var rule = _config.Rules.FirstOrDefault(r => r.Id == app.RuleId);
        var group = _config.Groups.FirstOrDefault(g => g.Id == rule?.GroupId);
        return app with { GroupId = rule?.GroupId, GroupName = group?.Name, GroupAlways = group?.AlwaysAllowed == true, AutoSorted = rule?.AutoSorted == true };
    }

    public SeenApp? FindSeen(string path)
    {
        lock (_gate) return _seen.Find(path);
    }

    public void EndScan(IReadOnlySet<int> runningProcessIds, DateTimeOffset now)
    {
        lock (_gate)
        {
            _seen.KeepOnly(runningProcessIds);
            if (!_seenDirty || now - _seenSavedAt < TimeSpan.FromSeconds(30)) return;
            try
            {
                _store.SaveSeenApps(_seen.Snapshot());
                _seenDirty = false;
                _seenSavedAt = now;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Could not save the seen apps list");
            }
        }
    }

    public LimiterConfig Config { get { lock (_gate) return _config; } }

    public LimiterState State { get { lock (_gate) return _state; } }

    private readonly HashSet<string> _accountsSeen;

    /// <summary>
    /// Whether to limit this signed-in account. With <see cref="LimiterConfig.ExemptUserSids"/> set, every account
    /// except the parent's is limited; a new one is noted in Activity the first time it is seen.
    /// </summary>
    public bool IsLimited(string? sid, string? name)
    {
        var config = Config;
        if (config.ExemptUserSids is { } exempt && sid is not null)
        {
            if (exempt.Contains(sid)) return false;
            bool first;
            lock (_gate) first = _accountsSeen.Add(sid);
            if (first && config.EnforcedUsers.All(u => !string.Equals(u, name, StringComparison.OrdinalIgnoreCase)))
            {
                var entry = new ActivityEntry(TrustedClock.Now, ActivityType.Protected, name ?? "Another account",
                    "This Windows account isn't one you chose as a parent's, so FocusCollie limits it too");
                NoteForPhones(entry);
            }
            return true;
        }
        if (config.EnforcedUsers.Count == 0) return true;
        return name is not null && config.EnforcedUsers.Contains(name, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Whether someone FocusGuard limits is signed in to this Windows session. Null when nobody is signed in to it.</summary>
    public bool? IsSessionLimited(int sessionId) =>
        NativeMethods.GetSessionUserName(sessionId) is { } name ? IsLimited(NativeMethods.GetSessionUserSid(sessionId), name) : null;

    private DateTimeOffset _lastProtectNote = DateTimeOffset.MinValue;

    /// <summary>
    /// Notices when the settings files change on disk. The guard service follows the enforcer's changes. The enforcer
    /// makes every change itself, so a change from outside is put back (and noted in Activity), except that ending
    /// maintenance mode early is allowed, because the updater does that.
    /// </summary>
    public void ReloadIfChanged()
    {
        lock (_gate)
        {
            try
            {
                if (_owner) RetryPendingSaves();
                var c = Stamp(_store.ConfigPath);
                if (c != _configStamp)
                {
                    var (loaded, _) = _store.TryLoad<LimiterConfig>(_store.ConfigPath);
                    if (!_owner)
                    {
                        if (loaded is not null) _config = SiteRules.Ensure(DefaultConfig.AddKnownFolders(AppGroups.Ensure(loaded)));
                    }
                    else if (loaded is null || Store.ToJson(loaded) != Store.ToJson(_config))
                    {
                        SaveConfigNow();
                        NoteProtected("The settings file was changed outside FocusCollie, so the change was undone");
                    }
                    _configStamp = Stamp(_store.ConfigPath);
                }
                var s = Stamp(_store.StatePath);
                if (s != _stateStamp)
                {
                    var (loaded, _) = _store.TryLoad<LimiterState>(_store.StatePath);
                    if (!_owner)
                    {
                        if (loaded is not null) _state = loaded;
                    }
                    else
                    {
                        var kept = _state;
                        if (loaded is not null && (loaded.MaintenanceUntil is null || loaded.MaintenanceUntil < kept.MaintenanceUntil))
                            kept = kept with { MaintenanceUntil = loaded.MaintenanceUntil };
                        // Revision is only ever counted here, so the file never has more of it.
                        if (loaded is not null) kept = KeepUsage(kept, Rewards.WithoutRevision(loaded.Usage));
                        var outside = loaded is null || loaded.Usage.Seconds.GetValueOrDefault(Rewards.UsageKey) > _state.Usage.Seconds.GetValueOrDefault(Rewards.UsageKey) || Store.ToJson(loaded with { Usage = kept.Usage, OpenTime = kept.OpenTime, OpenTimeSince = kept.OpenTimeSince }) != Store.ToJson(kept);
                        _state = kept;
                        if (outside)
                        {
                            SaveStateNow();
                            NoteProtected("FocusCollie's state file was changed outside FocusCollie, so the change was undone");
                        }
                    }
                    _stateStamp = Stamp(_store.StatePath);
                }
            }
            catch (Exception ex)
            {
                // A half-edited or broken file must never stop enforcement: keep the last good rules.
                _log.LogWarning(ex, "Could not reload config; keeping the previous rules");
            }
        }
    }

    /// <summary>How "Stop blocked apps from opening" is going, set by <see cref="AppRulesService"/>.</summary>
    public volatile string AppRulesNote = "";

    public RuleEngine CreateEngine(DateTimeOffset now)
    {
        lock (_gate)
        {
            PruneExpired(now);
            return new RuleEngine(_config, _state, RulesZone(_config));
        }
    }

    public bool InMaintenance(DateTimeOffset now) => State.MaintenanceUntil is { } until && until > now;

    public void UpdateState(Func<LimiterState, LimiterState> change)
    {
        lock (_gate)
        {
            _state = change(_state);
            SaveStateNow();
            _stateStamp = Stamp(_store.StatePath);
        }
    }

    public void UpdateConfig(Func<LimiterConfig, LimiterConfig> change)
    {
        lock (_gate)
        {
            var before = _config;
            _config = AiApps.Follow(change(_config));
            // A new choice for the AI helpers can be about programs that there was nothing to add to until now.
            if (!ReferenceEquals(before.SiteLists, _config.SiteLists) || before.DefaultGroup != _config.DefaultGroup) _sortTried.Clear();
            SaveConfigNow();
            _configStamp = Stamp(_store.ConfigPath);
            UseLanguage();
        }
    }

    /// <summary>For the page shown in place of a blocked website. Everything else the service says is put in a language by whoever shows it.</summary>
    private void UseLanguage() => Words.Use(Words.Choose(_config.Language, System.Globalization.CultureInfo.CurrentUICulture));

    /// <summary>The homework on the child's page.</summary>
    private HomeworkBook _homework = new();

    /// <summary>Changes the settings of the homework list, and deletes the homework that no longer belongs on it.</summary>
    public void UpdateHomeworkSettings(Func<LimiterConfig, LimiterConfig> change)
    {
        lock (_gate)
        {
            UpdateConfig(change);
            SaveHomework(ChildHomework.Keep(_config.HomeworkList is { On: true } ? _homework : new(), _config));
        }
    }

    public void UpdateHomework(Func<HomeworkBook, LimiterConfig, TimeZoneInfo, HomeworkBook> change)
    {
        lock (_gate)
        {
            if (_config.HomeworkList is not { On: true }) throw new ArgumentException("The homework list is off.");
            SaveHomework(change(_homework, _config, RulesZone(_config)));
        }
    }

    /// <summary>Why the last look at a homework website didn't work, if it didn't.</summary>
    public HomeworkProblem? HomeworkProblemOf(string stamp)
    {
        lock (_gate) return _config.HomeworkList?.Sources.FirstOrDefault(s => s.Stamp == stamp) is { } source && _homework.Problems.TryGetValue(source.Key, out var problem) ? problem : null;
    }

    private void SaveHomework(HomeworkBook book)
    {
        _homework = book;
        try { _store.SaveHomework(_config.HomeworkList is { On: true } ? book : null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.LogWarning(ex, "Could not save the homework list"); }
    }

    /// <summary>Lets one app, website or group work in homework mode, or not.</summary>
    public void SetHomeworkItem(IpcRequest request, bool allow) => UpdateConfig(c =>
    {
        if (request.GroupId is { } group) return HomeworkRules.SetGroup(c, group, allow);
        if (request.RuleId is { } rule) return HomeworkRules.SetRule(c, rule, allow);
        if (request.Site is { } site) return HomeworkRules.SetSite(c, site, allow, _siteLists);
        if (string.IsNullOrWhiteSpace(request.ExePath)) throw new ArgumentException("Choose an app, a website or a group.");
        var current = new RuleEngine(c, _state, RulesZone(c)).MatchApp(AppForPath(request.ExePath, c));
        // While learning, an app on no list has to be known by its maker or its file.
        var file = current is null && c.UnlistedGroup != c.DefaultGroup && OperatingSystem.IsWindows()
            ? new AppInfo(request.ExePath, ProgramFiles.FactsFor(request.ExePath).Publisher, ProgramFiles.Sha256(request.ExePath)) : null;
        return HomeworkRules.SetApp(c, request.ExePath, current, allow, _seen.Find(request.ExePath)?.DisplayName, file);
    });

    private int _checks;

    /// <summary>True while the running programs are being checked, before their "not checked yet" marks are saved.</summary>
    public bool CheckingPrograms => Volatile.Read(ref _checks) > 0;

    /// <summary>
    /// Makes a change, first checking the running programs if it is the one that starts closing apps on no list (or
    /// <paramref name="check"/> asks for it). Returns how many unknown programs were left open, or null when it didn't check.
    /// </summary>
    /// <param name="unknown">Programs nobody could say anything about, which are left open as well, running or not.</param>
    public int? UpdateConfigAndCheckPrograms(Func<LimiterConfig, LimiterConfig> change, DateTimeOffset now, bool check = false, IReadOnlyList<string>? unknown = null)
    {
        LimiterConfig before;
        CategoryList categories;
        lock (_gate) (before, categories) = (_config, _categories);
        if (!check && !RunningScan.IsDue(before, change(before)))
        {
            UpdateConfig(change);
            return null;
        }
        var names = new List<string>();
        List<FoundProgram> found;
        Interlocked.Increment(ref _checks);
        try
        {
            // Reads many files, so not while holding the lock.
            // The pretend PC used to test the phone app (tools/FakePc) has none to look at.
            found = OperatingSystem.IsWindows() ? RunningPrograms.Unknown(session => IsSessionLimited(session) == true, categories, StoreAnswerFor, unknown) : new();
            UpdateConfig(c => { (c, names) = RunningScan.LeaveOpen(change(c), found); return c; });
        }
        finally
        {
            Interlocked.Decrement(ref _checks);
        }
        AddFound(found, now);
        _log.LogInformation("Checked the running programs: {Count} unknown ones left open", names.Count);
        if (names.Count > 0)
            RecordActivity(new ActivityEntry(now, ActivityType.Setting, "Running programs",
                $"{names.Count} program{(names.Count == 1 ? "" : "s")} FocusCollie doesn't know left open until you sort {(names.Count == 1 ? "it" : "them")}"));
        return names.Count;
    }

    private void AddFound(IEnumerable<FoundProgram> found, DateTimeOffset now)
    {
        lock (_gate)
        {
            var engine = new RuleEngine(_config, _state, RulesZone(_config));
            foreach (var program in found)
                if (_seen.Find(program.Path) is null)
                {
                    var rule = engine.MatchApp(new AppInfo(program.Path, program.Publisher, program.Sha256));
                    _seen.Observe(-1, program.Path, rule, rule?.Group ?? _config.DefaultGroup, now, program.DisplayName);
                }
            SaveSeenNow();
        }
    }

    /// <summary>Takes the "not checked yet" mark off programs that the updated lists now leave open.</summary>
    public void SettleChecked()
    {
        List<string> waiting;
        lock (_gate) waiting = _seen.Snapshot().Where(a => RunningScan.RuleFor(_config, a.Path) is not null).Select(a => a.Path).ToList();
        var known = waiting.Where(p => ProgramFiles.StaysOpen(p) || ProgramFiles.IsSecuritySoftware(p)).ToList();
        if (known.Count == 0) return;
        UpdateConfig(c => RunningScan.Settle(c, known));
        RecordActivity(OwnChanges.NowKnown(known.Select(NameOf).ToList(), wereWaiting: true, TrustedClock.Now));
    }

    /// <summary>Once, before anything is closed: ties older rules for individual developers' programs to the person (see <see cref="DeveloperRules"/>).</summary>
    public void TellDevelopersApart()
    {
        LimiterConfig config;
        List<string> seen;
        lock (_gate) (config, seen) = (_config, _seen.Snapshot().Select(a => a.Path).ToList());
        if (!_owner || !DeveloperRules.IsDue(config)) return;
        DeveloperRules.LookAgain(config, seen, ProgramFiles.Publisher, File.Exists, ProgramFiles.Forget, () => Thread.Sleep(2000));
        // The first time outside the lock, because it reads whole files. After that their signers are remembered.
        DeveloperRules.Tie(config, seen, ProgramFiles.Publisher);
        var (names, toChoose) = (new List<string>(), new List<string>());
        UpdateConfig(c => { (c, names, toChoose) = DeveloperRules.Tie(c, seen, ProgramFiles.Publisher); return c; });
        if (names.Count > 0) RecordActivity(OwnChanges.TiedToDeveloper(names, TrustedClock.Now));
        if (toChoose.Count > 0) RecordActivity(OwnChanges.ToChooseAgain(toChoose, TrustedClock.Now));
    }

    private string NameOf(string path) => FindSeen(path)?.DisplayName is { Length: > 0 } name ? name : Path.GetFileNameWithoutExtension(path);

    /// <summary>Programs on no parent's list that stay open because FocusGuard's own list knows them.</summary>
    public HashSet<string> OpenByOurList()
    {
        List<string> unlisted;
        lock (_gate)
        {
            if (!RunningScan.ClosesUnlisted(_config)) return new();
            var engine = new RuleEngine(_config, _state, RulesZone(_config));
            unlisted = _seen.Snapshot(a => Classify(engine, a)).Where(a => a.RuleId is null).Select(a => a.Path).ToList();
        }
        // Outside the lock, because the first look at a program reads its signature.
        return unlisted.Where(p => ProgramFiles.StaysOpen(p) || ProgramFiles.IsSecuritySoftware(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>After a new list: notes the programs that were being closed and now aren't.</summary>
    public void NoteNowOpen(HashSet<string> before)
    {
        var names = OpenByOurList().Except(before, StringComparer.OrdinalIgnoreCase).Select(NameOf).ToList();
        if (names.Count > 0) RecordActivity(OwnChanges.NowKnown(names, wereWaiting: false, TrustedClock.Now));
    }

    /// <summary>Logs a protected change, and adds it to Activity at most every 10 minutes so it can't flood the list.</summary>
    private readonly Dictionary<string, DateTimeOffset> _lastAlert = new();

    /// <summary>Reports a change to Windows' clock that the server's time didn't show to be a fix.</summary>
    public void ClockMoved(TimeSpan j) => Alert("clock", "Windows clock",
        $"The PC's clock was moved {(j > TimeSpan.Zero ? "forward" : "back")} by {ActivityLog.Duration(Math.Max(1, (int)Math.Round(j.Duration().TotalMinutes)))}. FocusCollie carries on with the real time.");

    private readonly object _toldGate = new();

    /// <summary>
    /// True the first time a file is reported for a reason, kept across restarts in told-&lt;reason&gt;.txt. A file that
    /// changes (size or time written) counts as new.
    /// </summary>
    public bool FirstTimeFor(string reason, string path)
    {
        try
        {
            var info = new FileInfo(path);
            var line = $"{path}|{(info.Exists ? info.Length : 0)}|{(info.Exists ? info.LastWriteTimeUtc.Ticks : 0)}";
            var file = Path.Combine(DataDirectory, $"told-{reason}.txt");
            lock (_toldGate)
            {
                var seen = File.Exists(file) ? File.ReadAllLines(file) : Array.Empty<string>();
                if (seen.Contains(line, StringComparer.OrdinalIgnoreCase)) return false;
                File.WriteAllLines(file, seen.TakeLast(199).Append(line));
            }
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "Could not keep the list of files already reported");
        }
        return true;
    }

    /// <summary>
    /// Notes something that may be an attempt to get round FocusGuard, in Activity under "Check this". The same
    /// kind of alert (by <paramref name="key"/>) is noted at most once every <paramref name="quiet"/> (default 10 minutes).
    /// With zero every one counts, so phones are also told each time.
    /// </summary>
    /// <param name="ruleId">What a parent can allow about it, for an app that couldn't be closed.</param>
    /// <returns>False if it was left out, because the last one with this key was too recent.</returns>
    public bool Alert(string key, string item, string detail, TimeSpan? quiet = null, string? ruleId = null)
    {
        _log.LogWarning("Alert: {Item}: {Detail}", item, detail);
        var now = TrustedClock.Now;
        lock (_gate)
        {
            if (_lastAlert.TryGetValue(key, out var last) && now >= last && now - last < (quiet ?? TimeSpan.FromMinutes(10))) return false;
            _lastAlert[key] = now;
        }
        NoteForPhones(new ActivityEntry(now, ActivityType.Alert, item, detail) { RuleId = ruleId }, again: quiet == TimeSpan.Zero, kind: key);
        return true;
    }

    private void NoteProtected(string detail)
    {
        _log.LogWarning("{Detail}", detail);
        var now = TrustedClock.Now;
        if (now - _lastProtectNote < TimeSpan.FromMinutes(10)) return;
        _lastProtectNote = now;
        var entry = new ActivityEntry(now, ActivityType.Protected, "FocusCollie settings", detail);
        NoteForPhones(entry);
    }

    private DateTimeOffset _usageSavedAt = DateTimeOffset.MinValue;
    private static readonly TimeSpan UsageSaveInterval = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Adds time used to app groups for today's daily limits. Kept in memory and written at most once a minute
    /// (and straight away when a limit is reached), so a busy PC doesn't rewrite the file every second.
    /// </summary>
    /// <param name="openIds">The groups that were open at all, for the weekly summary.</param>
    public void AddUsage(IReadOnlyCollection<string> groupIds, IReadOnlyCollection<string> openIds, int seconds, DateTimeOffset now)
    {
        var reached = new List<(string Name, int Limit, bool Site)>();
        ActivityEntry? earned = null;
        lock (_gate)
        {
            var engine = new RuleEngine(_config, _state, RulesZone(_config));
            var day = engine.DayKey(now);
            var newDay = _state.Usage.Day != day;
            if (groupIds.Count == 0 && openIds.Count == 0 && !newDay && _state.OpenTimeSince is not null) return;
            var map = newDay ? new Dictionary<string, int>() : new Dictionary<string, int>(_state.Usage.Seconds);
            foreach (var id in groupIds.Distinct())
            {
                var before = map.GetValueOrDefault(id);
                map[id] = before + seconds;
                if (_config.Groups.FirstOrDefault(g => g.Id == id) is { } g && engine.LimitToday(g, now) is { } limit &&
                    before < limit * 60 && map[id] >= limit * 60)
                    reached.Add((g.Name, limit, false));
                if (_config.SiteLimits.FirstOrDefault(l => SiteLimit.UsageKey(l.Site) == id) is { } site && engine.LimitToday(site, now) is { } most && before < most * 60 && map[id] >= most * 60)
                    reached.Add((site.Name, most, true));
            }
            _state = OpenTime.Add(_state with { Usage = new GroupUsage { Day = day, Seconds = map } }, day, openIds, seconds);
            if (groupIds.Contains(Rewards.UsageKey) && Rewards.Active(_config) is var (plan, target))
            {
                (_state, var minutes) = Rewards.Earn(_config, _state, new RuleEngine(_config, _state, RulesZone(_config)), now);
                if (minutes > 0) earned = new ActivityEntry(now, plan.Automatic ? ActivityType.Allowed : ActivityType.Asked, plan.Automatic ? Rewards.ActivityName(target) : _state.PendingRequests.First(r => r.RuleId == Rewards.RequestId(target.Id)).ItemName, $"{ActivityLog.Duration(minutes)}, earned by revising");
            }
            if (newDay || reached.Count > 0 || earned is not null || now - _usageSavedAt >= UsageSaveInterval) SaveUsageNow(now);
        }
        foreach (var (name, limit, site) in reached)
            RecordActivity(new ActivityEntry(now, ActivityType.LimitReached, name,
                $"Used today's {ActivityLog.Duration(limit)}", Site: site));
        if (earned is not null) RecordActivity(earned);
    }

    /// <summary>Writes today's usage now, e.g. when the service stops.</summary>
    public void FlushUsage()
    {
        lock (_gate) SaveUsageNow(TrustedClock.Now);
    }

    private void SaveUsageNow(DateTimeOffset now)
    {
        try
        {
            SaveStateNow();
            _stateStamp = Stamp(_store.StatePath);
            _usageSavedAt = now;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Could not save today's usage");
        }
    }

    /// <summary>When the state file is reloaded, keep the larger usage so time not yet written isn't lost.</summary>
    private static LimiterState KeepUsage(LimiterState loaded, GroupUsage current)
    {
        if (loaded.Usage.Day != current.Day)
            return string.CompareOrdinal(current.Day, loaded.Usage.Day) > 0 ? loaded with { Usage = current } : loaded;
        var map = new Dictionary<string, int>(loaded.Usage.Seconds);
        foreach (var (id, s) in current.Seconds) map[id] = Math.Max(map.GetValueOrDefault(id), s);
        return loaded with { Usage = new GroupUsage { Day = current.Day, Seconds = map } };
    }

    private readonly Dictionary<string, DateTimeOffset> _closeNow = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan CloseNowWindow = TimeSpan.FromSeconds(10);

    /// <summary>The child said OK to a closing countdown, so the enforcer closes that app at its next scan.</summary>
    public void RequestCloseNow(string ruleId, string itemName, DateTimeOffset now)
    {
        lock (_gate) _closeNow[ruleId + "|" + itemName] = now;
    }

    /// <summary>True if the child asked, in the last few seconds, for this app to be closed now.</summary>
    public bool WantsCloseNow(string ruleId, string itemName, DateTimeOffset now)
    {
        lock (_gate)
        {
            foreach (var key in _closeNow.Where(c => now - c.Value > CloseNowWindow).Select(c => c.Key).ToList())
                _closeNow.Remove(key);
            return _closeNow.ContainsKey(ruleId + "|" + itemName);
        }
    }

    /// <summary>When the child last asked for more time for this rule, if they have.</summary>
    public DateTimeOffset? LatestRequestAt(string ruleId)
    {
        lock (_gate)
        {
            var times = _state.PendingRequests.Where(r => r.RuleId == ruleId).Select(r => r.At).ToList();
            return times.Count == 0 ? null : times.Max();
        }
    }

    /// <summary>Adds an event to the Activity history (kept on this PC only).</summary>
    public void RecordActivity(ActivityEntry entry) => _activity.Add(entry);

    private (int Closed, int Asked, int Alerts) _today;
    private List<ActivityEntry> _unseenChanges = new();
    private DateTimeOffset _todayAt = DateTimeOffset.MinValue;

    /// <summary>Counts for the Now page's "Today" strip, from the activity log, worked out at most every 20 seconds.</summary>
    private (int Closed, int Asked, int Alerts) TodayCounts(DateTimeOffset now)
    {
        if (now - _todayAt < TimeSpan.FromSeconds(20) && now.Date == _todayAt.Date) return _today;
        _todayAt = now;
        try
        {
            var start = new DateTimeOffset(now.Date, now.Offset);
            _unseenChanges = OwnChanges.Unseen(_activity.Recent(_state.ChangesSeenUpTo ?? DateTimeOffset.MinValue, 5000), _state.ChangesSeenUpTo);
            var entries = _activity.Recent(start, 5000);
            _today = (entries.Count(e => e.Kind == ActivityType.Blocked), entries.Where(e => e.Kind == ActivityType.Asked).DistinctBy(e => e.At).Count(),
                entries.Count(e => e.Kind is ActivityType.Alert or ActivityType.Protected && !(e.At <= _state.AlertsSeenUpTo)));
        }
        catch (Exception)
        {
            // Keep the last counts.
        }
        return _today;
    }

    /// <summary>A parent has seen the things to check up to this time; only newer ones are counted on the Now page.</summary>
    public void MarkAlertsSeen(DateTimeOffset upTo, DateTimeOffset now)
    {
        if (upTo > now) upTo = now; // Never hide what hasn't happened yet.
        UpdateState(s => s.AlertsSeenUpTo >= upTo ? s : s with { AlertsSeenUpTo = upTo });
        _todayAt = DateTimeOffset.MinValue; // Count again at once.
    }

    /// <summary>The antivirus on this PC, for the Parent panel.</summary>
    public AntivirusInfo AntivirusInfo
    {
        get
        {
            lock (_gate)
                return new((_state.Antivirus ?? new()).Where(a => a.Confirmed).Select(a => a.Id).ToList(), _config.AntivirusWithPassword.ToList(), _state.AntivirusNews.ToList());
        }
    }

    /// <summary>The antivirus as Windows lists it, in words, or the ones FocusGuard found when Windows has no list.</summary>
    public string AntivirusNames() => PcFacts.Antivirus(PcFactsReader.Antivirus(), AntivirusInfo.Found.Select(Antivirus.NameOf).ToList());

    /// <summary>Notes which antivirus is there now, and tells the parent about any that came or went.</summary>
    public void AntivirusSeen(IReadOnlySet<string> found, IReadOnlySet<string> unsure, DateTimeOffset now)
    {
        List<AntivirusNews> news;
        lock (_gate)
        {
            (var here, news) = Antivirus.Compare(_state.Antivirus, found, unsure, now);
            if (_state.Antivirus is { } before && before.SequenceEqual(here)) return;
            // The password went with it, so one installed again starts without.
            var gone = news.Where(n => n.Change == AntivirusChange.Gone).Select(n => n.Id).ToHashSet();
            if (_config.AntivirusWithPassword.Any(gone.Contains)) UpdateConfig(c => c with { AntivirusWithPassword = c.AntivirusWithPassword.Where(id => !gone.Contains(id)).ToList() });
            UpdateState(s => s with { Antivirus = here, AntivirusNews = Antivirus.Add(s.AntivirusNews, news) });
        }
        foreach (var entry in news.Select(Antivirus.Entry))
        {
            _log.LogWarning("Alert: {Item}: {Detail}", entry.ItemName, entry.Detail);
            NoteForPhones(entry);
        }
    }

    /// <summary>What may be stopping FocusGuard, to begin a sentence with (see <see cref="Antivirus.MayBlock"/>).</summary>
    public string MayBlock
    {
        get { lock (_gate) return Antivirus.MayBlock((_state.Antivirus ?? new()).Where(a => a.Confirmed).Select(a => a.Id).ToList()); }
    }

    /// <summary>What Windows' logs say stopped FocusGuard lately, as a sentence, or null.</summary>
    /// <param name="online">Whether it was stopped from getting online, or from doing something on the PC.</param>
    public string? LogSaysWhy(bool online)
    {
        try { return OperatingSystem.IsWindows() && WindowsLogReader.Newest(_log, online) is { } found ? WindowsLogs.Describe(found, TrustedClock.Now) : null; }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Could not look in Windows' logs");
            return null;
        }
    }

    /// <summary>What stopped FocusGuard doing something, as far as it can tell, and what a parent can do. Reads Windows' logs, so not while holding a lock.</summary>
    public string WhyStopped()
    {
        if (LogSaysWhy(online: false) is { } said) return said;
        AntivirusNews? came;
        bool known;
        var now = TrustedClock.Now;
        lock (_gate)
        {
            came = _state.AntivirusNews?.LastOrDefault(n => n.Change == AntivirusChange.New && now - n.At < TimeSpan.FromDays(7));
            known = _state.Antivirus?.Any(a => a.Confirmed) == true;
        }
        // Kept short: a phone shows 200 characters.
        return came is not null ? $"{MayBlock} (new here, {LateNews.When(came.At, now)}) may be stopping it: check its rules for FocusCollie."
            : $"{MayBlock} may be stopping it: check its rules for FocusCollie{(known ? ", and put a password on it" : "")}.";
    }

    public void AlertStartBlocked() => Alert("start-blocked", "FocusCollie",
        $"FocusCollie can't start Windows tools, so it can't update itself. Blocking still works. {WhyStopped()}", TimeSpan.FromHours(12));

    /// <summary>A parent says an antivirus has a password, or has none. False when that was already noted.</summary>
    public bool SetAntivirusPassword(string id, bool has)
    {
        lock (_gate)
        {
            if (_config.AntivirusWithPassword.Contains(id) == has) return false;
            UpdateConfig(c => c with { AntivirusWithPassword = has ? c.AntivirusWithPassword.Append(id).ToList() : c.AntivirusWithPassword.Where(i => i != id).ToList() });
            return true;
        }
    }

    /// <summary>A parent has seen what FocusGuard changed by itself up to this time.</summary>
    public void MarkChangesSeen(DateTimeOffset upTo, DateTimeOffset now)
    {
        if (upTo > now) upTo = now;
        UpdateState(s => s.ChangesSeenUpTo >= upTo ? s : s with { ChangesSeenUpTo = upTo });
        _todayAt = DateTimeOffset.MinValue;
    }

    /// <summary>The installed programs have been listed and sorted since FocusGuard started.</summary>
    public bool AppsLookedAt { get => _appsLookedAt; private set => _appsLookedAt = value; }
    private volatile bool _appsLookedAt;

    /// <summary>
    /// Sorting the apps already on a new PC is part of setting it up, so none of that counts as a change to look at.
    /// </summary>
    public void FirstLookDone()
    {
        AppsLookedAt = true;
        lock (_gate) if (_state.ChangesSeenUpTo is not null) return;
        UpdateState(s => s.ChangesSeenUpTo is null ? s with { ChangesSeenUpTo = TrustedClock.Now } : s);
        _todayAt = DateTimeOffset.MinValue;
    }

    /// <summary>The group a program with this file name is in when it's on no list.</summary>
    public Group GroupOfUnlisted(string exeName)
    {
        lock (_gate) return new RuleEngine(_config, _state, RulesZone(_config)).GroupFor(null, RuleEngine.UnlistedAppId(exeName));
    }

    /// <summary>What FocusGuard changed by itself that no parent has looked at yet, newest first.</summary>
    public List<ActivityEntry> UnseenChanges(DateTimeOffset now)
    {
        lock (_gate)
        {
            TodayCounts(now);
            return _unseenChanges;
        }
    }

    /// <summary>The report of closed programs a parent can send to FocusGuard (see <see cref="AppReport"/>).</summary>
    public string MakeReport(DateTimeOffset now)
    {
        List<SeenApp> apps;
        LimiterConfig config;
        lock (_gate)
        {
            config = _config;
            var engine = new RuleEngine(_config, _state, RulesZone(_config));
            apps = _seen.Snapshot(a => Classify(engine, a)).Select(WithGroup).ToList();
        }
        var closed = AppReport.Closed(apps, _activity.Recent(now - ActivityLog.KeepFor, 5000));
        // Reading signatures can take a while, so not while holding the lock.
        return AppReport.Build(AppVersion, PcFactsReader.Windows(), AntivirusNames(), config, closed, now,
            p => ProgramFiles.Publisher(p), p => Essentials.IsEssential(p, ProgramFiles.Folders, ProgramFiles.IsOneDrive) || ProgramFiles.IsOwnSetup(p) || ProgramFiles.IsSecuritySoftware(p) || ProgramFiles.StaysOpen(p), ProgramFiles.Folders,
            OperatingSystem.IsWindows() ? config.EnforcedUsers.Concat(Accounts.LocalProfiles().SelectMany(p => new[] { p.Name, p.Folder })) : config.EnforcedUsers,
            apps.Where(p => p.Unchecked).ToList());
    }

    // ---------- What we found ----------

    private int? _suggestionsWaiting, _stillChecking, _stillUnknown, _toChoose;

    private List<string>? _sentPrograms;

    /// <summary>The unknown programs already sent from this PC.</summary>
    public IReadOnlySet<string> SentPrograms
    {
        get { lock (_gate) return Sent().ToHashSet(); }
    }

    /// <summary>A damaged list only means a program may be sent again.</summary>
    private List<string> Sent()
    {
        if (_sentPrograms is not null) return _sentPrograms;
        try { return _sentPrograms = _store.LoadSentPrograms(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            _log.LogWarning(ex, "Could not read which programs were sent");
            return _sentPrograms = new();
        }
    }

    public void NoteSent(UnknownProgram program)
    {
        lock (_gate)
        {
            _sentPrograms = Sent().Concat(UnknownPrograms.KeysOf(program)).Distinct().TakeLast(5000).ToList();
            try { _store.SaveSentPrograms(_sentPrograms); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.LogWarning(ex, "Could not save which programs were sent"); }
        }
    }

    /// <summary>The Windows accounts on this PC and their folders, and the PC's name: never sent anywhere.</summary>
    private List<string> People() => Config.EnforcedUsers.Select(u => u.Split('\\').Last()).Append(Environment.MachineName)
        .Concat(Config.HomeworkList?.Children.Select(c => c.Name) ?? Array.Empty<string>())
        .Concat(OperatingSystem.IsWindows() ? Accounts.LocalProfiles().SelectMany(p => new[] { p.Name, p.Folder }) : Array.Empty<string>()).ToList();

    public string HidePeople(string text) => AppReport.HidePeople(text, People());

    /// <summary>The app a parent is uninstalling, if any.</summary>
    public UninstallWatch Uninstalling { get; } = new();

    /// <summary>Takes programs whose files have gone off the apps list, after an uninstall. Their rules stay, for if they come back.</summary>
    public void ForgetGone()
    {
        List<string> paths;
        lock (_gate) paths = _seen.Snapshot().Select(a => a.Path).ToList();
        var gone = paths.Where(ProgramFiles.IsGone).ToDictionary(p => p, _ => (string?)null, StringComparer.OrdinalIgnoreCase);
        lock (_gate)
            if (_seen.Forget(gone)) SaveSeenNow();
    }

    /// <summary>When the newest program came onto the list.</summary>
    public DateTimeOffset NewestListed { get { lock (_gate) return _seen.NewestListed; } }

    /// <summary>
    /// Every program found on this PC, with what it does and a suggestion. The first time, it reads the signature of each
    /// one, which can take a minute, so it isn't done while holding the lock.
    /// </summary>
    public List<FoundItem> WhatWeFound(DateTimeOffset now)
    {
        List<SeenApp> apps;
        LimiterConfig config;
        CategoryList categories;
        var complete = AppsLookedAt;
        lock (_gate)
        {
            (config, categories) = (_config, _categories);
            var engine = new RuleEngine(_config, _state, RulesZone(_config));
            apps = _seen.Snapshot(a => Classify(engine, a)).Select(WithGroup).Where(a => a.PartOf is null).ToList();
        }
        var (sent, people) = (SentPrograms, People());
        var afterLearning = WithoutLearning(config, new LimiterState());
        var items = new List<FoundItem>();
        var shares = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        // Each network share is only tried once, because one that doesn't answer keeps us waiting.
        bool CanRead(string path)
        {
            if (path.StartsWith(@"\\", StringComparison.Ordinal) && Path.GetPathRoot(path) is { Length: > 0 } share)
            {
                if (!shares.TryGetValue(share, out var there)) shares[share] = there = Directory.Exists(share);
                if (!there) return false;
            }
            return File.Exists(path);
        }
        bool MayTell(string path) => afterLearning.MatchApp(ProgramFiles.AppFor(path, config)) is not { } rule || AppGroups.IsAlways(config, rule.Group, rule.GroupId);
        foreach (var app in apps)
        {
            var decided = app.RuleId is not null && !app.Unchecked;
            if (!CanRead(app.Path))
            {
                if (ProgramFiles.IsGone(app.Path) && !app.OpenedLately(now)) continue;
                // Nothing is read: on a drive or PC that isn't there, each try can take long.
                items.Add(new FoundItem
                {
                    Path = app.Path, Name = app.DisplayName, What = ProgramGuide.MissingText, Advice = Advice.YouChoose, Missing = true, Decided = decided, LeftOpen = app.Unchecked,
                    Group = decided ? app.Group : null, InGroupId = app.GroupId, WouldClose = app.RuleId is null && afterLearning.GroupForPath(null, app.Path) != Group.Always,
                });
                continue;
            }
            var facts = ProgramFiles.FactsFor(app.Path);
            var security = ProgramFiles.IsSecuritySoftware(app.Path);
            // One that is never closed, such as OneDrive's helpers, can still be on the list from an older version that did close it.
            var helper = !security && (ProgramFiles.StaysOpen(app.Path) || Essentials.IsEssential(app.Path, ProgramFiles.Folders, ProgramFiles.IsOneDrive));
            var package = ProgramFiles.TrustedPackage(app.Path);
            var store = StoreAnswerFor(app.Path);
            var key = UnknownPrograms.KeyOf(app.Path, ProgramFiles.OwnName(app.Path), facts.Publisher);
            var known = ProgramGuide.Explain(new ProgramToExplain(app.Path, app.DisplayName, facts, package, store, helper, security,
                AppCategories.MayBeTool(categories, app.Path) ? ProgramFiles.Sha256(app.Path) : null), categories, ProgramFiles.Folders, ProgramAnswers.Current.For(key));
            // A Store app is only unknown once the Store has been asked whether it is a game.
            var looking = package is not null && store is null;
            // One nobody could explain is kept here too: it may be sent once more, and its details tell the parent something.
            var unknown = (!known.Known || known.What == ProgramGuide.NotFoundOutText) && !decided && !looking;
            var need = ProgramGuide.NeedFor(new ProgramToExplain(app.Path, app.DisplayName, facts, package), ProgramFiles.Folders);
            items.Add(new FoundItem
            {
                Need = need?.Need, Why = need?.Why, After = need?.After,
                Path = app.Path, What = known.What,
                // One whose own file gives no name is listed by its file name. Windows may show a better one.
                Name = known.Name == Path.GetFileNameWithoutExtension(app.Path) ? ProgramFiles.ShownName(app.Path) ?? known.Name : known.Name,
                Company = Signers.CompanyText(facts.Publisher), Advice = known.Advice, GroupId = known.GroupId,
                PcMaker = PcMaker.Of(ProgramFiles.PcManufacturer, facts.Publisher),
                StillLooking = looking,
                Answered = known.Known && key is not null && sent.Contains(key),
                Known = known.Known, AlwaysOpen = known.AlwaysOpen, Decided = decided, LeftOpen = app.Unchecked, Group = decided ? app.Group : null, InGroupId = app.GroupId,
                WouldClose = !known.AlwaysOpen && app.RuleId is null && afterLearning.GroupForPath(null, app.Path) != Group.Always,
                Send = unknown && UnknownPrograms.From(app.Path, ProgramFiles.OwnName(app.Path), facts.Publisher, ProgramFiles.FileVersion(app.Path), ProgramFiles.Sha256(app.Path), ProgramFiles.Folders, people,
                    ProgramFiles.MoreFacts(app.Path, categories, StoreAnswerFor, MayTell)) is { } send ? send : null,
                ListedAt = app.ListedAt ?? (app.FirstSeen == DateTimeOffset.MinValue ? null : app.FirstSeen), LeftOut = config.SendLeaveOut.Contains(app.Path, StringComparer.OrdinalIgnoreCase),
            });
            // The same test as for the programs that are running when blocking starts, so what a parent is told is what happens.
            if (!decided && !known.AlwaysOpen && (!known.Known || known.What == ProgramGuide.NotFoundOutText) &&
                RunningScan.MayLeaveOpen(app.Path, app.DisplayName, facts, ProgramFiles.Folders, categories, store)) items[^1] = items[^1] with { StaysOpen = true };
            if (items[^1].Send is { } mine && sent.Contains(UnknownPrograms.Key(mine)))
                items[^1] = items[^1] with { Sent = true, Again = known.Known && mine.HasMore && !sent.Contains(UnknownPrograms.MoreKey(mine)) };
        }
        lock (_gate)
            (_suggestionsWaiting, _stillChecking, _stillUnknown, _toChoose) =
                (ProgramGuide.Waiting(items, config.Groups), complete ? Learning.StillChecking(config, items) : null, items.Count(i => i.StaysOpen), ProgramGuide.ToChoose(items, config.Groups));
        return items;
    }

    /// <summary>
    /// A fresh install that skips learning checks the running programs first. It waits until the Store has been asked about
    /// the Store apps, but no longer than <paramref name="tooLong"/>. True once there is nothing left to do.
    /// </summary>
    public bool CheckFirstNow(DateTimeOffset now, bool tooLong)
    {
        if (!Config.CheckFirst) return true;
        if (!StoreAsked && !tooLong) return false;
        // The last thing that keeps apps on no list open goes in the same change that marks the unknown ones.
        UpdateConfigAndCheckPrograms(c => c with { CheckFirst = false }, now);
        return true;
    }

    /// <summary>The installed Store apps have been looked up since FocusGuard started.</summary>
    public bool StoreAsked { get; set; }

    public List<ActivityEntry> RecentActivity(DateTimeOffset since, int max)
    {
        var entries = OwnChanges.MarkUndoable(_activity.Recent(since, max), Config);
        lock (_gate) return _foundSites.MarkUndoable(entries, _config);
    }

    /// <summary>The name to show for a rule id, e.g. "Minecraft", or "Other apps and sites" for unlisted ones.</summary>
    public string NameForRule(string? ruleId)
    {
        lock (_gate)
        {
            if (_config.Rules.FirstOrDefault(r => r.Id == ruleId) is { } rule) return SameApp.Name(rule);
            if (ruleId == PcHours.RuleId) return PcHours.MoreTime;
            if (SiteNames.FromId(ruleId) is { } site) return SiteNames.Display(site);
            if (Rewards.NameOf(_config.Groups, ruleId) is { } earned) return earned;
            if (ruleId is null || ruleId == RuleEngine.UnlistedRuleId || !RuleEngine.IsUnlisted(ruleId)) return "Other apps and sites";
            // One app on no list: the name it gives itself, from the apps seen on this PC, or its file name.
            var exe = ruleId[(RuleEngine.UnlistedRuleId.Length + 1)..];
            var seen = _seen.Snapshot().Where(a => string.Equals(a.ExeName, exe, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(a => a.LastSeen).FirstOrDefault();
            return seen?.DisplayName is { Length: > 0 } name ? name : Path.GetFileNameWithoutExtension(exe);
        }
    }

    public void RecordBlock(BlockEvent e)
    {
        lock (_gate)
        {
            _recentBlocks.AddFirst(e);
            while (_recentBlocks.Count > MaxRecentBlocks) _recentBlocks.RemoveLast();
        }
    }

    private sealed record AccountsAt(long Tick, List<Accounts.Profile> List);
    private volatile AccountsAt? _accountsHere;

    /// <summary>The accounts on this PC, looked up once a minute at most, because the status is asked for all the time.</summary>
    private List<Accounts.Profile> AccountsHere()
    {
        if (!OperatingSystem.IsWindows()) return new();
        if (_accountsHere is { } known && Environment.TickCount64 - known.Tick < 60_000) return known.List;
        var list = Accounts.People();
        _accountsHere = new AccountsAt(Environment.TickCount64, list);
        return list;
    }

    public StatusInfo BuildStatus(DateTimeOffset now)
    {
        var status = StatusWithHelpers(now);
        var accounts = AccountsHere();
        var limited = Accounts.Limited(accounts, Config).Select(a => a.Name).ToList();
        status = status with { LimitedAccounts = limited, OtherAccounts = limited.Count < accounts.Count };
        // Programs the PC needs are left out of the apps list, like Windows' own, unless a parent has put one on a list.
        // Outside the lock, because the first look at a program reads its signature.
        var apps = new List<SeenApp>();
        foreach (var app in status.SeenApps)
        {
            if (app.PartOf is not null) continue; // Goes with its app, so there is nothing to choose.
            if (ProgramFiles.IsKnownSecuritySoftware(app.Path) || (app is { KeptOpen: true, RuleId: null } && !ProgramFiles.IsShown(app.Path))) continue;
            if ((app.RuleId is null || app.Unchecked) && !app.OpenedLately(now) && ProgramFiles.IsGone(app.Path)) continue; // Nothing left to sort.
            if (app.RuleId is not null || !ProgramFiles.StaysOpen(app.Path)) apps.Add(app);
            else if (ProgramFiles.IsShown(app.Path)) apps.Add(app with { Group = Group.Always, KeptOpen = true });
        }
        if (status.Enabled && status.StopStartupApps && StartupStoppedPrograms is { Count: > 0 } stopped)
            apps = apps.Select(a => StartupApps.IsStopped(a, stopped) ? a with { StartupStopped = true } : a).ToList();
        return status with { SeenApps = apps, Rules = WithMakers(status.Rules, status.SeenApps, Config) };
    }

    /// <summary>
    /// Adds the maker to rules that share a name with another and have nothing else in common with it (<see cref="SameApp"/>):
    /// a parent's choice keeps no maker on the rule, so it comes from the copies of the program on this PC, when they all agree.
    /// </summary>
    private static List<RuleSummary> WithMakers(List<RuleSummary> rules, IReadOnlyList<SeenApp> seen, LimiterConfig config)
    {
        var shared = rules.Where(r => r.Kind == RuleKind.App).GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)
            .SelectMany(g => g).Where(r => r.Same is null).Select(r => r.Id).ToHashSet();
        if (shared.Count == 0) return rules;
        var byId = config.Rules.GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.First());
        string? MakerOfCopies(string id)
        {
            // A copy that has gone has no maker to read, and says nothing either way.
            var makers = seen.Where(a => a.RuleId == id && !ProgramFiles.IsGone(a.Path)).Select(a => Signers.Organisation(ProgramFiles.Publisher(a.Path))).Distinct().ToList();
            return makers is [{ } one] ? one : null;
        }
        return rules.Select(r => shared.Contains(r.Id) && byId.TryGetValue(r.Id, out var rule) && MakerOfCopies(r.Id) is { } maker ? r with { Same = SameApp.Key(rule, maker) } : r).ToList();
    }

    /// <summary>These rules and the other copies of the same apps, so unlocking one opens the app whichever copy starts.</summary>
    public List<string> WithSameApp(List<string> ids)
    {
        var rules = BuildStatus(TrustedClock.Now).Rules;
        var more = ids.Select(id => rules.FirstOrDefault(r => r.Id == id)).Where(r => r?.Same is not null)
            .SelectMany(r => rules.Where(o => o.Same == r!.Same && string.Equals(o.Name, r.Name, StringComparison.OrdinalIgnoreCase)).Select(o => o.Id));
        return ids.Concat(more).Distinct().Take(Asks.MaxItems).ToList();
    }

    private StatusInfo StatusWithHelpers(DateTimeOffset now)
    {
        lock (_gate)
        {
            PruneExpired(now);
            var engine = new RuleEngine(_config, _state, RulesZone(_config));
            var mode = engine.ActiveMode(now);
            var today = TodayCounts(now);
            bool UsedUp(AppGroup g) => engine.LimitToday(g, now) is { } limit && engine.UsedSeconds(g.Id, now) >= limit * 60;
            return new StatusInfo
            {
                Mode = mode?.Kind.ToString() ?? "Normal",
                ModeUntil = mode?.Until,
                ActiveOverrides = _state.Overrides.ToList(),
                RecentBlocks = _recentBlocks.ToList(),
                PendingRequests = _state.PendingRequests.ToList(),
                // Makers read from the programs' files are added in BuildStatus, outside the lock.
                Rules = _config.Rules.Select(r => new RuleSummary(r.Id, SameApp.Name(r), r.Kind, r.Group, r.GroupId) { AllowInHomework = r.AllowInHomework, Same = SameApp.Key(r) }).ToList(),
                PinSet = _config.ParentPin is not null,
                MaintenanceUntil = _state.MaintenanceUntil > now ? _state.MaintenanceUntil : null,
                Enabled = _config.Enabled,
                AppsLookedAt = AppsLookedAt,
                DefaultGroup = _config.DefaultGroup,
                Learning = _config.Learning is { } plan ? new LearningInfo
                {
                    StartedAt = plan.StartedAt, Until = plan.Until, Finished = now >= plan.Until || Learning.IsEarly(_config, _state.LearningReadyAt, now),
                    Early = Learning.IsEarly(_config, _state.LearningReadyAt, now), Checking = _stillChecking, Unknown = _stillUnknown, Choose = _toChoose,
                    NeedYou = _suggestionsWaiting, ToldAt = _state.LearningToldAt,
                } : null,
                SendUnknown = _config.SendUnknown,
                SendUnknownFrom = _config.SendUnknownFrom,
                SendSoon = _config.SendSoon,
                SeenApps = _seen.Snapshot(a => Classify(engine, a)).Select(a => WithGroup(a)).ToList(),
                Groups = _config.Groups.ToList(),
                AutoSortApps = _config.AutoSortApps,
                SiteHistoryOn = _config.SiteHistoryOn,
                SearchWordsOn = _config.SearchWordsOn,
                BrowserGamesOff = _config.BrowserGamesOff,
                SafeSearchOn = _config.SafeSearchOn,
                ClosingNotice = (int)ClosingNotice.Time(_config).TotalMinutes,
                Language = _config.Language,
                NoAiAnswersOn = _config.NoAiAnswersOn,
                NoAiAnswersReady = NoAiAnswers.Extension is not null,
                NoAiAnswersWaiting = NoAiAnswersWaiting,
                SendSites = _config.SendSites,
                SiteQuestions = SiteQuestionsNow(),
                OtherBrowsersBlocked = _config.BlocksOtherBrowsers,
                OtherBrowsersFollowWebsites = _config.OtherBrowsersBlocked is null,
                SiteHistoryTold = _config.SiteHistoryTold,
                StopStartupApps = _config.StopStartupApps,
                StartupStopped = StartupStopped.ToList(),
                StopAppsOpening = _config.StopsAppsOpening,
                UsedToday = _config.Groups.ToDictionary(g => g.Id, g => engine.UsedSeconds(g.Id, now)),
                LimitToday = _config.Groups.Where(g => engine.LimitToday(g, now) is not null).ToDictionary(g => g.Id, g => engine.LimitToday(g, now)!.Value),
                ClosedToday = today.Closed, AskedToday = today.Asked, AlertsToday = today.Alerts,
                ChangesUnseen = _unseenChanges.Count, ChangesUpTo = _unseenChanges.FirstOrDefault()?.At,
                ClosingSoon = _config.Enabled
                    ? _closingSoon.Concat(now - _sitesReportedAt <= SiteReportLife ? _sitesClosingSoon : new()).Where(c => c.At > now).ToList()
                    : new List<ClosingSoon>(),
                Homework = _config.Homework,
                HomeworkChoices = HomeworkRules.HasChoices(_config),
                HomeworkTimeUntil = engine.HomeworkUntil(now),
                HomeworkStartsAt = engine.HomeworkStartsAt(now),
                Day = DaySummary.For(_config, _state, now, RulesZone(_config)),
                HomeworkToDo = ChildHomework.Card(_config, _homework, HomeworkProviders.Current, now, RulesZone(_config)),
                HomeworkWebsites = HomeworkProviders.Current.Providers,
                SpecialDays = SpecialDays.Current(_config, now, RulesZone(_config)),
                SiteLimits = _config.SiteLimits.ToList(),
                SiteLimitsToday = SiteLimits.Today(_config, engine, now),
                Rewards = _config.Rewards,
                PcHours = _config.PcHours,
                ParentLock = _config.ParentLock,
                PinOff = PinOff,
                PcAllowed = engine.PcAllowed(now),
                PcOpensAt = engine.PcAllowed(now) ? null : engine.PcOpensAt(now),
                ClosedNow = ModeLine.Closed(_config.Groups.Where(g => !_state.Overrides.Any(o => o.Until > now && o.RuleId == Rewards.UnlockId(g.Id))), now, RulesZone(_config), UsedUp, t => engine.HomeworkUntil(t) is not null, _config),
                Next = ModeLine.Next(_config.Groups, now, RulesZone(_config), UsedUp, t => engine.HomeworkUntil(t) is not null, _config),
                SeriousBlocked = _config.WebsitesOn && SiteListGroups.All.Any(g => g.Serious && SiteListGroups.ChoiceFor(_config, g).Group == Group.Blocked),
                WebsitesOn = _config.WebsitesOn,
                SiteDefaultGroup = _config.SiteDefaultGroup,
                Sites = _seenSites.Summarise(_config, now, _siteLists),
                SiteLists = SiteListGroups.Summarise(_config, _siteLists),
                SiteListsUpdated = SiteListsChecked,
                SiteListsProblem = _config.WebsitesOn ? SiteListsProblem : null,
                AppVersion = AppVersion,
                ParentEmailMasked = _config.ParentEmail is { Length: > 0 } email ? ParentEmail.Mask(email) : null,
                PinResetWaits = WaitingPinReset.Needed(_config),
                PinResetAt = WaitingPinReset.Current(_config, now)?.ReadyAt,
                PinResetReady = WaitingPinReset.Current(_config, now)?.IsOver(now) == true,
                WordSet = _config.MemorableWord is not null,
                AuthenticatorOn = _config.AuthenticatorSecret is not null,
                ParentAccountOn = _config.ParentAccount is not null,
                PinAsk = PinApproval.Current(now),
                AccountAsk = AccountApproval.Current(now),
                Phones = PhonesSource?.Invoke() ?? new List<PhoneSummary>(),
                SharedWith = SharedWithSource?.Invoke() ?? new List<string>(),
                Lists = ListsInUse(),
                ListsCheckedAt = ListsCheckedAt,
                ListsChecking = ListsChecking,
                ListsResult = ListsResult,
                UpdateStatus = _config.AutoUpdate ? _updateStatus : "Automatic updates are off",
                BetaUpdates = _config.BetaUpdates,
                UpdatePercent = UpdatePercent,
                UpdatingTo = UpdatingTo,
            };
        }
    }

    private void PruneExpired(DateTimeOffset now)
    {
        var expired = _state.Overrides.Any(o => o.Until <= now)
            || _state.PendingRequests.Any(TooOld);
        if (!expired) return;
        _state = _state with
        {
            Overrides = _state.Overrides.Where(o => o.Until > now).ToList(),
            PendingRequests = _state.PendingRequests.Where(r => !TooOld(r)).ToList(),
        };
        SaveStateNow();
        _stateStamp = Stamp(_store.StatePath);

        bool TooOld(TimeRequest r) => r.At < now - (Rewards.IsRequest(r.RuleId) ? Rewards.RequestLife : TimeSpan.FromHours(12));
    }

    private static DateTime Stamp(string path) => File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
}
