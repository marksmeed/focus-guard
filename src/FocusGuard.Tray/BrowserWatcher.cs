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
    private static readonly TimeSpan TabRetryAfter = TimeSpan.FromMinutes(2);
    private const int MaxRemembered = 100;

    private sealed class WindowState
    {
        public string? Host;
        public string Title = "";
        public bool Blocked;      // The page showing was not allowed when last checked.
        public bool Reloaded;     // It has been reloaded since then, so what shows now is the browser's own answer.
        public int Tries;
        public DateTime TriedAt;
    }

    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<IntPtr, WindowState> _states = new();
    /// <summary>Sites seen open, with the part of their titles that gives them away when their tab isn't showing.</summary>
    private readonly Dictionary<string, (string Mark, DateTime At)> _marks = new();
    private readonly Dictionary<string, DateTime> _tabsTried = new();
    private DateTime _tabsCheckedAt;

    public BrowserWatcher()
    {
        var thread = new Thread(Run) { IsBackground = true, Name = "Browser watcher" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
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
        var windows = browsers.List();
        foreach (var gone in _states.Keys.Except(windows.Select(w => w.Handle)).ToList()) _states.Remove(gone);
        foreach (var window in windows) ReadHost(browsers, window);

        var showing = windows.Where(w => !w.Minimised).Select(w => _states[w.Handle].Host).OfType<string>().Distinct().ToList();
        var background = windows.Where(w => w.Minimised).Select(w => _states[w.Handle].Host).OfType<string>().Concat(_marks.Keys).Distinct().ToList();
        var response = PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.SitesOpen, Sites = showing, BackgroundSites = background }).GetAwaiter().GetResult();
        if (!response.Ok) return true;
        if (response.Verdicts is null) return false;

        var verdicts = response.Verdicts.ToDictionary(v => v.Host);
        foreach (var window in windows)
        {
            var state = _states[window.Handle];
            if (state.Host is { } host && verdicts.TryGetValue(host, out var verdict)) Act(browsers, window, state, verdict, now);
        }
        var closing = _marks.Where(m => verdicts.TryGetValue(m.Key, out var v) && v.CloseNow).ToList();
        if (closing.Count > 0 && now - _tabsCheckedAt >= TabCheckInterval)
        {
            _tabsCheckedAt = now;
            foreach (var window in windows) CheckBackgroundTabs(browsers, window, closing.Select(c => c.Value.Mark).ToList(), verdicts, now);
        }
        return true;
    }

    private void ReadHost(BrowserWindows browsers, BrowserWindows.Window window)
    {
        if (!_states.TryGetValue(window.Handle, out var state)) _states[window.Handle] = state = new WindowState();
        var address = browsers.Address(window.Handle);
        // If the address can't be read (e.g. full-screen video) but the page is the same, it's still the same site.
        var host = address is null && window.Title == state.Title ? state.Host : SiteNames.FromAddress(address);
        if (host != state.Host) { state.Tries = 0; state.Blocked = false; }
        state.Host = host;
        state.Title = window.Title;
    }

    private static bool IsBlockedPage(BrowserWindows browsers, BrowserWindows.Window window, string host) =>
        browsers.Tabs(window.Handle).FirstOrDefault(t => t.Selected) is { } tab
            && PageTitles.IsBlockedPage(tab.Name, host) || PageTitles.IsBlockedWindow(BrowserWindows.Title(window.Handle), host);

    private void Act(BrowserWindows browsers, BrowserWindows.Window window, WindowState state, SiteVerdict verdict, DateTime now)
    {
        var due = now - state.TriedAt >= BetweenTries;
        if (verdict.CloseNow)
        {
            if (!state.Blocked) { state.Blocked = true; state.Reloaded = false; state.Tries = 0; }
            if (!due) return;
            // A page can call itself anything, so its title only counts after a reload.
            if (state.Reloaded && IsBlockedPage(browsers, window, verdict.Host)) { state.Tries = 0; return; }
            state.TriedAt = now;
            // Reload first; the browser can take several seconds to pick up a rule change. A page can also object
            // ("Leave site?"), so then close the tab, then the window, then the browser.
            switch (++state.Tries)
            {
                case <= 5: browsers.Reload(window.Handle); state.Reloaded = true; break;
                case <= 7: if (!browsers.CloseTab(window.Handle)) BrowserWindows.CloseWindow(window.Handle); break;
                case <= 9: BrowserWindows.CloseWindow(window.Handle); break;
                default: Kill(window.ProcessId); break;
            }
            return;
        }
        if (!verdict.Allowed) return; // In its countdown.

        if (state.Blocked && IsBlockedPage(browsers, window, verdict.Host))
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
        Remember(browsers, window, verdict.Host, now);
    }

    private void Remember(BrowserWindows browsers, BrowserWindows.Window window, string host, DateTime now)
    {
        if (_marks.TryGetValue(host, out var known) && now - known.At < TimeSpan.FromSeconds(30)) return;
        if (browsers.Tabs(window.Handle).FirstOrDefault(t => t.Selected)?.Name is not { } name || PageTitles.SiteMark(name) is not { } mark) return;
        _marks[host] = (mark, now);
        if (_marks.Count > MaxRemembered) _marks.Remove(_marks.MinBy(m => m.Value.At).Key);
    }

    /// <summary>
    /// A video can play on in a tab that isn't showing, or in a pop-out. Only the showing tab's address can be read, so
    /// bring likely tabs up for a moment, reload the ones that aren't allowed, and go back.
    /// </summary>
    private void CheckBackgroundTabs(BrowserWindows browsers, BrowserWindows.Window window, List<string> marks,
        Dictionary<string, SiteVerdict> verdicts, DateTime now)
    {
        foreach (var old in _tabsTried.Where(t => now - t.Value > TabRetryAfter).Select(t => t.Key).ToList()) _tabsTried.Remove(old);
        var tabs = browsers.Tabs(window.Handle);
        var current = tabs.FirstOrDefault(t => t.Selected);
        if (current is null) return;
        var moved = false;
        foreach (var tab in tabs.Where(t => !t.Selected && marks.Any(m => PageTitles.HasMark(t.Name, m))))
        {
            if (!_tabsTried.TryAdd($"{window.Handle}|{tab.Name}", now) || !browsers.Select(tab)) continue;
            moved = true;
            Thread.Sleep(400);
            if (SiteNames.FromAddress(browsers.Address(window.Handle)) is not { } host) continue;
            if (!verdicts.TryGetValue(host, out var verdict) || !verdict.CloseNow) continue;
            browsers.Reload(window.Handle);
            Thread.Sleep(600);
        }
        if (moved) browsers.Select(current);
    }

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

    public void Dispose() => _stop.Cancel();
}
