using System.Diagnostics;
using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>
/// Tells the service which websites are open, and closes the ones whose time is up. Browser policies stop blocked
/// pages from loading, but a page that is already open stays open, so its tab is reloaded and the browser then blocks
/// it. Runs on its own thread, so a slow browser never holds up the tray.
/// </summary>
internal sealed class BrowserWatcher : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan NotWatchedInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan BetweenTries = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan TabCheckInterval = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan TabRetryAfter = TimeSpan.FromMinutes(2), TabRetrySoon = TimeSpan.FromSeconds(15);
    private const int SoonTabTries = 3;
    private static readonly TimeSpan UnreadLimit = TimeSpan.FromSeconds(30), FrozenLimit = TimeSpan.FromSeconds(60), ReadCheckInterval = TimeSpan.FromSeconds(5);
    private const int MaxRemembered = 100;

    private sealed class WindowState
    {
        public string? Page;      // The site and path, e.g. "bbc.co.uk/iplayer".
        public SiteSearch? Search; // Words searched for on it.
        public string RememberedAs = "";
        public string Title = "";
        public bool Blocked;      // The page showing was not allowed when last checked.
        public bool Reloaded;     // It has been reloaded since then, so what shows now is the browser's own answer.
        public int Tries;
        public DateTime TriedAt;
        public string? OpenTitle; // The title the page had while it was allowed.
        public TimeSpan Unread;   // How long it has gone unread, adding up the looks, so time asleep doesn't count.
        public DateTime ReadCheckedAt;
        public bool CanRead = true;
        public bool Frozen;       // Not answering at all, which can be a slow PC, so it gets longer.
        public int ListTries;     // Reloads of a page whose ready-made group is allowed, while the browser catches up.
    }

    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<IntPtr, WindowState> _states = new();
    /// <summary>The part of a title that gives a site away when its tab isn't showing, with the last page seen that had it.</summary>
    private readonly Dictionary<string, (string Page, DateTime At)> _marks = new();
    private readonly Dictionary<string, (DateTime Next, int Tries)> _tabsTried = new();
    private DateTime _tabsCheckedAt;

    public BrowserWatcher()
    {
        var thread = new Thread(Run) { IsBackground = true, Name = "Browser watcher" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        _alive = new System.Threading.Timer(_ => SayAlive(), null, TimeSpan.Zero, TimeSpan.FromSeconds(4));
    }

    private readonly System.Threading.Timer _alive;
    /// <summary>When a look at the browsers last worked, or when this started.</summary>
    private long _lookedAt = Environment.TickCount64;

    /// <summary>
    /// The service closes the browsers if the tray goes quiet. This has its own timer because one look can take a
    /// while when a page is busy, but a watcher stuck for a minute isn't watching.
    /// </summary>
    private void SayAlive()
    {
        if (Environment.TickCount64 - Interlocked.Read(ref _lookedAt) > 60_000) return;
        _ = PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.TrayAlive });
    }

    private void Run()
    {
        BrowserWindows? browsers = null;
        while (!_stop.IsCancellationRequested)
        {
            var wait = Interval;
            try
            {
                browsers ??= new BrowserWindows();
                if (!Check(browsers)) wait = NotWatchedInterval;
                Interlocked.Exchange(ref _lookedAt, Environment.TickCount64);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Browser check failed: {ex}"); // Try again next time; the policies still apply.
            }
            _stop.Token.WaitHandle.WaitOne(wait);
        }
    }

    /// <summary>One look at every browser window. Returns false when this person isn't covered by the rules.</summary>
    private bool Check(BrowserWindows browsers)
    {
        var now = DateTime.UtcNow;
        var gap = TimeSpan.FromMilliseconds(Environment.TickCount64 - _startedLookAt);
        _startedLookAt = Environment.TickCount64;
        // Nothing can be read while the PC is locked, and after a long gap (asleep, or held up) the count starts again.
        _sinceLook = gap > MostBetweenLooks || !BrowserWindows.DesktopShowing() ? null : gap;
        var windows = browsers.List();
        foreach (var gone in _states.Keys.Except(windows.Select(w => w.Handle)).ToList()) _states.Remove(gone);
        foreach (var window in windows) ReadPage(browsers, window, now);
        var answering = windows.Where(w => !_states[w.Handle].Frozen).ToList();
        FindPlaying(browsers, answering, now);

        // A video in a pop-out or a hidden tab is being watched or listened to, so it counts the same as one showing.
        var showing = windows.Where(w => !w.Minimised).Select(w => _states[w.Handle].Page).OfType<string>().Concat(_playing).Distinct().ToList();
        var background = windows.Where(w => w.Minimised).Select(w => _states[w.Handle].Page).OfType<string>().Concat(_marks.Values.Select(m => m.Page)).Distinct().ToList();
        var unreadable = windows.Where(w => _states[w.Handle] is var s && s.Unread >= (s.Frozen ? FrozenLimit : UnreadLimit)).Select(w => w.ProcessId).Distinct().ToList();
        var searches = windows.Where(w => !w.Minimised).Select(w => _states[w.Handle].Search).OfType<SiteSearch>().Distinct().ToList();
        _front = BrowserWindows.InUse(NobodyThere);
        _pageInUse = _front is { } front && windows.Any(w => w.Handle == front.Handle && !w.Minimised) ? _states[front.Handle].Page : null;
        var response = Ask(showing, background, unreadable, searches);
        if (!response.Ok) return true;
        if (response.Verdicts is null) return false;

        var verdicts = response.Verdicts.ToDictionary(v => v.Page);
        foreach (var window in answering)
        {
            var state = _states[window.Handle];
            if (state.Page is { } page && verdicts.TryGetValue(page, out var verdict)) Act(browsers, window, state, verdict, now);
        }
        var closing = _marks.Where(m => verdicts.TryGetValue(m.Value.Page, out var v) && v.CloseNow).ToList();
        if (closing.Count > 0 && now - _tabsCheckedAt >= TabCheckInterval)
        {
            _tabsCheckedAt = now;
            foreach (var window in answering) CheckBackgroundTabs(browsers, window, closing.Select(c => c.Key).ToList(), showing, now);
        }
        return true;
    }

    private static readonly TimeSpan MostBetweenLooks = TimeSpan.FromSeconds(15);
    private long _startedLookAt;
    private TimeSpan? _sinceLook;

    /// <summary>After this long without the mouse or keyboard, nobody is taken to be using the page in front.</summary>
    private static readonly TimeSpan NobodyThere = TimeSpan.FromMinutes(3);
    private (IntPtr Handle, int ProcessId)? _front;
    /// <summary>The page in the window in front, while somebody is there. Time for rewards is counted from this.</summary>
    private string? _pageInUse;

    private void CountUnread(WindowState state, bool unread) =>
        state.Unread = unread && _sinceLook is { } time ? state.Unread + time : TimeSpan.Zero;

    private IpcResponse Ask(List<string> showing, List<string> background, List<int>? unreadable = null, List<SiteSearch>? searches = null) =>
        PipeClient.SendAsync(new IpcRequest
        {
            Command = IpcCommands.SitesOpen, Sites = showing, BackgroundSites = background, Unreadable = unreadable, Searches = searches, PageInUse = _pageInUse, FrontProcess = _front?.ProcessId, ScreenLocked = !BrowserWindows.DesktopShowing(), FirefoxWindows = FirefoxRules.Ready ? BrowserWindows.Firefox() : null, Extensions = ExtensionNames(showing.Concat(background)),
        }).GetAwaiter().GetResult();

    private readonly Dictionary<string, DateTime> _extensionsLookedFor = new();

    /// <summary>What the extensions with a page open are called, so a parent can tell which one it is.</summary>
    private Dictionary<string, string>? ExtensionNames(IEnumerable<string> pages)
    {
        Dictionary<string, string>? names = null;
        foreach (var id in pages.Select(SiteNames.ExtensionId).OfType<string>().Distinct())
        {
            if (BrowserExtensions.NameOf(id) is null && (!_extensionsLookedFor.TryGetValue(id, out var at) || (DateTime.UtcNow - at).Duration() > TimeSpan.FromMinutes(1)))
            {
                _extensionsLookedFor[id] = DateTime.UtcNow;
                BrowserExtensions.Remember(id, BrowserExtensions.Find(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), id));
            }
            if (BrowserExtensions.NameOf(id) is { } name) (names ??= new())[id] = name;
        }
        return names;
    }

    private List<string> _playing = new();
    private DateTime _playingCheckedAt;

    /// <summary>Finds pages playing in tabs that aren't showing, by the sites remembered from when they were.</summary>
    private void FindPlaying(BrowserWindows browsers, List<BrowserWindows.Window> windows, DateTime now)
    {
        if (now - _playingCheckedAt < TabCheckInterval && now >= _playingCheckedAt) return;
        _playingCheckedAt = now;
        var found = new List<string>();
        foreach (var window in _marks.Count == 0 ? new() : windows)
            foreach (var tab in browsers.Tabs(window.Handle).Where(t => (window.Minimised || !t.Selected) && PageTitles.IsPlaying(t.Name)))
                if (tab.Selected && _states[window.Handle].Page is { } page) found.Add(page);
                else if (_marks.FirstOrDefault(m => PageTitles.HasMark(tab.Name, m.Key)).Value.Page is { } remembered) found.Add(remembered);
        _playing = found;
    }

    private void ReadPage(BrowserWindows browsers, BrowserWindows.Window window, DateTime now)
    {
        if (!_states.TryGetValue(window.Handle, out var state)) _states[window.Handle] = state = new WindowState();
        var frozen = !BrowserWindows.Answers(window.Handle);
        if (frozen != state.Frozen) { state.Frozen = frozen; state.Unread = TimeSpan.Zero; }
        if (frozen)
        {
            CountUnread(state, true);
            return;
        }
        var address = browsers.Address(window.Handle);
        // If the address can't be read (e.g. full-screen video) but the page is the same, it's still the same site.
        var page = address is null && window.Title == state.Title ? state.Page : SiteNames.PageFromAddress(address);
        if (HostOf(page) != HostOf(state.Page)) { state.Tries = 0; state.ListTries = 0; state.Blocked = false; state.OpenTitle = null; }
        if (address is null && (now - state.ReadCheckedAt >= ReadCheckInterval || now < state.ReadCheckedAt))
        {
            state.ReadCheckedAt = now;
            state.CanRead = browsers.ShowsNoAddress(window.Handle) || browsers.CanRead(window);
        }
        CountUnread(state, address is null && !state.CanRead);
        if (address is not null || page is null) state.Search = SearchWords.FromAddress(address);
        state.Page = page;
        state.Title = window.Title;
    }

    private static string? HostOf(string? page) => page is null ? null : SiteNames.HostOf(page);

    /// <param name="openTitle">The title the page had while it was allowed. If it hasn't changed, it takes the browser's own word for it.</param>
    private static bool IsBlockedPage(BrowserWindows browsers, BrowserWindows.Window window, string host, string? openTitle = null)
    {
        var tab = browsers.Tabs(window.Handle).FirstOrDefault(t => t.Selected);
        var title = BrowserWindows.Title(window.Handle);
        if (!(tab is not null && PageTitles.IsBlockedPage(tab.Name, host)) && !PageTitles.IsBlockedWindow(title, host)) return false;
        return openTitle is null || title != openTitle || (tab is not null && PageTitles.SaysFailed(tab.Name));
    }

    private static bool FailedToLoad(BrowserWindows browsers, BrowserWindows.Window window, string host) =>
        browsers.Tabs(window.Handle).FirstOrDefault(t => t.Selected) is { } tab && PageTitles.SaysFailed(tab.Name) && PageTitles.IsBlockedPage(tab.Name, host);

    private void Act(BrowserWindows browsers, BrowserWindows.Window window, WindowState state, SiteVerdict verdict, DateTime now)
    {
        var due = now - state.TriedAt >= BetweenTries;
        if (verdict.CloseNow)
        {
            if (!state.Blocked) { state.Blocked = true; state.Reloaded = false; state.Tries = 0; }
            if (!due) return;
            // A page can call itself anything, so its title only counts after a reload.
            if (state.Reloaded && IsBlockedPage(browsers, window, SiteNames.HostOf(verdict.Page), state.OpenTitle)) { state.Tries = 0; return; }
            state.TriedAt = now;
            Say($"closing {verdict.Page}, try {state.Tries + 1}: \"{window.Title}\"");
            // Reload first; the browser can take several seconds to pick up a rule change. A page can also object
            // ("Leave site?"), so then close the tab, then the window, then the browser.
            // If another tab is brought up before the browser blocks this one, its title is how it's found again.
            Remember(browsers, window, state, now);
            // Reloading does nothing to a page that isn't from the web.
            if (state.Tries == 0 && SiteNames.IsOnThisPc(verdict.Page)) state.Tries = 5;
            switch (++state.Tries)
            {
                case <= 5: browsers.Reload(window.Handle); state.Reloaded = true; break;
                case <= 9:
                    // The window can have allowed pages in its other tabs, with work in them, so it's only closed after
                    // several tries at this one.
                    var closed = browsers.CloseTab(window.Handle);
                    Say($"closed the tab: {closed}");
                    if (!closed && state.Tries > 6 && BrowserWindows.Title(window.Handle) == window.Title) BrowserWindows.AskToCloseTab(window.Handle);
                    break;
                case <= 11:
                    Say("closing the whole window");
                    BrowserWindows.CloseWindow(window.Handle);
                    break;
                default: Kill(window.ProcessId); break;
            }
            return;
        }
        if (!verdict.Allowed)
        {
            // In its countdown. The page is still open, and its title may only have come, or changed, just now.
            Remember(browsers, window, state, now);
            return;
        }

        if (state.Blocked && IsBlockedPage(browsers, window, SiteNames.HostOf(verdict.Page)))
        {
            // A parent has just allowed it: load the page instead of leaving the "blocked" one there.
            if (!due) return;
            state.TriedAt = now;
            browsers.Reload(window.Handle);
            if (++state.Tries >= 10) state.Blocked = false;
            return;
        }
        state.Blocked = false;
        state.Tries = 0;
        if (verdict.JustListed && state.ListTries < 6 && FailedToLoad(browsers, window, SiteNames.HostOf(verdict.Page)))
        {
            // The browser is only told about a site in a ready-made group once it has been opened, so it's blocked at first.
            if (!due) return;
            state.TriedAt = now;
            state.ListTries++;
            browsers.Reload(window.Handle);
            return;
        }
        state.OpenTitle = window.Title;
        Remember(browsers, window, state, now);
    }

    private void Remember(BrowserWindows browsers, BrowserWindows.Window window, WindowState state, DateTime now)
    {
        var current = state.Page + "|" + window.Title;
        if (state.RememberedAs == current) return;
        if (browsers.Tabs(window.Handle).FirstOrDefault(t => t.Selected)?.Name is not { } name || PageTitles.SaysFailed(name) || PageTitles.SiteMark(name) is not { } mark) return;
        state.RememberedAs = current;
        _marks[mark] = (state.Page!, now);
        Say($"remembered {state.Page} as \"{mark}\"");
        if (_marks.Count > MaxRemembered) _marks.Remove(_marks.MinBy(m => m.Value.At).Key);
    }

    /// <summary>
    /// A video can play on in a tab that isn't showing, or in a pop-out. Only the showing tab's address can be read, so
    /// bring likely tabs up for a moment, reload the ones that aren't allowed, and go back.
    /// </summary>
    private void CheckBackgroundTabs(BrowserWindows browsers, BrowserWindows.Window window, List<string> marks,
        List<string> showing, DateTime now)
    {
        foreach (var old in _tabsTried.Where(t => now - t.Value.Next > TabRetryAfter).Select(t => t.Key).ToList()) _tabsTried.Remove(old);
        var tabs = browsers.Tabs(window.Handle);
        var current = tabs.FirstOrDefault(t => t.Selected);
        if (current is null) return;
        var moved = false;
        foreach (var tab in tabs.Where(t => !t.Selected && marks.Any(m => PageTitles.HasMark(t.Name, m))))
        {
            var key = $"{window.Handle}|{tab.Name}";
            var tries = _tabsTried.TryGetValue(key, out var tried) ? tried.Tries + 1 : 1;
            if (tried.Next > now) continue;
            // A blocked tab says its page failed, so one that doesn't wasn't read or reloaded properly. Showing a tab again
            // and again would be a nuisance, so that's soon at first and then now and again.
            _tabsTried[key] = (now + (tries <= SoonTabTries && !PageTitles.SaysFailed(tab.Name) ? TabRetrySoon : TabRetryAfter), tries);
            if (!browsers.Select(tab)) { Say($"couldn't show the tab \"{tab.Name}\""); continue; }
            moved = true;
            Thread.Sleep(400);
            var page = SiteNames.PageFromAddress(browsers.Address(window.Handle));
            if (browsers.IsBehind(tab))
            {
                // Another tab is showing by now, so the address isn't this one's.
                _tabsTried[key] = (now + TabRetrySoon, tries - 1);
                Say($"another tab came up before \"{tab.Name}\" was looked at");
                moved = !browsers.IsBehind(current); // Unless this tab is only slow to show, stay on the one just picked.
                break;
            }
            Say($"looked at the tab \"{tab.Name}\": {page ?? "no address"}");
            if (page is null) continue;
            // The tab may be on a different page from the one remembered, with a rule of its own.
            var verdict = Ask(showing, new List<string> { page }).Verdicts?.FirstOrDefault(v => v.Page == page);
            if (verdict is { Allowed: true }) _tabsTried[key] = (now + TabRetryAfter, tries);
            else if (verdict is { CloseNow: false }) _tabsTried[key] = (now + TabRetrySoon, tries - 1); // In its countdown, so not a try.
            if (verdict is not { CloseNow: true }) continue;
            if (SiteNames.IsOnThisPc(page)) browsers.CloseTab(window.Handle); // Reloading does nothing to these.
            else browsers.Reload(window.Handle);
            Thread.Sleep(600);
            Say($"reloaded or closed {page}: \"{BrowserWindows.Title(window.Handle)}\"");
        }
        // Go back, unless a tab has been opened in the meantime: that one is what the child wants to see.
        if (moved && browsers.Tabs(window.Handle).Count <= tabs.Count) browsers.Select(current);
    }

    /// <summary>For a debugger or a test to listen to. Windows passes it on and keeps nothing.</summary>
    private static void Say(string what) => Trace.WriteLine("FocusCollie websites: " + what);

    private static void Kill(int processId)
    {
        try
        {
            using var p = Process.GetProcessById(processId);
            p.Kill();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Already closed.
        }
    }

    public void Dispose()
    {
        _alive.Dispose();
        _stop.Cancel();
    }
}
