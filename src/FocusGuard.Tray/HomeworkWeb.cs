using System.Runtime.InteropServices;
using System.Text.Json;
using FocusGuard.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

namespace FocusGuard.Tray;

/// <summary>
/// The web pages FocusGuard shows or reads for the homework list. They run in Microsoft's WebView2, open only the addresses
/// the provider and FocusGuard's own rules allow, and keep their sign-in in this Windows account.
/// </summary>
internal static class HomeworkWeb
{
    /// <summary>One folder for each website in use, named by its <see cref="HomeworkSource.Stamp"/>.</summary>
    private static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FocusGuard", "Homework");
    private static readonly Dictionary<string, CoreWebView2Environment> Environments = new();
    /// <summary>Pages opened when the child signed in, for the first look at the homework. A browser with no page left closes.</summary>
    private static readonly Dictionary<string, CoreWebView2Controller> Held = new();

    public const string GetWebView = "https://developer.microsoft.com/microsoft-edge/webview2/";

    private static string FolderFor(string stamp) =>
        stamp.Length == 32 && stamp.All(char.IsAsciiHexDigit) ? Path.Combine(Root, stamp) : throw new ArgumentException("Bad stamp.");

    /// <summary>Someone has started to sign in from this Windows account.</summary>
    public static bool HasSignIn(string stamp) => Directory.Exists(FolderFor(stamp));

    /// <summary>Deletes the sign-ins of websites that aren't in use. One still being closed goes at the next look.</summary>
    /// <param name="off">The list itself is off, so nothing stays.</param>
    public static void DeleteOthers(IEnumerable<string> inUse, bool off)
    {
        try
        {
            if (!Directory.Exists(Root)) return;
            var keep = inUse.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var folder in Directory.GetDirectories(Root).Where(f => !keep.Contains(Path.GetFileName(f))))
            {
                Environments.Remove(Path.GetFileName(folder));
                if (Held.Remove(Path.GetFileName(folder), out var held)) Close(held);
                try { Directory.Delete(folder, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            if (off) File.Delete(Path.Combine(Root, DayWindow.ChildFileName));
            if (!Directory.EnumerateFileSystemEntries(Root).Any()) Directory.Delete(Root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>WebView2 is on this PC. It comes with Windows 11 and most Windows 10 PCs.</summary>
    public static bool Installed()
    {
        try { return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString()); }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or COMException or DllNotFoundException) { return false; }
    }

    /// <summary>
    /// Windows settings can hand every WebView2 extra switches or another browser, which could open what this window is
    /// closed to. It isn't used on a PC where someone set those.
    /// </summary>
    internal static bool ChangedFromOutside()
    {
        foreach (System.Collections.DictionaryEntry variable in Environment.GetEnvironmentVariables())
            if (variable.Key is string name && name.StartsWith("WEBVIEW2_", StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            foreach (var setting in new[] { "AdditionalBrowserArguments", "BrowserExecutableFolder", "UserDataFolder", "ReleaseChannelPreference", "ChannelSearchKind" })
                try
                {
                    using var key = hive.OpenSubKey($@"SOFTWARE\Policies\Microsoft\Edge\WebView2\{setting}");
                    if (key?.GetValueNames().Any(n => n is "*" || n.StartsWith("FocusGuard", StringComparison.OrdinalIgnoreCase)) == true) return true;
                }
                catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException) { return true; }
        return false;
    }

    public static async Task<CoreWebView2Environment> EnvironmentAsync(string stamp)
    {
        if (ChangedFromOutside()) throw new HomeworkRefused("WebView2’s settings on this PC were changed, so FocusGuard can’t open this page safely.");
        if (Environments.TryGetValue(stamp, out var known)) return known;
        // Windows' own account isn't used to sign in: only what the child types on the page. When it crashes, what was in
        // its memory isn't sent to Microsoft: that could be the child's homework.
        var options = new CoreWebView2EnvironmentOptions { AllowSingleSignOnUsingOSPrimaryAccount = false, AreBrowserExtensionsEnabled = false, ExclusiveUserDataFolderAccess = true, IsCustomCrashReportingEnabled = true };
        return Environments[stamp] = await CoreWebView2Environment.CreateAsync(null, FolderFor(stamp), options);
    }

    /// <summary>
    /// The child has signed in: keeps that, and holds the browser open until the homework has been read. Closing it is how
    /// some websites know that someone has gone.
    /// </summary>
    public static async Task HoldAsync(CoreWebView2 web, HomeworkSourceInfo source)
    {
        await KeepAsync(web, source.Provider);
        var page = await (await EnvironmentAsync(source.Stamp)).CreateCoreWebView2ControllerAsync(HiddenWindow);
        if (Held.Remove(source.Stamp, out var before)) Close(before);
        Held[source.Stamp] = page;
    }

    /// <summary>
    /// Keeps the website's own sign-in when the browser closes, as the child was told it would. It stays in the sign-in's
    /// folder. What Microsoft keeps is left as the child chose on its page.
    /// </summary>
    private static async Task KeepAsync(CoreWebView2 web, HomeworkProvider provider)
    {
        try
        {
            foreach (var cookie in await web.CookieManager.GetCookiesAsync(null))
            {
                if (!cookie.IsSession || !provider.OwnsCookie(cookie.Domain)) continue;
                cookie.Expires = DateTime.Now.AddDays(30);
                web.CookieManager.AddOrUpdateCookie(cookie);
            }
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or InvalidOperationException) { } // They sign in again.
    }

    private static void Close(CoreWebView2Controller page)
    {
        try { page.Close(); }
        catch (Exception) { } // It had already gone.
    }

    /// <summary>Closes everything but the provider's own pages and its sign-in.</summary>
    /// <param name="refused">Told the address of a page that wasn't opened.</param>
    public static void Restrict(CoreWebView2 web, HomeworkProvider provider, Action<string>? refused = null)
    {
        var settings = web.Settings;
        settings.AreDevToolsEnabled = settings.AreDefaultContextMenusEnabled = settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsPasswordAutosaveEnabled = settings.IsGeneralAutofillEnabled = false;
        settings.AreHostObjectsAllowed = settings.IsWebMessageEnabled = settings.IsStatusBarEnabled = false;
        web.NavigationStarting += (_, e) =>
        {
            if (provider.MayOpen(e.Uri)) return;
            e.Cancel = true;
            refused?.Invoke(e.Uri);
        };
        // Parts of a page, too. An empty part has no address of its own yet.
        web.FrameNavigationStarting += (_, e) => e.Cancel = !provider.MayOpen(e.Uri) && e.Uri is not ("about:blank" or "about:srcdoc");
        web.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (provider.MayOpen(e.Uri)) web.Navigate(e.Uri);
            else refused?.Invoke(e.Uri);
        };
        web.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
        web.PermissionRequested += (_, e) => { e.State = CoreWebView2PermissionState.Deny; e.Handled = true; };
        // An older WebView2 doesn't have all of these, nor what they turn off.
        // Microsoft isn't asked about each address, as only a few known ones open.
        IfItCan(() => settings.IsReputationCheckingRequired = false);
        IfItCan(() => web.LaunchingExternalUriScheme += (_, e) => e.Cancel = true);
        IfItCan(() => web.SaveAsUIShowing += (_, e) => e.Cancel = true);
        IfItCan(() => web.BasicAuthenticationRequested += (_, e) => e.Cancel = true);
    }

    internal static void IfItCan(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is NotImplementedException or InvalidCastException) { }
    }

    private sealed record PageRead
    {
        public string State { get; init; } = "";
        public List<HomeworkPageRow> Rows { get; init; } = new();
    }

    // Goes on to Microsoft from the website's sign-in page. Only a button of a form with nothing to type or tick in it.
    private const string SignInAgain = """
        (function (s) {
          try {
            const button = document.querySelector(s);
            if (!button || button.tagName !== 'BUTTON' || button.type !== 'submit' || !button.form) return false;
            if ([...button.form.elements].some(e => e.tagName !== 'BUTTON' && e.type !== 'hidden')) return false;
            button.click();
            return true;
          } catch { return false; }
        })
        """;

    // Everything from the provider's definition goes in as text for querySelector, never as code. The only thing it ever
    // clicks is an element the page itself marks as a tab, so it can't tick, send or change anything.
    private const string Script = """
        (function (r, choose) {
          const all = (n, s) => [...n.querySelectorAll(s)], one = (n, s) => s ? n.querySelector(s) : null;
          const text = n => n ? (n.textContent || '').slice(0, 500) : '';
          try {
            if (r.tab && choose) {
              const tab = one(document, r.tab);
              if (!tab) return { state: 'wait' };
              if (tab.getAttribute('role') !== 'tab') return { state: 'changed' };
              tab.click();
              return { state: 'chosen' };
            }
            if (!one(document, r.ready)) return { state: 'wait' };
            const rows = [];
            for (const row of all(document, r.rows)) {
              const key = one(row, r.key), title = one(row, r.title);
              if (!key && !title) {
                if (row.children.length > 1) return { state: 'changed' };
                continue; // The line that says there is nothing here.
              }
              rows.push({ key: key ? key.getAttribute(r.keyAttribute) || '' : '', subject: text(one(row, r.subject)), title: text(title), due: text(one(row, r.due)), done: !!one(row, r.done) });
            }
            return { state: 'read', rows };
          } catch { return { state: 'changed' }; }
        })
        """;

    private sealed record LessonsRead
    {
        public string State { get; init; } = "";
        public LessonsPage Week { get; init; } = new();
    }

    // The same for the child's lessons. Here it also presses a button, but only one that the page itself calls "Next week".
    private const string LessonsScript = """
        (function (r, press) {
          const all = (n, s) => [...n.querySelectorAll(s)], one = (n, s) => n.querySelector(s);
          const text = n => n ? (n.textContent || '').slice(0, 200) : '';
          try {
            if (press) {
              const what = one(document, press === 'tab' ? r.tab : r.next);
              if (!what) return { state: 'wait' };
              if (press === 'tab') { if (what.getAttribute('role') !== 'tab') return { state: 'changed' }; }
              else {
                const name = (what.getAttribute('aria-label') || what.title || '').trim().toLowerCase();
                if (what.tagName !== 'BUTTON' || what.type !== 'button' || name !== 'next week') return { state: 'changed' };
                if (what.disabled || what.getAttribute('aria-disabled') === 'true') return { state: 'last' };
              }
              what.click();
              return { state: 'pressed' };
            }
            const days = all(document, r.days);
            if (!one(document, r.week) || !days.length) return { state: 'wait' };
            return { state: 'read', week: { week: text(one(document, r.week)), days: days.map(d => ({ day: text(one(d, r.day)), closed: !!one(d, r.closed),
              lessons: all(d, r.lessons).map(l => ({ from: text(one(l, r.from)), to: text(one(l, r.to)), subject: text(one(l, r.subject)), room: text(one(l, r.room)) })) })) } };
          } catch { return { state: 'changed' }; }
        })
        """;

    /// <summary>
    /// The lessons from this week up to the end of next week, further when school is closed until then, or as far as the website goes. Null when not even this
    /// week could be read.
    /// </summary>
    private static async Task<List<SchoolDay>?> LessonsAsync(CoreWebView2 web, HomeworkProvider provider, CancellationToken stop)
    {
        var reading = provider.Reading!.Lessons!;
        var definition = JsonSerializer.Serialize(reading);
        var today = DateOnly.FromDateTime(DateTime.Now);
        var found = new List<SchoolDay>();
        var (press, before, last) = ("tab", "", "");
        for (var (second, weeks, missing) = (0, 0, 0); second < 40; second++)
        {
            await Task.Delay(1000, stop);
            if (!provider.IsSignedIn(web.Source)) break;
            var answer = await web.ExecuteScriptAsync($"{LessonsScript}({definition}, '{press}')");
            var page = Ipc.Deserialize<LessonsRead>(answer);
            // There may be no week after the last one of the school year.
            if (page?.State is "changed" or "last" || (press == "next" && page?.State == "wait" && ++missing >= 5)) break;
            if (page?.State == "pressed") press = "";
            // The week from before is still there until the next one has come.
            if (page?.State != "read" || page.Week.Week == last) continue;
            if (answer != before) { before = answer; continue; }
            if (SchoolLessons.FromPage(reading, page.Week) is not { } days) break;
            found.AddRange(days);
            if (SchoolLessons.HasEnough(found, today) || ++weeks == SchoolLessons.MostWeeks) return found;
            (press, last) = ("next", page.Week.Week);
        }
        return found.Count > 0 ? found : null;
    }

    private static readonly IntPtr HiddenWindow = new(-3); // HWND_MESSAGE: a window that never shows.

    /// <summary>Reads the homework from a website the child has signed in to. Nothing is shown.</summary>
    /// <param name="beforeLessons">Told what the homework is before the child's lessons are read. Null to leave those out.</param>
    /// <param name="hasSignedIn">The child got in last time, so when the website has ended that, Microsoft may still remember them.</param>
    public static async Task<HomeworkFound> ReadAsync(HomeworkSourceInfo source, bool hasSignedIn, Func<HomeworkFound, Task>? beforeLessons, CancellationToken stop)
    {
        var provider = source.Provider;
        var found = new HomeworkFound { Source = provider.Id, Stamp = source.Stamp };
        CoreWebView2Controller? controller = null;
        HomeworkFound Failed(HomeworkProblem problem) =>
            found with { Problem = problem, StoppedAt = Uri.TryCreate(controller?.CoreWebView2?.Source, UriKind.Absolute, out var at) ? at.IdnHost : null };
        try
        {
            controller = Held.Remove(source.Stamp, out var held) ? held : await (await EnvironmentAsync(source.Stamp)).CreateCoreWebView2ControllerAsync(HiddenWindow);
            var web = controller.CoreWebView2;
            web.IsMuted = true;
            Restrict(web, provider);
            var loaded = false;
            var failed = false;
            web.NavigationStarting += (_, e) => { if (!e.Cancel) loaded = false; };
            // A page that was refused, or overtaken by the next one, isn't a failure.
            web.NavigationCompleted += (_, e) => (loaded, failed) = (e.IsSuccess, !e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled);
            web.Navigate(provider.Start);

            // Signed out, the website moves on to its sign-in page and stays there. It may also come straight back by itself.
            var (elsewhere, again) = (0, hasSignedIn ? provider.SignInAgain : null);
            for (var second = 0; second < 60 && !(loaded && provider.IsSignedIn(web.Source)); second++)
            {
                await Task.Delay(1000, stop);
                if (failed) return Failed(HomeworkProblem.NotRead);
                elsewhere = loaded && !provider.IsSignedIn(web.Source) ? elsewhere + 1 : 0;
                if (elsewhere >= 2 && again is not null && provider.AsksToSignIn(web.Source))
                {
                    if (await web.ExecuteScriptAsync($"{SignInAgain}({JsonSerializer.Serialize(again)})") == "true") elsewhere = 0;
                    again = null; // Once is enough: after that, it is up to the child.
                }
                if (elsewhere >= 8) return Failed(HomeworkProblem.SignIn);
            }

            var (choose, before) = (true, "");
            var definition = JsonSerializer.Serialize(provider.Reading);
            for (var second = 0; second < 40; second++)
            {
                await Task.Delay(1000, stop);
                if (!provider.IsSignedIn(web.Source)) return Failed(HomeworkProblem.SignIn);
                var answer = await web.ExecuteScriptAsync($"{Script}({definition}, {(choose && provider.Reading!.Tab is not null ? "true" : "false")})");
                var page = Ipc.Deserialize<PageRead>(answer);
                if (page?.State == "changed") break;
                if (page?.State == "chosen") choose = false;
                if (page?.State != "read") continue;
                // The same twice running, so the page has finished filling it in.
                if (answer != before) { before = answer; continue; }
                await KeepAsync(web, provider);
                if (ChildHomework.FromPage(provider, page.Rows, DateOnly.FromDateTime(DateTime.Now)) is not { } tasks) return Failed(HomeworkProblem.NotRead);
                found = found with { Tasks = tasks };
                if (beforeLessons is null || provider.Reading!.Lessons is null) return found;
                await beforeLessons(found);
                // The homework is there, whatever happens to the lessons.
                try { return found with { Lessons = await LessonsAsync(web, provider, stop) }; }
                catch (Exception ex) when (ex is not OperationCanceledException) { return found; }
            }
            return Failed(HomeworkProblem.NotRead);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Environments.Remove(source.Stamp); // Its browser may have closed: start afresh next time.
            return found with { Problem = HomeworkProblem.NotRead };
        }
        finally
        {
            if (controller is not null) Close(controller);
        }
    }
}

/// <summary>FocusGuard won't open the page on this PC, with the reason in words for the person.</summary>
internal sealed class HomeworkRefused : InvalidOperationException
{
    public HomeworkRefused(string message) : base(message) { }
}

/// <summary>Reads the homework websites now and then, and tells the service what it found.</summary>
internal sealed class HomeworkReader : IDisposable
{
    private static readonly TimeSpan Often = TimeSpan.FromMinutes(60), AfterTrouble = TimeSpan.FromMinutes(15), WhenLookedAt = TimeSpan.FromMinutes(10);
    private readonly Dictionary<string, (DateTime At, HomeworkProblem? Problem)> _tried = new();
    private readonly Dictionary<string, HomeworkStep> _steps = new();
    private readonly CancellationTokenSource _stop = new();
    private string? _reading;
    private CancellationTokenSource? _current;

    /// <summary>The list as the service has it now. Null when a parent has it off: then nothing is read, and the sign-ins go.</summary>
    /// <param name="looking">The child's page is open, so it should be fresh.</param>
    /// <param name="signingIn">The website the child is signing in to now, which can wait until they have.</param>
    public void Update(HomeworkCard? card, bool looking, string? signingIn)
    {
        var sources = card?.Read.Where(s => !s.ParentNeeded).ToList() ?? new();
        if (_reading is not null && sources.All(s => s.Stamp != _reading)) _current?.Cancel();
        HomeworkWeb.DeleteOthers(card?.Read.Select(s => s.Stamp) ?? Array.Empty<string>(), off: card is null);
        foreach (var gone in _steps.Keys.Where(k => sources.All(s => s.Stamp != k)).ToList()) _steps.Remove(gone);
        if (_reading is not null) return;
        // Without a sign-in from this Windows account there is nothing to read, and it says nothing about anyone else's.
        if (sources.FirstOrDefault(s => s.Stamp != signingIn && HomeworkWeb.HasSignIn(s.Stamp) && IsTime(s, looking)) is { } next) _ = ReadAsync(next);
    }

    private bool IsTime(HomeworkSourceInfo source, bool looking)
    {
        if (!_tried.TryGetValue(source.Stamp, out var last)) return true;
        // Signed out, only the child can change that, and then it is read at once.
        var gap = last.Problem switch { HomeworkProblem.SignIn => Often, HomeworkProblem.NotRead => AfterTrouble, _ => looking ? WhenLookedAt : Often };
        return DateTime.UtcNow - last.At >= gap;
    }

    /// <summary>What to tell the child about a website they just did something about.</summary>
    public HomeworkStep Step(string stamp) => _steps.GetValueOrDefault(stamp);

    /// <summary>The child just signed in, or pressed Try again.</summary>
    public void Again(string stamp, bool signedIn)
    {
        _steps[stamp] = signedIn ? HomeworkStep.SignedIn : HomeworkStep.Checking;
        _tried.Remove(stamp);
        if (_reading == stamp) _current?.Cancel(); // It started before they did.
    }

    /// <summary>A website was tried, whether or not anything changed. With how things stand now, if the service said.</summary>
    public event Action<StatusInfo?>? Finished;

    private async Task ReadAsync(HomeworkSourceInfo source)
    {
        _reading = source.Stamp;
        _tried[source.Stamp] = (DateTime.UtcNow, HomeworkProblem.NotRead); // Until it has worked.
        using var current = _current = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        StatusInfo? status = null;
        try
        {
            var signedIn = Step(source.Stamp) == HomeworkStep.SignedIn;
            // Once Microsoft has forgotten them too, it isn't asked again until they have signed in.
            var remembered = signedIn || (source.CheckedAt is not null && source.Problem != HomeworkProblem.SignIn);
            // Lessons change less often than homework, so they aren't read each time the child's page is open.
            var lessons = signedIn || source.LessonsAt is not { } at || DateTimeOffset.Now - at >= Often || at.LocalDateTime.Date != DateTime.Today;
            // They can take a while, so the homework is shown first.
            async Task Homework(HomeworkFound homework)
            {
                current.Token.ThrowIfCancellationRequested();
                if ((await PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.HomeworkFound, HomeworkFound = homework })).Ok) _steps.Remove(source.Stamp);
            }
            var found = await HomeworkWeb.ReadAsync(source, remembered, lessons ? Homework : null, current.Token);
            current.Token.ThrowIfCancellationRequested(); // They signed in, or it was turned off, just as it ended.
            _tried[source.Stamp] = (DateTime.UtcNow, found.Problem);
            var response = await PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.HomeworkFound, HomeworkFound = found });
            if (response.Ok) status = response.Status;
            if (current.IsCancellationRequested) return;
            if (found.Problem != HomeworkProblem.SignIn) _steps.Remove(source.Stamp);
            else if (Step(source.Stamp) is not HomeworkStep.None) _steps[source.Stamp] = signedIn || Step(source.Stamp) == HomeworkStep.AskedAgain ? HomeworkStep.AskedAgain : HomeworkStep.None;
        }
        catch (OperationCanceledException) { }
        finally
        {
            _reading = null;
            _current = null;
            if (!_stop.IsCancellationRequested) Finished?.Invoke(status);
        }
    }

    public void Dispose() => _stop.Cancel();
}

/// <summary>Where the child signs in to a homework website, on that website's own page. It has no address bar and opens nothing else.</summary>
internal sealed class HomeworkSignIn : ChromeForm
{
    private readonly HomeworkSourceInfo _source;
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill, AllowExternalDrop = false };
    private readonly Label _address = new() { Dock = DockStyle.Top, Height = 26, Font = Theme.Hint, ForeColor = Theme.TextSecondary, BackColor = Theme.NavBg, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(14, 0, 14, 0), UseMnemonic = false };
    private readonly Label _note = new() { Dock = DockStyle.Bottom, Height = 58, Font = Theme.Hint, ForeColor = Theme.TextSecondary, BackColor = Theme.WindowBg, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(14, 4, 14, 4), UseMnemonic = false };

    public string Stamp => _source.Stamp;
    /// <summary>The website let the child in.</summary>
    public bool SignedIn { get; private set; }

    /// <param name="child">Whose sign-in it is, when more than one child uses this account.</param>
    public HomeworkSignIn(HomeworkSourceInfo source, string? child)
    {
        _source = source;
        Text = $"Sign in to {source.Provider.Name}{(child is null ? "" : $" for {child}")}";
        Icon = SystemIcons.Shield;
        Font = Theme.Body;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        _note.Text = $"This is {source.Provider.Name}’s own page. FocusGuard doesn’t read or keep your password. If it asks, choose to stay signed in.";
        Controls.Add(_web);
        Controls.Add(_note);
        Controls.Add(_address);
        Controls.Add(new TitleBar(this, Text, Theme.Accent));
        ClientSize = new Size(520, 700);
        Load += async (_, _) => await OpenAsync();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var area = Screen.FromControl(this).WorkingArea;
        if (Height <= area.Height) return;
        Height = area.Height;
        Top = area.Top;
    }

    private async Task OpenAsync()
    {
        try
        {
            await _web.EnsureCoreWebView2Async(await HomeworkWeb.EnvironmentAsync(_source.Stamp));
            if (IsDisposed) return;
            HomeworkWeb.Restrict(_web.CoreWebView2, _source.Provider, Refused);
            _web.CoreWebView2.SourceChanged += (_, _) => _address.Text = Uri.TryCreate(_web.CoreWebView2.Source, UriKind.Absolute, out var at) ? at.Host : "";
            _web.CoreWebView2.NavigationCompleted += async (_, e) =>
            {
                if (SignedIn || !e.IsSuccess || !_source.Provider.IsSignedIn(_web.CoreWebView2.Source)) return;
                SignedIn = true;
                _note.Text = "You’re signed in. This window closes by itself.";
                try { await HomeworkWeb.HoldAsync(_web.CoreWebView2, _source).WaitAsync(TimeSpan.FromSeconds(15)); }
                catch (Exception) { } // The homework is read all the same, in a new browser.
                if (!IsDisposed) BeginInvoke(Close);
            };
            _web.CoreWebView2.Navigate(_source.Provider.Start);
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or DllNotFoundException)
        {
            if (!IsDisposed) Say("This PC needs Microsoft Edge WebView2 first. A parent can get it under Homework in the Parent panel.");
        }
        catch (Exception ex) // Nothing else would catch it here, and it would close the tray.
        {
            if (!IsDisposed) Say(ex is HomeworkRefused ? ex.Message : "This page can’t be opened right now. Close this window and try again.");
        }
    }

    private void Say(string text)
    {
        _note.Text = text;
        _note.ForeColor = Theme.Warn;
        _note.BackColor = Theme.WarnBg;
    }

    private void Refused(string address) =>
        Say(Uri.TryCreate(address, UriKind.Absolute, out var uri) && SiteNames.IsUnder(uri.Host, "google.com")
            ? "Google doesn’t allow signing in from inside other apps. If your school also uses Microsoft, choose that instead."
            : "That page isn’t part of signing in, so it stays closed here.");
}
