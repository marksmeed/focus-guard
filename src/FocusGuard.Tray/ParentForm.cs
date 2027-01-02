using System.Drawing.Drawing2D;
using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>
/// The Parent panel (design spec v1): a side menu with Now, Apps, Requests, Settings and other pages.
/// Every change is checked against the PIN by the service.
/// </summary>
internal sealed class ParentForm : ChromeForm
{
    private static readonly (string Label, int Minutes)[] Durations = { ("15m", 15), ("30m", 30), ("45m", 45), ("1h", 60), ("1h 30m", 90), ("2h", 120), ("3h", 180), ("All day", AllDay) };

    /// <summary>The "All day" choice: until midnight tonight.</summary>
    private const int AllDay = -1;

    private string _pin;
    private StatusInfo? _last;

    // Shell
    private readonly Panel _content = new() { Dock = DockStyle.Fill, BackColor = Theme.WindowBg, Padding = PxPad(24, 0, 24, 8) };
    private readonly DonateBar _donateBar = new() { Visible = false };
    private readonly Panel _contentHost = new() { Dock = DockStyle.Fill, BackColor = Theme.WindowBg };
    private readonly Label _toast = new() { UseMnemonic = false, Dock = DockStyle.Bottom, Height = Px(26), TextAlign = ContentAlignment.MiddleLeft, Font = Theme.Body, BackColor = Theme.WindowBg };
    private readonly System.Windows.Forms.Timer _toastTimer = new() { Interval = 6000 };
    private readonly List<NavItem> _nav = new();
    private Panel? _navPanel;

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_navPanel is null) return;
        using var teal = new SolidBrush(Theme.Accent);
        e.Graphics.FillRectangle(teal, 0, 0, _navPanel.Right, ClientSize.Height);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Invalidate(false);
    }
    private readonly Dictionary<string, Control> _pages = new();
    // While blocking is off, the pages with rules say so in the warning colour, with a button that turns it on.
    private readonly Panel _notInForce = new() { Dock = DockStyle.Top, Height = Px(46), BackColor = Theme.WindowBg, Visible = false, Padding = PxPad(0, 0, 0, 8) };
    private readonly Label _notInForceText = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Font = Theme.Body, ForeColor = Theme.Warn, BackColor = Theme.WarnBg, Padding = PxPad(12, 0, 8, 0) };
    private readonly FlatButton _notInForceFix = new("Turn blocking on", FlatButton.Kind.Primary) { Dock = DockStyle.Right };
    private Func<Task>? _notInForceAction;
    private string _page = "now";
    private readonly Label _navVersion = Theme.Label("", Theme.Hint, Theme.TextSecondary);

    // Now
    private readonly GlyphBadge _statusBadge = new(48);
    private readonly Label _statusTitle = Theme.Label("", Theme.DialogTitle);
    private readonly Label _modeLabel = Theme.Label("Mode right now", Theme.Hint, Theme.TextSecondary);
    /// <summary>"Next: Games times at 16:00", when the times change later today.</summary>
    private readonly Label _nextChip = new() { AutoSize = true, Font = Theme.Hint, ForeColor = Theme.Text, BackColor = Theme.WindowBg, Padding = PxPad(8, 4, 8, 4), Margin = PxPad(0, 6, 12, 0) };
    private readonly Label _statusSub = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private readonly Label _todayClosed = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private readonly Label _todayAsked = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private readonly Label _todayGames = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private readonly LinkLabel _todayLink = new();
    private TableLayoutPanel? _todayGrid;

    /// <summary>Leaves out the games time, then the requests count, when the Today strip is too narrow for one line.</summary>
    private void FitToday()
    {
        if (_todayGrid is null) return;
        _todayGames.Visible = _todayGames.Text.Length > 0;
        _todayAsked.Visible = _todayClosed.Visible = true;
        int Needed() => _todayGrid.Controls.Cast<Control>().Where(c => c.Visible)
            .Sum(c => c.GetPreferredSize(Size.Empty).Width + c.Margin.Horizontal) + _todayGrid.Padding.Horizontal + Px(8);
        if (Needed() > _todayGrid.ClientSize.Width) _todayGames.Visible = false;
        if (Needed() > _todayGrid.ClientSize.Width) _todayAsked.Visible = false;
        if (Needed() > _todayGrid.ClientSize.Width) _todayClosed.Visible = false;
    }
    private readonly ToggleSwitch _toggle = new();
    private readonly FlatButton _endNow = new("End now", FlatButton.Kind.Secondary);
    private readonly FlatButton _endLearning = new("End learning", FlatButton.Kind.Secondary) { Visible = false };
    // With _endLearning, when everything was checked before the days of learning were over.
    private readonly FlatButton _startNow = new("Start blocking", FlatButton.Kind.Secondary) { Visible = false };
    private readonly LinkLabel _keepLearning = AppsPage.PlainLink();
    private RowStyle? _statusRow;
    private bool _statusTall;
    private TableLayoutPanel? _statusGrid;
    private readonly Segmented _duration = new() { Width = Px(520) };
    private readonly Card _nowRequests = new();
    private readonly Card _gettingStarted = new() { Padding = PxPad(16, 8, 16, 6), Margin = PxPad(0, 0, 0, 12) };
    private readonly LinkLabel _gettingStartedHide = new() { Text = "Hide", AutoSize = true, Font = Theme.Hint, LinkColor = Theme.TextSecondary, ActiveLinkColor = Theme.Text, BackColor = Theme.CardBg, Anchor = AnchorStyles.Top | AnchorStyles.Right };
    private readonly FlowLayoutPanel _gettingStartedSteps = new() { Dock = DockStyle.Fill, BackColor = Theme.CardBg };
    private RowStyle? _gettingStartedRow;
    private PageRows? _nowPage;
    private bool _hasRequests;
    private readonly Panel _gettingStartedHeader = new() { Dock = DockStyle.Top, BackColor = Theme.CardBg };
    private string _gettingStartedKey = "";
    private readonly FlowLayoutPanel _nowRequestRows = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill, BackColor = Theme.CardBg };
    private readonly Label _nowRequestsTitle = Theme.Label("Requests", Theme.CardTitle);

    // Apps
    private readonly AppsPage _apps;
    private TableLayoutPanel _handlingPage = null!;
    private readonly NamesPage _names;
    private readonly WebsitesPage _websites;
    private readonly SiteGroupPage _siteGroup;
    private readonly ActivityList _activity = new() { Dock = DockStyle.Fill };
    private readonly Label _activitySummary = new() { AutoSize = true, Font = Theme.Body, ForeColor = Theme.TextSecondary, Margin = PxPad(0, 0, 0, 10) };
    private DateTime _activityLoaded = DateTime.MinValue;
    private List<SeenApp> _allSeen = new();

    // Requests
    private readonly FlowLayoutPanel _requestRows = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.CardBg };

    private readonly PhonesPage _phones;
    private readonly PcTimePage _pcTime;
    private readonly HolidaysPage _holidays;
    private readonly SiteTimePage _siteTime;
    private readonly RewardsPage _rewards;
    private readonly HomeworkPage _homeworkPage;

    // Settings
    private readonly ToggleSwitch _autoSort = new() { Anchor = AnchorStyles.Right };
    private readonly Segmented _closingNotice = new() { Width = Px(300), Anchor = AnchorStyles.Right, AccessibleName = "Warn before closing" };
    private readonly ToggleSwitch _stopStartup = new() { Anchor = AnchorStyles.Right };
    private readonly Label _learnHint = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private readonly FlatButton _learnButton = new("Start learning…");
    private readonly ToggleSwitch _sendUnknown = new() { Anchor = AnchorStyles.Right };
    private readonly ToggleSwitch _sendSites = new() { Anchor = AnchorStyles.Right };
    private readonly Label _sendHint = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private readonly Label _startupHint = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private readonly ToggleSwitch _appRules = new() { Anchor = AnchorStyles.Right };
    private readonly Label _appRulesHint = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private readonly RadioCard _blockUnlisted = new("Blocked (stricter)", "Anything not on a list is closed. Best once you've sorted the apps.");
    private readonly RadioCard _allowUnlisted = new("Allowed, except apps I block", "Anything not on a list can be used.");
    private readonly Label _updateStatus = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private readonly ProgressBar _updateBar = new() { Width = Px(300), Height = Px(8), Minimum = 0, Maximum = 100, Visible = false, Margin = PxPad(3, 6, 3, 0), Style = ProgressBarStyle.Continuous };
    private string? _updatingShown;

    /// <summary>How long the panel stays open with nobody using it before the PIN is needed again.</summary>
    public static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(5);

    private readonly IdleWatch _idle;

    /// <summary>True after the panel locked itself; it is hidden, with any unsaved changes kept, until the PIN is typed again.</summary>
    public bool IsLocked { get; private set; }

    /// <summary>Raised when the panel locks itself after <see cref="IdleLimit"/> with no use.</summary>
    public event EventHandler<string>? Locked;

    /// <summary>The parent wants to see a child's own page. The status is the newest one with that child in it, if they were just added.</summary>
    public event Action<string, StatusInfo?>? ChildPageWanted;

    private void Lock(string why = "Nobody had used it for 5 minutes.")
    {
        if (IsLocked || IsDisposed) return;
        IsLocked = true;
        // A message box or menu left open isn't one of OwnedForms; with no PIN, anything it sends is refused
        // (and isn't counted as a wrong guess).
        _pin = "";
        // Close anything open on top of the panel (a menu, a question, a dialog) so nothing is left usable.
        foreach (var owned in OwnedForms) owned.Close();
        Hide();
        Locked?.Invoke(this, why);
    }

    /// <summary>
    /// Sends a request from the panel. If the service says the PIN is wrong (it was changed on a phone, say), the panel
    /// locks instead of sending the old PIN again and again.
    /// </summary>
    private async Task<IpcResponse> SendChecked(IpcRequest request)
    {
        var response = await PipeClient.SendAsync(request);
        if (!response.Ok && !IsLocked && response.Error is { } error
            && (error.StartsWith("Wrong PIN", StringComparison.Ordinal) || error.StartsWith("Too many wrong PINs", StringComparison.Ordinal)))
            Lock(error.StartsWith("Too many", StringComparison.Ordinal) ? error : "The PIN has changed. Type the new PIN to carry on.");
        return response;
    }

    /// <summary>Shows the panel again after the PIN was typed, exactly as it was left.</summary>
    public void Unlock(string pin)
    {
        _pin = pin;
        IsLocked = false;
        _idle.Reset();
        Show();
        BringToForeground();
        _ = LoadAntivirusAsync();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _idle.Dispose();
        base.Dispose(disposing);
    }

    /// <param name="pin">The PIN the parent typed to open the panel; the service checks it again on every change.</param>
    public ParentForm(string pin)
    {
        _pin = pin;
        _idle = new IdleWatch(this);
        _idle.TimedOut += (_, _) => Lock();
        Text = "FocusCollie – Parent";
        Icon = Theme.AppIcon;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = PxSize(900, OpenHeight); // Fitted to the screen in OnLoad.
        MinimumSize = PxSize(760, 560);
        Resizable = true;
        BackColor = Theme.WindowBg;
        // A 1-pixel edge that is the form itself, so Windows asks it about resizing (the menu and page cover the rest).
        // Beside the menu it is painted teal, so no line shows.
        Padding = new Padding(1);
        Font = Theme.Body;
        KeyPreview = true;

        _toastTimer.Tick += (_, _) => { _toast.Text = ""; _toastTimer.Stop(); };
        FormClosed += (_, _) => _toastTimer.Dispose();

        _pages["now"] = BuildNowPage();
        _apps = new AppsPage(SendFoundAsync, ShowMessage);
        _apps.NotRight += async (_, item) => await NotRightAsync(item);
        _apps.UninstallWanted += async (_, offer) => await UninstallAsync(offer);
        _apps.StartBlocking += async (_, _) => await EndLearningAsync();
        _apps.SeeNames += (_, _) => ShowPage("names");
        _apps.Handling += (_, _) => ShowPage("handling");
        _pages["apps"] = _apps;
        _names = new NamesPage(SendFoundAsync, ShowMessage, _apps);
        _names.Back += (_, _) => ShowUnsortedApps();
        _pages["names"] = _names;
        _websites = new WebsitesPage(SendAsync);
        _pages["websites"] = _websites;
        _pages["webrules"] = _websites.RulesPage;
        _websites.OpenRules += (_, _) => ShowPage("webrules");
        _websites.Back += (_, _) => ShowPage("websites");
        _siteGroup = new SiteGroupPage(request => { _idle.Reset(); return SendChecked(request with { Pin = _pin }); }, SendAsync);
        _pages["sitegroup"] = _siteGroup;
        _siteGroup.Back += (_, _) => ShowPage("websites");
        _websites.LookInside += (_, group) => { ShowPage("sitegroup"); _siteGroup.Open(group); };
        _pages["requests"] = BuildRequestsPage();
        _pages["activity"] = BuildActivityPage();
        _pages["schedule"] = BuildSchedulePage();
        var homeworkList = new HomeworkListPage(request => { _idle.Reset(); return SendChecked(request with { Pin = _pin }); }, ShowMessage);
        homeworkList.Saved += (_, status) => ShowStatus(status);
        homeworkList.PageWanted += (child, name, status) =>
        {
            // First, because the child may sit down to sign in, so the panel never stays open behind their page.
            Lock($"It locks when you open {(name is null ? "your child’s" : FirstLook.Whose(name))} page.");
            ChildPageWanted?.Invoke(child, status);
        };
        _homeworkPage = new HomeworkPage(SendAsync, ShowHomeworkMenu, EndNowAsync, homeworkList);
        _pages["homework"] = _homeworkPage;
        _pcTime = new PcTimePage(request => { _idle.Reset(); return SendChecked(request with { Pin = _pin }); }, ShowMessage);
        _pcTime.Saved += (_, status) => ShowStatus(status);
        _pages["pctime"] = _pcTime;
        _holidays = new HolidaysPage(request => { _idle.Reset(); return SendChecked(request with { Pin = _pin }); }, ShowMessage);
        _holidays.Saved += (_, status) => ShowStatus(status);
        _pages["holidays"] = _holidays;
        _siteTime = new SiteTimePage(request => { _idle.Reset(); return SendChecked(request with { Pin = _pin }); }, ShowMessage);
        _siteTime.Saved += (_, status) => ShowStatus(status);
        _pages["sitetime"] = _siteTime;
        _rewards = new RewardsPage(request => { _idle.Reset(); return SendChecked(request with { Pin = _pin }); }, ShowMessage);
        _rewards.Saved += (_, status) => ShowStatus(status);
        _pages["rewards"] = _rewards;
        _phones = new PhonesPage(request => SendChecked(request with { Pin = _pin }), ShowMessage);
        _pages["phones"] = _phones;
        _pages["settings"] = BuildSettingsPage();
        _pages["handling"] = _handlingPage;
        _pages["about"] = BuildAboutPage();
        foreach (var page in _pages.Values) { page.Dock = DockStyle.Fill; page.Visible = false; _content.Controls.Add(page); }
        _content.Controls.Add(_toast);
        var warnRow = new Panel { Dock = DockStyle.Fill, BackColor = Theme.WarnBg, Padding = PxPad(0, 4, 6, 4) };
        warnRow.Controls.Add(_notInForceText);
        warnRow.Controls.Add(_notInForceFix);
        _notInForce.Controls.Add(warnRow);
        _notInForceFix.Click += async (_, _) => { if (_notInForceAction is { } fix) await fix(); };
        _content.Controls.Add(_notInForce);

        // The page area, with the donation bar below it on Now: outside the page's padding and scrolling, full width.
        _donateBar.Donate += (_, _) => OpenLink("https://focuscollie.uk/donate.html");
        _contentHost.Controls.Add(_content);
        _contentHost.Controls.Add(_donateBar);
        Controls.Add(_contentHost);
        Controls.Add(BuildNav());
        AddCaptionButtons();
        DragFrom(_content);
        foreach (var page in _pages.Values) DragFrom(page);
        DragFrom(_pages["about"].Controls[0]);
        ShowPage("now");
        Shown += async (_, _) => await LoadAntivirusAsync();
        Activated += async (_, _) =>
        {
            await MarkAlertsSeenAsync();
            await MarkChangesSeenAsync();
        };
    }

    /// <summary>How tall the panel opens, at 100% scaling: room for every menu item at its full size, and a page's times without scrolling.</summary>
    private const int OpenHeight = 760;

    /// <summary>Opens as tall as <see cref="OpenHeight"/>, or as the screen has room for: a small laptop, or one with large text.</summary>
    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var area = Screen.FromControl(this).WorkingArea;
        MinimumSize = new Size(Math.Min(MinimumSize.Width, area.Width), Math.Min(MinimumSize.Height, area.Height));
        var room = area.Height - LogicalToDeviceUnits(16);
        Size = new Size(Math.Min(Width, area.Width), Math.Max(MinimumSize.Height, Math.Min(LogicalToDeviceUnits(OpenHeight), room)));
        Location = new Point(area.X + (area.Width - Width) / 2, area.Y + (area.Height - Height) / 2);
    }

    // ---------- Shell ----------

    private Control BuildNav()
    {
        // Teal side panel, the same as Setup's: shield and name at the top, then the pages.
        var nav = _navPanel = new Panel { Dock = DockStyle.Left, Width = Px(180) + 2 * Px(10), BackColor = Theme.Accent, Padding = PxPad(10, 8, 10, 12) };
        var brand = new Panel { Dock = DockStyle.Top, Height = Px(72), BackColor = Theme.Accent };
        brand.Paint += (_, e) =>
        {
            Theme.DrawMark(e.Graphics, new Rectangle(Px(6), Px(12), Px(36), Px(36)), 22f, Theme.Glyph.Shield);
            using (var name = new Font(Theme.CardTitle.FontFamily, 14f, FontStyle.Bold))
                TextRenderer.DrawText(e.Graphics, "FocusCollie", name, PxPoint(46, 12), Color.White);
            TextRenderer.DrawText(e.Graphics, "Parent", Theme.Hint, PxPoint(48, 36), Theme.AccentLight);
        };
        var list = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill, BackColor = Theme.Accent };
        // Short headings: what a parent checks each day (Mark's order), what can be used, when, and things set once.
        var headings = new List<Label>();
        foreach (var (key, glyph, text) in new[]
                 {
                     ("", "", "Today"),
                     ("now", Theme.Glyph.Home, "Now"), ("requests", Theme.Glyph.Inbox, "Requests"), ("activity", Theme.Glyph.History, "Activity"),
                     ("", "", "Apps and websites"),
                     ("apps", Theme.Glyph.Apps, "Apps"),
                     ("websites", Theme.Glyph.Globe, "Websites"),
                     ("", "", "Times"),
                     ("schedule", Theme.Glyph.Calendar, "Group times||menu"), ("sitetime", Theme.Glyph.Hourglass, "Website limits"), ("pctime", Theme.Glyph.Clock, "Account hours||menu"),
                     ("homework", Theme.Glyph.Book, "Homework"), ("holidays", Theme.Glyph.Party, "Holidays"), ("rewards", Theme.Glyph.Star, "Rewards"),
                     ("", "", "Set up||menu"),
                     ("phones", Theme.Glyph.Phone, "Phones"),
                     ("settings", Theme.Glyph.Settings, "Settings"),
                     ("about", Theme.Glyph.Info, "About"),
                 })
        {
            if (key.Length == 0)
            {
                var heading = new Label { Text = Core.Words.Tr(text).ToUpper(Core.Words.CultureOf(Core.Words.Language)), AutoSize = false, Width = Px(180), Font = Theme.Hint, ForeColor = Theme.AccentLight, BackColor = Theme.Accent, TextAlign = ContentAlignment.BottomLeft, Padding = PxPad(14, 0, 0, 2) };
                headings.Add(heading);
                list.Controls.Add(heading);
                continue;
            }
            var item = new NavItem(key, glyph, text);
            item.Click += (_, _) => ShowPage(item.Key);
            _nav.Add(item);
            list.Controls.Add(item);
        }

        // All the pages fit without scrolling, down to the smallest window.
        list.Resize += (_, _) =>
        {
            var headingHeight = Math.Clamp(list.ClientSize.Height / 24, Px(Zoom > 1 ? 18 : 16), Px(26)); // The words round up to a little more above 100%.
            foreach (var h in headings) (h.Height, h.Margin) = (headingHeight, new Padding(0, h == headings[0] ? 0 : 4 * DeviceDpi / 96, 0, 0));
            var room = list.ClientSize.Height - headings.Sum(h => h.Height + h.Margin.Vertical);
            var height = Math.Clamp(room / _nav.Count - Px(2), 18 * DeviceDpi / 96, 44 * DeviceDpi / 96);
            foreach (var item in _nav) (item.Height, item.Margin) = (height, PxPad(0, 0, 0, 2));
        };

        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = Px(76), FlowDirection = FlowDirection.TopDown, BackColor = Theme.Accent, Padding = Padding.Empty, WrapContents = false };
        // Closes the panel, so the PIN is needed to open it again.
        var closePanel = new NavItem("close", Theme.Glyph.Lock, "Close parent panel");
        closePanel.Click += (_, _) => Close();
        _navVersion.ForeColor = Theme.AccentLight;
        _navVersion.Margin = PxPad(12, 4, 0, 0);
        footer.Controls.AddRange(new Control[] { closePanel, _navVersion });

        nav.Controls.Add(list);
        nav.Controls.Add(brand);
        nav.Controls.Add(footer);
        DragFrom(nav, brand, list, footer);
        return nav;
    }

    private void AddCaptionButtons()
    {
        // A slim strip across the top of the content holds the window buttons, so they never sit on top of a card.
        var strip = new Panel { Dock = DockStyle.Top, Height = Px(34), BackColor = Theme.WindowBg, Margin = Padding.Empty };
        var close = new CaptionButton(CaptionButton.Close, Theme.WindowBg, Theme.TextSecondary) { Dock = DockStyle.Right };
        var max = new CaptionButton(CaptionButton.Maximise, Theme.WindowBg, Theme.TextSecondary) { Dock = DockStyle.Right };
        var min = new CaptionButton(CaptionButton.Minimise, Theme.WindowBg, Theme.TextSecondary) { Dock = DockStyle.Right };
        close.Click += (_, _) => Close();
        max.Click += (_, _) => ToggleMaximise();
        min.Click += (_, _) => WindowState = FormWindowState.Minimized;
        strip.Controls.AddRange(new Control[] { min, max, close });
        DragFrom(strip);
        Controls.Add(strip);
        strip.BringToFront();
        _contentHost.BringToFront();
    }

    /// <summary>The page of each group's times, which hold websites as well as apps.</summary>
    internal const string GroupTimes = "Group times";

    private void ShowPage(string key)
    {
        _idle.Reset();
        using (DrawnTogether.Begin(_contentHost))
        {
            // The old page goes first, so the two are never laid out side by side, and the page area is laid out once.
            _content.SuspendLayout();
            try
            {
                foreach (var (k, page) in _pages) if (k != key) page.Visible = false;
                _pages[key].Visible = true;
                _donateBar.Visible = key == "now";
                _page = key;
                if (key == "schedule" && !StartFlags.Has("times-seen")) { StartFlags.Add("times-seen"); if (_last is not null) ShowGettingStarted(_last); }
                ShowNotInForce();
                if (key == "handling") _checkHint.Text = CheckHint;
            }
            finally
            {
                _content.ResumeLayout();
            }
        }
        foreach (var item in _nav) item.Selected = item.Key == (key is "names" or "handling" ? "apps" : key is "webrules" or "sitegroup" ? "websites" : key);
        if (key == "activity") _ = LoadActivityAsync();
        if (key is "apps" or "names") _ = _apps.LoadAsync();
        if (key == "settings") { _ = LoadAntivirusAsync(); _ = LoadParentAccountAsync(); }
        if (key == "handling") _ = LoadAppRulesNoteAsync();
        if (key == "about") _ = LoadPcFactsAsync();
        if (key == "about") _ = LoadSelfCheckAsync();
    }

    /// <summary>The Apps page at the ones waiting to be sorted.</summary>
    private void ShowUnsortedApps()
    {
        ShowPage("apps");
        _apps.ShowUnsorted();
    }

    private static Label PageTitle(string text) => new()
    {
        Text = text, Font = Theme.PageTitle, ForeColor = Theme.Text, AutoSize = true, Margin = PxPad(0, 0, 0, 10), BackColor = Color.Transparent,
    };

    private static PageRows Rows(params (Control Control, SizeType Type, float Size)[] rows)
    {
        var t = new PageRows { ColumnCount = 1, RowCount = rows.Length, BackColor = Theme.WindowBg, Padding = Padding.Empty, Margin = Padding.Empty };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < rows.Length; i++)
        {
            t.RowStyles.Add(new RowStyle(rows[i].Type, rows[i].Size));
            rows[i].Control.Dock = DockStyle.Fill;
            t.Controls.Add(rows[i].Control, 0, i);
        }
        return t;
    }

    // ---------- Now ----------

    private Control BuildNowPage()
    {
        // Status card: one card of fixed height (no auto-sizing banner).
        var status = new Card { Padding = PxPad(16, 10, 16, 10), Margin = PxPad(0, 0, 0, 12) };
        var statusGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 3, BackColor = Theme.CardBg };
        statusGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Px(64)));
        statusGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        statusGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        statusGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        statusGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        statusGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _modeLabel.Margin = PxPad(3, 0, 3, 0);
        _modeLabel.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
        _statusSub.AutoSize = true;
        _statusBadge.Anchor = AnchorStyles.Left;
        _statusTitle.Anchor = AnchorStyles.Left;
        _statusTitle.Margin = PxPad(3, 0, 3, 2);
        _statusSub.Anchor = AnchorStyles.Left | AnchorStyles.Top;
        var actions = new FlowLayoutPanel { AutoSize = true, BackColor = Theme.CardBg, WrapContents = false, Margin = Padding.Empty };
        actions.Controls.AddRange(new Control[] { _nextChip, _endLearning, _endNow, _toggle });
        var right = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right, BackColor = Theme.CardBg, WrapContents = false, FlowDirection = FlowDirection.TopDown };
        right.Controls.AddRange(new Control[] { actions, _startNow, _keepLearning });
        _endLearning.Margin = PxPad(0, 0, 12, 0);
        _startNow.Margin = PxPad(0, 6, 0, 0);
        _keepLearning.Margin = PxPad(0, 6, 0, 0);
        _keepLearning.AutoSize = true;
        _keepLearning.Font = Theme.Body;
        _keepLearning.Visible = false;
        _toggle.Margin = PxPad(3, 6, 3, 3);
        statusGrid.Controls.Add(_statusBadge, 0, 0);
        statusGrid.SetRowSpan(_statusBadge, 3);
        statusGrid.Controls.Add(_modeLabel, 1, 0);
        statusGrid.Controls.Add(_statusTitle, 1, 1);
        statusGrid.Controls.Add(_statusSub, 1, 2);
        statusGrid.Controls.Add(right, 2, 0);
        statusGrid.SetRowSpan(right, 3);
        _statusGrid = statusGrid;
        statusGrid.SizeChanged += (_, _) => FitStatusCard();
        _statusTitle.SizeChanged += (_, _) => FitStatusCard();
        status.Controls.Add(statusGrid);
        _toggle.Toggled += async (_, _) =>
        {
            if (_last is null) return;
            var turnOn = !_last.Enabled;
            if (turnOn) ShowMessage(true, "Checking what is running first. This can take a minute.");
            await SendAsync(new IpcRequest { Command = IpcCommands.SetEnabled, Enabled = turnOn },
                turnOn ? "Blocking is on." : "Blocking is off. Nothing will be closed.");
        };
        _endLearning.Click += async (_, _) =>
        {
            // One step at a time: the suggestions first, and that page then offers to start blocking.
            if (_last?.Learning is { Finished: true, NeedYou: > 0 }) ShowUnsortedApps();
            else await EndLearningAsync();
        };
        _startNow.Click += async (_, _) => await EndLearningAsync();
        _keepLearning.LinkClicked += async (_, _) => await SendAsync(new IpcRequest { Command = IpcCommands.KeepLearning }, "FocusCollie keeps learning, and will tell you when it has finished.");
        _endNow.Click += async (_, _) => await EndNowAsync();

        // Today so far: a strip of small counts, with a link to the Activity page.
        var today = new Card { Padding = PxPad(16, 6, 16, 6), Margin = PxPad(0, 0, 0, 12) };
        // One line, never wrapped: the link on the right says how many things there are to check, and when the window
        // is too narrow for everything, the games time and then the requests count are left out (Activity has them).
        var todayGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 6, RowCount = 1, BackColor = Theme.CardBg };
        _todayGrid = todayGrid;
        for (var i = 0; i < 4; i++) todayGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        todayGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        todayGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var todayTitle = Theme.Label("Today", Theme.CardTitle);
        todayTitle.Anchor = AnchorStyles.Left;
        todayGrid.Controls.Add(todayTitle, 0, 0);
        foreach (var (label, col) in new[] { (_todayClosed, 1), (_todayAsked, 2), (_todayGames, 3) })
        {
            label.Anchor = AnchorStyles.Left;
            label.AutoSize = true;
            label.MaximumSize = Size.Empty;
            label.Margin = PxPad(24, 0, 0, 0);
            todayGrid.Controls.Add(label, col, 0);
        }
        var viewActivity = _todayLink;
        viewActivity.Text = "View activity";
        viewActivity.LinkClicked += (_, _) => ShowActivity(_last?.AlertsToday > 0 ? ActivityFilter.ToCheck : _last?.ChangesUnseen > 0 ? ActivityFilter.Changed : ActivityFilter.All);
        viewActivity.AutoSize = true;
        viewActivity.Font = Theme.Body;
        viewActivity.LinkColor = Theme.Accent;
        viewActivity.ActiveLinkColor = Theme.AccentDark;
        viewActivity.BackColor = Theme.CardBg;
        viewActivity.Anchor = AnchorStyles.Right;
        todayGrid.Controls.Add(viewActivity, 5, 0);
        today.Controls.Add(todayGrid);
        todayGrid.SizeChanged += (_, _) => FitToday();

        // Change mode for a while: three tiles and the duration picker.
        // Nothing starts when a tile is clicked: the parent picks what and how long, then presses Start.
        var extra = new Card { Margin = PxPad(0, 0, 0, 12), Padding = PxPad(16, 12, 16, 12) };
        var extraHeader = new Panel { Dock = DockStyle.Top, Height = Px(50), BackColor = Theme.CardBg };
        var extraTitle = Theme.Label("Change mode for a while", Theme.CardTitle);
        extraTitle.Location = PxPoint(4, 0);
        var extraHint = Theme.Label("Choose what to allow and for how long, then press Start.", Theme.Body, Theme.TextSecondary);
        extraHint.Location = PxPoint(4, 24);
        extraHeader.Controls.AddRange(new Control[] { extraTitle, extraHint });
        var tiles = new TableLayoutPanel { Dock = DockStyle.Top, Height = Px(112), ColumnCount = 3, BackColor = Theme.CardBg };
        for (var i = 0; i < 3; i++) tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        var everything = new Tile(Theme.Glyph.Party, "Allow everything", "Every app and website");
        var homework = new Tile(Theme.Glyph.Book, "Homework mode", "Always-allowed apps, plus any groups you allow for homework");
        var unlock = new Tile(Theme.Glyph.Key, "Unlock one thing", "Pick an app or website");
        _tiles.AddRange(new[] { homework, everything, unlock });
        everything.Click += (_, _) => Choose(everything, OverrideKind.FreeTime, null, null);
        homework.Click += (_, _) => Choose(homework, OverrideKind.HomeworkMode, null, null);
        unlock.Click += (_, _) => ShowUnlockMenu(unlock);
        Choose(homework, OverrideKind.HomeworkMode, null, null);
        tiles.Controls.Add(homework, 0, 0);
        tiles.Controls.Add(everything, 1, 0);
        tiles.Controls.Add(unlock, 2, 0);
        _duration.SetItems(Durations.Select(d => (d.Label, (object)d.Minutes)), 1);
        var durationRow = new Panel { Dock = DockStyle.Top, Height = Px(50), BackColor = Theme.CardBg, Padding = PxPad(0, 12, 0, 0) };
        var forLabel = Theme.Label("For how long:", Theme.Body, Theme.TextSecondary);
        forLabel.Location = PxPoint(4, 20);
        durationRow.Controls.Add(forLabel);
        _duration.Location = new Point(Math.Max(Px(110), forLabel.Left + forLabel.PreferredWidth + Px(8)), Px(12));
        // Fill the rest of the row so the last choice is never cut off.
        durationRow.Resize += (_, _) => _duration.Width = Math.Max(Px(300), durationRow.ClientSize.Width - _duration.Left - Px(4));
        durationRow.Controls.Add(_duration);
        _duration.SelectionChanged += (_, _) => UpdateStartButton();
        var startRow = new Panel { Dock = DockStyle.Top, Height = Px(48), BackColor = Theme.CardBg, Padding = PxPad(0, 8, 0, 0) };
        _start.Height = Px(36);
        startRow.Controls.Add(_start);
        startRow.Resize += (_, _) => _start.Location = new Point(startRow.ClientSize.Width - _start.Width - Px(2), Px(10));
        _start.Click += async (_, _) => await StartOverrideAsync(_choice.Kind, _choice.RuleIds, _choice.Name, _duration.SelectedValue);
        extra.Controls.Add(startRow);
        extra.Controls.Add(durationRow);
        extra.Controls.Add(tiles);
        extra.Controls.Add(extraHeader);

        // Requests (only when there are some).
        _nowRequests.Padding = PxPad(16, 10, 16, 6);
        var reqHeader = new Panel { Dock = DockStyle.Top, Height = Px(30), BackColor = Theme.CardBg };
        reqHeader.Controls.Add(_nowRequestsTitle);
        var seeAll = new LinkLabel { Text = "See all", AutoSize = true, Font = Theme.Body, LinkColor = Theme.Accent, Anchor = AnchorStyles.Top | AnchorStyles.Right };
        seeAll.LinkClicked += (_, _) => ShowPage("requests");
        reqHeader.Controls.Add(seeAll);
        reqHeader.Resize += (_, _) => seeAll.Location = new Point(reqHeader.Width - seeAll.Width - Px(4), Px(4));
        _nowRequests.Controls.Add(_nowRequestRows);
        _nowRequests.Controls.Add(reqHeader);


        // Title and Hide on the first line, the four steps on the second, so it fits the smallest window.
        var gsHeader = _gettingStartedHeader;
        var gsTitle = Theme.Label("Getting started", Theme.CardTitle);
        gsHeader.Height = gsTitle.PreferredHeight + LogicalToDeviceUnits(2);
        gsTitle.Location = new Point(0, 0);
        gsHeader.Controls.AddRange(new Control[] { gsTitle, _gettingStartedHide });
        gsHeader.Resize += (_, _) => _gettingStartedHide.Location = new Point(gsHeader.ClientSize.Width - _gettingStartedHide.Width, Px(3));
        _gettingStartedHide.LinkClicked += (_, _) => { StartFlags.Add("hidden"); if (_last is not null) ShowGettingStarted(_last); };
        _gettingStarted.Controls.Add(_gettingStartedSteps);
        _gettingStartedSteps.SizeChanged += (_, _) => { if (_gettingStartedRow is { Height: > 0 }) FitGettingStarted(); };
        _gettingStarted.Controls.Add(gsHeader);
        _gettingStarted.Visible = false;
        var page = Rows((PageTitle("Now"), SizeType.AutoSize, 0), (status, SizeType.Absolute, Px(104)), (_gettingStarted, SizeType.Absolute, 0),
            (today, SizeType.Absolute, Px(52)), (extra, SizeType.Absolute, Px(300)), (_nowRequests, SizeType.Percent, 100));
        _statusRow = page.RowStyles[1];
        _gettingStartedRow = page.RowStyles[2];
        _nowPage = page;
        FitNowPage();
        return page;
    }

    /// <summary>
    /// "Getting started" on Now: the four first steps, each ticked when done and opening its page, until they're all
    /// done or the parent hides it. Rebuilt only when a step changes.
    /// </summary>
    private void ShowGettingStarted(StatusInfo s)
    {
        var items = GettingStarted.For(s, StartFlags.Has("times-seen"));
        // Once all four have been done it stays gone, even if a new app or a removed phone undoes a step later.
        if (items.All(i => i.Done) && !StartFlags.Has("finished")) StartFlags.Add("finished");
        var show = GettingStarted.Show(items, StartFlags.Has("hidden") || StartFlags.Has("finished"));
        var key = show ? string.Join("|", items.Select(i => i.Done)) : "";
        if (key == _gettingStartedKey) return;
        _gettingStartedKey = key;
        _gettingStarted.Visible = show;
        if (!show) { if (_gettingStartedRow is not null) _gettingStartedRow.Height = 0; FitNowPage(); return; }
        _gettingStartedSteps.SuspendLayout();
        var old = _gettingStartedSteps.Controls.Cast<Control>().ToList(); // A copy: disposing removes them from the list.
        _gettingStartedSteps.Controls.Clear();
        foreach (var c in old) c.Dispose();
        foreach (var item in items)
        {
            var text = (item.Done ? "\u2713 " : "\u25CB ") + item.Text;
            Control step;
            if (item.Done || item.Step == GettingStarted.Step.StartBlocking)
                step = Theme.Label(text, Theme.Body, item.Done ? Theme.Ok : Theme.Text); // Started with the switch above.
            else
            {
                var link = new LinkLabel { Text = text, AutoSize = true, Font = Theme.Body, LinkColor = Theme.Accent, ActiveLinkColor = Theme.AccentDark, BackColor = Theme.CardBg };
                var which = item.Step;
                // After the click has finished, as opening the times page rebuilds these links.
                link.LinkClicked += (_, _) => BeginInvoke(() =>
                {
                    if (which == GettingStarted.Step.SortApps) ShowUnsortedApps();
                    else ShowPage(which == GettingStarted.Step.AppTimes ? "schedule" : "phones");
                });
                step = link;
            }
            step.Margin = new Padding(0, LogicalToDeviceUnits(6), LogicalToDeviceUnits(20), 0);
            _gettingStartedSteps.Controls.Add(step);
        }
        FitGettingStarted();
        _gettingStartedSteps.ResumeLayout();
    }

    /// <summary>As tall as its words at any display scaling, with the steps on two lines in a narrow window.</summary>
    private void FitGettingStarted()
    {
        if (_gettingStartedRow is not { } row || _gettingStartedSteps.Controls.Count == 0) return;
        int lines = 1, x = 0, tallest = 0;
        foreach (Control step in _gettingStartedSteps.Controls)
        {
            var size = step.PreferredSize;
            tallest = Math.Max(tallest, size.Height + step.Margin.Vertical);
            if (x > 0 && x + size.Width + step.Margin.Horizontal > _gettingStartedSteps.ClientSize.Width) (lines, x) = (lines + 1, 0);
            x += size.Width + step.Margin.Horizontal;
        }
        var height = _gettingStarted.Padding.Vertical + _gettingStartedHeader.Height + lines * tallest + Px(6) + _gettingStarted.Margin.Vertical;
        if ((int)row.Height != height)
        {
            row.Height = height;
            PlaceAgain(_nowPage);
        }
        FitNowPage();
    }

    /// <summary>
    /// Now scrolls rather than squashing the requests card to nothing when the Getting started card is showing in a
    /// short window: the cards above it keep their height and the requests keep room for two.
    /// </summary>
    private void FitNowPage()
    {
        if (_nowPage is null) return;
        if (!_nowPage.AutoScroll) _nowPage.ScrollUpAndDown();
        // Without requests it needs only its own cards: they don't all fit on a laptop's screen when Windows makes things bigger.
        var title = _nowPage.GetControlFromPosition(0, 0)!;
        var cards = title.PreferredSize.Height + title.Margin.Vertical + _nowPage.RowStyles.Cast<RowStyle>().Where(r => r.SizeType == SizeType.Absolute).Sum(r => (int)r.Height) - Px(12); // The space under the last one can go.
        _nowPage.AutoScrollMinSize = new Size(0, _hasRequests ? LogicalToDeviceUnits(640) + (int)(_gettingStartedRow?.Height ?? 0) : cards);
    }

    /// <summary>
    /// Places a page's cards once more, after what is happening now: Windows takes no notice of a card's new height
    /// while it is placing them, as when the window has just been made narrower.
    /// </summary>
    private static void PlaceAgain(Control? page)
    {
        if (page is { IsHandleCreated: true }) page.BeginInvoke(page.PerformLayout);
    }

    /// <summary>The parent's own choices for the Getting started card, kept for this Windows account only.</summary>
    private static class StartFlags
    {
        private static string File => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FocusGuard", "getting-started.txt");

        public static bool Has(string flag)
        {
            try { return System.IO.File.Exists(File) && System.IO.File.ReadAllLines(File).Contains(flag); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        public static void Add(string flag)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(File)!);
                System.IO.File.AppendAllLines(File, new[] { flag });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private int Minutes => MinutesOf(_duration.SelectedValue);
    private string DurationText => DurationOf(_duration.SelectedValue);

    private static int MinutesOf(object? choice) => choice switch
    {
        AllDay => Math.Max(1, (int)Math.Ceiling((DateTime.Today.AddDays(1) - DateTime.Now).TotalMinutes)),
        int m => m,
        _ => 30,
    };

    private static string DurationOf(object? choice) => choice is AllDay ? "the rest of today" : MinutesOf(choice) switch
    {
        1 => "1 minute",
        < 60 and var m => $"{m} minutes",
        60 => "1 hour",
        var m when m % 60 == 0 => $"{m / 60} hours",
        var m => $"{m / 60}h {m % 60}m",
    };

    private readonly List<Tile> _tiles = new();
    private readonly FlatButton _start = new("Start", FlatButton.Kind.Primary);
    private (OverrideKind Kind, List<string>? RuleIds, string? Name) _choice = (OverrideKind.FreeTime, null, null);

    private void Choose(Tile tile, OverrideKind kind, string? ruleId, string? name) => ChooseItems(tile, kind, ruleId is null ? null : new List<string> { ruleId }, name);

    private void ChooseItems(Tile tile, OverrideKind kind, List<string>? ruleIds, string? name)
    {
        _choice = (kind, ruleIds, name);
        foreach (var t in _tiles) t.Selected = t == tile;
        if (kind == OverrideKind.UnlockItem) tile.Hint = $"Chosen: {name}";
        else _tiles[2].Hint = "Pick an app or website";
        foreach (var t in _tiles) t.Invalidate();
        UpdateStartButton();
    }

    private void UpdateStartButton()
    {
        var what = _choice.Kind switch
        {
            OverrideKind.FreeTime => "Allow everything",
            OverrideKind.HomeworkMode => "Homework mode",
            _ => $"Unlock {_choice.Name}",
        };
        _start.Text = _duration.SelectedValue is AllDay ? $"Start {what} for the rest of today" : $"Start {DurationText} of {what}";
        _start.Width = TextRenderer.MeasureText(_start.Text, Theme.Body).Width + Px(40);
        _start.Parent?.PerformLayout();
        if (_start.Parent is { } row) _start.Location = new Point(row.ClientSize.Width - _start.Width - Px(2), Px(10));
    }

    private void ShowUnlockMenu(Control anchor)
    {
        var menu = new ContextMenuStrip { Font = Theme.Body, ShowImageMargin = false };
        MenuRenderer.Apply(menu);
        var rules = _last?.Rules.Where(r => !_last.NeverCloses(r)).OrderBy(r => r.Name).ToList() ?? new();
        void Add(ToolStripItemCollection to, string id, string name) =>
            to.Add(name, null, (_, _) => Choose((Tile)anchor, OverrideKind.UnlockItem, id, name));
        // One line per app, which unlocks all its copies and helpers.
        foreach (var (name, ids) in SameApp.Lines(rules.Where(r => r.Kind == RuleKind.App)))
            menu.Items.Add(name, null, (_, _) => ChooseItems((Tile)anchor, OverrideKind.UnlockItem, ids, name));
        var sites = (_last?.Sites ?? new List<SiteSummary>()).Where(s => s.Group != Group.Always && !s.GroupAlways).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var limited = _last?.OnlyLimited().Where(l => sites.All(s => (s.RuleId ?? SiteNames.IdFor(s.Site)) != l.RuleId)).ToList() ?? new();
        if (_last is { WebsitesOn: true } && sites.Count + limited.Count > 0)
        {
            var websites = new ToolStripMenuItem("Websites");
            foreach (var l in limited) Add(websites.DropDownItems, l.RuleId, l.Name);
            foreach (var s in sites) Add(websites.DropDownItems, s.RuleId ?? SiteNames.IdFor(s.Site), s.Name);
            menu.Items.Add(websites);
        }
        if (rules.Count > 0) menu.Items.Add(new ToolStripSeparator());
        if (_last?.PcHours is { On: true }) Add(menu.Items, PcHours.RuleId, PcHours.MoreTime);
        menu.Items.Add("Anything not on a list", null, (_, _) => Choose((Tile)anchor, OverrideKind.UnlockItem, RuleEngine.UnlistedRuleId, "anything not on a list"));
        menu.Show(anchor, new Point(0, anchor.Height));
    }

    private async Task StartOverrideAsync(OverrideKind kind, List<string>? ruleIds, string? name, object? time)
    {
        var done = kind switch
        {
            OverrideKind.FreeTime => $"Everything is allowed for {DurationOf(time)}.",
            OverrideKind.HomeworkMode => $"Homework mode is on for {DurationOf(time)}." + (_last?.Learning is null ? "" : " Apps FocusCollie doesn’t know close too, but ones it knows this PC needs stay open."),
            _ when ruleIds?.Any(Rewards.IsRequest) == true => $"Your child can start their {DurationOf(time)} of extra time when they like.",
            _ => $"{name} is allowed for {DurationOf(time)}.",
        };
        await SendAsync(new IpcRequest { Command = IpcCommands.StartOverride, Kind = kind, RuleId = ruleIds?.FirstOrDefault(), RuleIds = ruleIds is { Count: > 1 } ? ruleIds : null, Minutes = MinutesOf(time) }, done);
    }

    private Task EndNowAsync() => _last is { ParentLock: not null }
        ? SendAsync(new IpcRequest { Command = IpcCommands.SetParentLock, Enabled = false }, "Unlocked. The account can be used at its usual times.")
        : SendAsync(new IpcRequest { Command = IpcCommands.ClearOverrides },
        _last is { Mode: "FreeTime", HomeworkTimeUntil: { } until } ? $"Ended. Homework mode is on until {Format.When(until)}." : "Ended. Normal rules apply again.");

    /// <summary>Start now on the Homework page: asks for how long.</summary>
    private void ShowHomeworkMenu(Control anchor)
    {
        var menu = new ContextMenuStrip { Font = Theme.Body, ShowImageMargin = false };
        MenuRenderer.Apply(menu);
        foreach (var (_, minutes) in Durations)
            menu.Items.Add($"For {DurationOf(minutes)}", null, async (_, _) => await StartOverrideAsync(OverrideKind.HomeworkMode, null, null, minutes));
        menu.Show(anchor, new Point(0, anchor.Height));
    }

    private static void SetHint(Tile tile, string hint)
    {
        if (tile.Hint == hint) return;
        tile.Hint = hint;
        tile.Invalidate();
    }

    private void ShowNowStatus(StatusInfo s)
    {
        if (_tiles.Count > 1) SetHint(_tiles[1], s.SeriousBlocked ? "Every app and most websites" : "Every app and website");
        var now = DateTimeOffset.Now;
        var unlocks = s.ActiveOverrides.Where(o => o.Kind == OverrideKind.UnlockItem).ToList();
        string title, sub;
        string? nextText = null;
        if (s.ParentLock is { } locked)
        {
            _statusBadge.Set(Theme.Glyph.Lock, Theme.Warn, Theme.WarnBg);
            title = "Your child’s account is locked";
            sub = $"Locked {(locked.By is { Length: > 0 } by ? $"from {by}" : "by a parent")} at {locked.At.ToLocalTime():HH:mm}{(locked.At.ToLocalTime().Date == now.Date ? "" : $" on {locked.At.ToLocalTime():ddd}")}{(locked.Until is { } end ? $", until {Format.When(end)}" : "")}.";
        }
        else if (s.Mode == "FreeTime")
        {
            _statusBadge.Set(Theme.Glyph.Unlock, Theme.Warn, Theme.WarnBg);
            title = "Everything allowed";
            sub = $"{(s.SeriousBlocked ? "Every app works, and every website except blocked groups such as gambling." : "Every app and website works.")} {Format.EndsAt(s.ModeUntil!.Value)}" +
                (s.HomeworkTimeUntil > s.ModeUntil ? $" Then homework mode until {Format.When(s.HomeworkTimeUntil.Value)}." : "");
        }
        else if (s.Mode == "HomeworkMode")
        {
            _statusBadge.Set(Theme.Glyph.Book, Theme.Ok, Theme.OkBg);
            title = "Homework mode";
            var single = s.HomeworkChoices;
            sub = $"{HomeworkLine(s.Groups, single)}.{(single ? " You’ve set some apps or websites separately on the Homework page." : "")}{(s.Learning is null ? "" : " Apps FocusCollie doesn’t know close too, but ones it knows this PC needs stay open.")} {Format.EndsAt(s.ModeUntil!.Value)}";
        }
        else if (unlocks.Count > 0)
        {
            var o = unlocks.OrderBy(u => u.Until).First();
            var name = o.RuleId == RuleEngine.UnlistedRuleId ? "Anything not on a list" : o.RuleId == PcHours.RuleId ? PcHours.MoreTime
                : s.Rules.FirstOrDefault(r => r.Id == o.RuleId)?.Name ?? Rewards.NameOf(s.Groups, o.RuleId) ?? UnlistedName(o.RuleId) ?? (SiteNames.FromId(o.RuleId) is { } site ? SiteNames.Display(site) : null) ?? o.RuleId;
            _statusBadge.Set(Theme.Glyph.Unlock, Theme.Warn, Theme.WarnBg);
            title = $"{name} allowed until {Format.When(o.Until)}";
            var others = unlocks.Select(u => s.Rules.FirstOrDefault(r => r.Id == u.RuleId) is { } r ? $"{r.Name.ToLowerInvariant()}\n{r.Same ?? r.Id}" : u.RuleId).Distinct().Count() - 1;
            sub = others > 0 ? $"And {others} more unlocked. Normal rules for everything else." : "Normal rules for everything else.";
        }
        else if (!s.Enabled)
        {
            _statusBadge.Set(Theme.Glyph.Shield, Theme.TextSecondary, Theme.WindowBg);
            title = "Blocking is off";
            sub = "Every app and website works. Turn the switch on to use your rules again.";
        }
        else if (s.Learning is { Early: true } ready)
        {
            _statusBadge.Set(Theme.Glyph.Search, Theme.Warn, Theme.WarnBg);
            title = Learning.ReadyTitle;
            sub = Learning.ReadyText(ready.NeedYou ?? 0, ready.Unknown ?? 0, ready.Choose ?? 0);
        }
        else if (s.Learning is { Finished: true } done)
        {
            _statusBadge.Set(Theme.Glyph.Search, Theme.Warn, Theme.WarnBg);
            title = "Learning has finished";
            sub = done.NeedYou is { } need and > 0 ? $"{need} {(need == 1 ? "suggestion" : "suggestions")} to accept first." : "Press Start blocking when you’re ready.";
            sub += Learning.MayClose(done.Choose ?? 0, others: done.NeedYou > 0);
        }
        else if (s.Learning is { } learning)
        {
            _statusBadge.Set(Theme.Glyph.Search, Theme.Accent, Theme.AccentLight);
            title = "Learning mode";
            sub = $"FocusCollie is learning about this PC until {learning.Until.ToLocalTime():dddd d MMMM}. Until then, apps it doesn’t know stay open, except in homework mode. Apps you have blocked or given set times still follow your rules.";
        }
        else
        {
            _statusBadge.Set(Theme.Glyph.Shield, Theme.Accent, Theme.AccentLight);
            var holiday = s.SpecialDays.FirstOrDefault(d => d.From <= DateOnly.FromDateTime(DateTime.Today));
            title = holiday is null ? "Normal rules" : $"{holiday.Name}: weekend times apply";
            sub = !s.PcAllowed ? (s.PcOpensAt is { } opens ? $"The PC is locked for your child until {Format.When(opens)}." : "The PC is locked for your child.")
                : NormalLine(s.ClosedNow);
            if (s.PcAllowed && s.Next is { } next)
            {
                nextText = "Next: " + next.Text(next.At.ToLocalTime().TimeOfDay == TimeSpan.Zero ? "midnight" : next.At.ToLocalTime().ToString("HH:mm"));
            }
        }
        if (s.MaintenanceUntil is { } m && m > now) sub = $"Paused for maintenance until {Format.When(m)}";
        // The status comes every few seconds: change only what's different, or the page flickers.
        if (nextText is not null && _nextChip.Text != nextText) _nextChip.Text = nextText;
        _nextChip.Visible = nextText is not null; // Always set: Visible reads false while the page is hidden.
        if (_statusTitle.Text != title) _statusTitle.Text = title;
        ShowNotInForce();
        SetHint(_tiles[0], "Only what you’ve chosen");
        if (_statusSub.Text != sub) _statusSub.Text = sub;
        var overrideRunning = s.ParentLock is not null || s.ActiveOverrides.Count > 0 || s.Mode != "Normal";
        _endNow.SetText(s.ParentLock is null ? "End now" : "Unlock it");
        _toggle.Visible = !overrideRunning;
        _toggle.Checked = s.Enabled;
        _endNow.Visible = overrideRunning;
        _endLearning.Visible = !overrideRunning && s.Learning is not null;
        _endLearning.SetText(s.Learning is { Finished: true, NeedYou: > 0 } ? "See suggestions" : s.Learning is { Finished: true } ? "Start blocking" : "End learning");
        _endLearning.SetKind(s.Learning is { Finished: true } ? FlatButton.Kind.Primary : FlatButton.Kind.Secondary);

        ShowEarlyChoices(!overrideRunning && s.Enabled ? s.Learning : null);

        var asks = Asks.From(s.PendingRequests);
        var waiting = asks.Count + s.SiteQuestions.Count;
        _nowRequests.Visible = _hasRequests = waiting > 0; // Kept apart: Visible reads false while the page is hidden.
        FitNowPage();
        _nowRequestsTitle.Text = $"Requests ({waiting})";
        FillRequestRows(_nowRequestRows, asks.Take(3).ToList(), s.SiteQuestions.Take(Math.Max(0, 3 - asks.Count)).ToList());
    }

    /// <summary>Everything was checked early: the parent can also start straight away, or let the days run. These go below the first button, in a taller card.</summary>
    private void ShowEarlyChoices(LearningInfo? learning)
    {
        var early = learning is { Early: true };
        _startNow.Visible = early && learning!.NeedYou > 0; // Otherwise the first button starts blocking.
        _keepLearning.Visible = early;
        if (early) _keepLearning.Text = $"Keep learning until {learning!.Until.ToLocalTime():dddd}";
        _statusTall = early;
        FitStatusCard();
    }

    /// <summary>The line under the mode's name wraps rather than running under the buttons, and the card gets taller when that takes more room than it has.</summary>
    private void FitStatusCard()
    {
        if (_statusRow is not { } row || _statusGrid is not { Parent: Card card } grid) return;
        // Worked out here, as the grid's own column widths can still be those from before the window changed.
        var buttons = grid.GetControlFromPosition(2, 0)!;
        var room = grid.ClientSize.Width - Px(64) - buttons.PreferredSize.Width - buttons.Margin.Horizontal;
        _statusSub.MaximumSize = new Size(Math.Max(Px(60), room - _statusSub.Margin.Horizontal), 0);
        var words = new[] { _modeLabel, _statusTitle, _statusSub }.Sum(l => l.GetPreferredSize(new Size(Math.Max(Px(60), room - l.Margin.Horizontal), 0)).Height + l.Margin.Vertical);
        var height = Math.Max(Px(_statusTall ? 146 : 104), words + card.Padding.Vertical + card.Margin.Vertical);
        if ((int)row.Height == height) return;
        row.Height = height;
        PlaceAgain(_nowPage);
        FitNowPage();
    }

    private void ShowNotInForce()
    {
        if (_last is not { } s) return;
        var rulesPage = _page is "apps" or "handling" or "websites" or "webrules" or "schedule" or "homework" or "pctime" or "holidays" or "sitetime" or "rewards";
        string? line = null, button = null;
        Func<Task>? fix = null;
        if (rulesPage && !s.Enabled && s.ActiveOverrides.Count == 0)
        {
            line = "Blocking is off, so the rules on this page aren’t being used.";
            button = "Turn blocking on";
            fix = async () =>
            {
                ShowMessage(true, "Checking what is running first. This can take a minute.");
                await SendAsync(new IpcRequest { Command = IpcCommands.SetEnabled, Enabled = true }, "Blocking is on.");
            };
        }
        else if (_page is "sitetime" or "rewards" && s is { Enabled: true, WebsitesOn: false })
        {
            line = "Website rules are off, so nothing here is counted.";
            button = "Open Websites";
            fix = () => { ShowPage("websites"); return Task.CompletedTask; };
        }
        _notInForce.Visible = line is not null;
        if (line is null) return;
        _notInForceText.Text = line;
        _notInForceFix.SetText(button!);
        _notInForceAction = fix;
    }

    // ---------- Learning ----------

    private async Task EndLearningAsync()
    {
        if (_last?.Learning is not { } learning) return;
        var need = learning.NeedYou is { } n and > 0 ? $"{n} {(n == 1 ? "suggestion is" : "suggestions are")} still waiting under Unsorted on the Apps page. " : "";
        if (learning.Choose is { } choose and > 0) need += Learning.MayClose(choose, others: need.Length > 0).TrimStart() + (need.Length > 0 ? " " : $" You’ll find {(choose == 1 ? "it" : "them")} under Unsorted on the Apps page. ");
        if (MessageBox.Show(this,
                (learning.Finished ? "Start blocking now?" : "End learning now and start blocking?") + "\n\n" + need +
                "FocusCollie first checks what is running. Programs it doesn’t know stay open until you sort them. Games and browsers follow your normal setting.\n\n" +
                (_last.DefaultGroup == Group.Always
                    ? "Other unsorted programs can still be opened, because that is your setting."
                    : "After that, any other unsorted program is closed when it’s opened."),
                "FocusCollie", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        _endLearning.SetBusy("Checking…");
        await SendAsync(new IpcRequest { Command = IpcCommands.EndLearning }, "Learning has ended and blocking is on.");
        if (!IsDisposed) _endLearning.SetBusy(null);
        if (_last is { } status && !IsDisposed) ShowNowStatus(status);
    }

    private async Task StartLearningAsync()
    {
        if (MessageBox.Show(this,
                $"Learn about this PC for {Learning.Days} days?\n\nUnsorted programs stay open until you end it, except in homework mode. Anything you’ve blocked or timed keeps its rules.",
                "FocusCollie", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        await SendAsync(new IpcRequest { Command = IpcCommands.StartLearning }, $"FocusCollie is learning about this PC for {Learning.Days} days.");
    }

    /// <summary>For the Apps page and the names that are sent: adds the PIN, and shows any change of settings on the other pages.</summary>
    private async Task<IpcResponse> SendFoundAsync(IpcRequest request)
    {
        // The Apps page also asks what was found by itself, which doesn't mean that anyone is there.
        if (request.Command != IpcCommands.WhatWeFound) _idle.Reset();
        var response = await SendChecked(request with { Pin = _pin });
        if (response is { Ok: true, Status: { } status } && !IsDisposed) ShowStatus(status);
        return response;
    }

    private async Task NotRightAsync(FoundItem item)
    {
        UseWaitCursor = true;
        var made = await SendFoundAsync(new IpcRequest { Command = IpcCommands.MakeFeedback, ExePath = item.Path });
        if (IsDisposed) return;
        UseWaitCursor = false;
        if (IsLocked) return;
        if (!made.Ok || made.Report is null) { ShowMessage(false, made.Error ?? "The message couldn’t be made."); return; }
        using var dialog = new ReportDialog(made.Report, _pin, item.Name);
        if (dialog.ShowDialog(this) == DialogResult.OK) ShowMessage(true, "Sent. Thank you.");
    }

    /// <summary>One at a time, until its message is closed: the service lets one uninstaller through.</summary>
    private bool _uninstalling;

    /// <summary>Asks, opens the app's own uninstaller, and sees whether the app has gone.</summary>
    private async Task UninstallAsync(UninstallOffer offer)
    {
        if (_uninstalling) { ShowMessage(false, "Another app is still being uninstalled."); return; }
        DialogResult answer;
        using (var ask = new UninstallDialog(offer, _apps.CanBlock(offer.App))) answer = ask.ShowDialog(this);
        if (IsDisposed || IsLocked) return;
        if (answer == DialogResult.Retry) { await _apps.BlockAsync(offer.App); return; }
        if (answer != DialogResult.Yes) return;
        _uninstalling = true;
        try { await UninstallNowAsync(offer); }
        finally { _uninstalling = false; }
    }

    private async Task UninstallNowAsync(UninstallOffer offer)
    {
        var program = offer.Program;
        var begun = await SendFoundAsync(new IpcRequest { Command = IpcCommands.Uninstalling, ItemName = offer.Name, ExePath = program.Package is null && !program.ByLauncher ? program.File : null });
        if (IsDisposed) return;
        if (!begun.Ok || begun.UninstallId is not { } id) { ShowMessage(false, begun.Error ?? "The uninstaller couldn’t be opened."); return; }
        System.Diagnostics.Process? process = null;
        string? error = null;
        // Not on this thread: it waits for as long as Windows' question about changes to the PC is open.
        try { process = await Task.Run(() => InstalledPrograms.Start(program)); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { error = ex.Message; }
        if (process is null)
        {
            await PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.UninstallEnded, UninstallId = id, Enabled = false });
            if (!IsDisposed) ShowMessage(false, error is null ? $"{offer.Name} is still on this PC. Nothing was changed." : $"Its uninstaller couldn’t be opened: {error}");
            return;
        }
        int? number = null;
        try { number = process.Id; } catch (InvalidOperationException) { } // One that was already running took it over.
        if (program.Package is null && number is not null) await PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.UninstallStarted, UninstallId = id, ProcessId = number });

        var gone = WaitUntilGoneAsync(program, process, id);
        if (!IsDisposed && !IsLocked && !gone.IsCompleted)
        {
            using var waiting = UninstallNews.Waiting(offer);
            waiting.Shown += async (_, _) => { await gone; if (!waiting.IsDisposed) waiting.Close(); };
            waiting.ShowDialog(this);
        }
        // The parent may have closed that while the uninstaller is still open, and the panel may have locked.
        if (!gone.IsCompleted)
        {
            if (!IsDisposed && !IsLocked) ShowMessage(true, $"{offer.Name} is still on this PC. If its uninstaller is open, you can finish it.");
            _ = LookAgainAsync();
            return;
        }
        var hasGone = await gone;
        if (IsDisposed || IsLocked) return;
        await _apps.LoadAsync();
        if (IsDisposed || IsLocked) return;
        if (!hasGone) { ShowMessage(false, $"{offer.Name} is still on this PC."); return; }
        using var news = UninstallNews.Gone(offer);
        news.ShowDialog(this);

        // Quietly, and only if it did go: the parent has moved on.
        async Task LookAgainAsync()
        {
            if (await gone && !IsDisposed && !IsLocked) await _apps.LoadAsync();
        }
    }

    /// <summary>Looks at Windows' list until the app has gone, and tells the service. It goes on when the panel has locked.</summary>
    private static async Task<bool> WaitUntilGoneAsync(InstalledProgram program, System.Diagnostics.Process process, string id)
    {
        using var started = process;
        for (var until = DateTime.UtcNow + UninstallWatch.Longest; DateTime.UtcNow < until; await Task.Delay(1000))
        {
            // Many uninstallers end at once and leave the work to a copy, so only for a Store app does the end mean that it is over.
            var over = program.Package is not null && HasExited(process);
            if (await Task.Run(() => InstalledPrograms.HasGone(program)))
            {
                await Task.Delay(2000); // Its files often go last.
                await PipeClient.SendAsync(new IpcRequest { Command = IpcCommands.UninstallEnded, UninstallId = id, Enabled = true });
                return true;
            }
            if (over) return false;
        }
        return false;
    }

    private static bool HasExited(System.Diagnostics.Process process)
    {
        try { return process.HasExited; }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }

    // ---------- Requests ----------

    private Control BuildRequestsPage()
    {
        var card = new Card { Padding = PxPad(16, 10, 16, 10) };
        card.Controls.Add(_requestRows);
        return Rows((PageTitle("Requests for more time"), SizeType.AutoSize, 0), (card, SizeType.Percent, 100));
    }

    private readonly LeftOut _leftOut = new();

    private void FillRequestRows(FlowLayoutPanel panel, List<Ask> asks, List<SiteQuestion> questions)
    {
        var key = string.Join("|", asks.SelectMany(a => a.Items).Select(r => $"{r.RuleId}:{r.Minutes}:{r.At:O}").Concat(questions.Select(q => $"{q.Site}?{q.GroupName}")));
        if (panel.Tag as string == key) return; // Unchanged: don't rebuild under the mouse.
        panel.Tag = key;
        panel.SuspendLayout();
        foreach (var c in panel.Controls.Cast<Control>().ToList()) c.Dispose(); // A copy: disposing removes them from the list.
        panel.Controls.Clear();
        if (asks.Count + questions.Count == 0 && panel == _requestRows)
            panel.Controls.Add(new EmptyStatePanel(Theme.Glyph.Inbox, "No requests right now",
                "When your child asks for more time, the request shows here and you can allow it or say no.") { Size = EmptySize(panel) });
        else if (asks.Count + questions.Count == 0)
            panel.Controls.Add(Theme.Label("No requests right now. When your child asks for more time it shows here.", Theme.Body, Theme.TextSecondary));
        foreach (var ask in asks)
        {
            if (ask.Items.Count > 1)
            {
                // The Now page has no room to list them, and nothing should be allowed without being seen.
                var group = new AskRow(ask, panel == _requestRows, _leftOut) { Width = Math.Max(Px(300), panel.ClientSize.Width - Px(8)) };
                group.Review += (_, _) => ShowPage("requests");
                async Task AllowGroup(object? time)
                {
                    var (yes, no) = group.Choice();
                    if (yes.Count == 0) { ShowMessage(false, "Tick at least one, or press Not now."); return; }
                    await SendAsync(new IpcRequest
                    {
                        Command = IpcCommands.StartOverride, Kind = OverrideKind.UnlockItem, Minutes = MinutesOf(time),
                        RuleIds = yes.Select(r => r.RuleId).ToList(), DeclineRuleIds = no.Select(r => r.RuleId).ToList(),
                    }, $"{Asks.Names(yes.Select(r => r.ItemName))} {(yes.Count == 1 ? "is" : "are")} allowed for {DurationOf(time)}.");
                }
                group.Allow += async (_, _) => await AllowGroup(ask.Minutes);
                group.ChangeTime += (_, _) => ShowTimeMenu(group.TimeButton, ask.Names, ask.Minutes, AllowGroup);
                group.Decline += async (_, _) => await SendAsync(
                    new IpcRequest { Command = IpcCommands.DeclineRequest, RuleIds = ask.Items.Select(r => r.RuleId).ToList() }, $"Request for {ask.Names} turned down.");
                panel.Controls.Add(group);
                continue;
            }
            var r = ask.Items[0];
            var path = (RuleEngine.IsUnlisted(r.RuleId) ? SeenUnlisted(r.RuleId) : _allSeen.FirstOrDefault(a => a.RuleId == r.RuleId))?.Path ?? "";
            var row = new RequestRow(r, path, IsSite(r.RuleId)) { Width = Math.Max(Px(300), panel.ClientSize.Width - Px(8)) };
            Task AllowOne(object? time) => StartOverrideAsync(OverrideKind.UnlockItem, new List<string> { r.RuleId }, r.ItemName, time);
            row.Allow += async (_, _) => await AllowOne(r.Minutes);
            row.ChangeTime += (_, _) => ShowTimeMenu(row.TimeButton, r.ItemName, r.Minutes, AllowOne);
            row.Decline += async (_, _) => await SendAsync(new IpcRequest { Command = IpcCommands.DeclineRequest, RuleId = r.RuleId }, $"Request for {r.ItemName} turned down.");
            row.See += (_, _) =>
            {
                using var window = new SitePreviewWindow(r.ItemName, () => SendChecked(new IpcRequest { Command = IpcCommands.PreviewSite, RuleId = r.RuleId, Pin = _pin }));
                window.ShowDialog(this);
            };
            panel.Controls.Add(row);
        }
        foreach (var q in questions)
        {
            var row = new SiteQuestionRow(q) { Width = Math.Max(Px(300), panel.ClientSize.Width - Px(8)) };
            row.Allow += async (_, _) => await SendAsync(
                new IpcRequest { Command = IpcCommands.SetSiteGroup, Site = q.Site, Group = q.GroupId is null ? Group.Always : Group.Scheduled, GroupId = q.GroupId },
                q.GroupName is { } times ? $"{q.Site} can be opened at {times} times." : $"{q.Site} is always allowed.");
            row.Keep += async (_, _) => await SendAsync(new IpcRequest { Command = IpcCommands.DismissSite, Site = q.Site }, $"{q.Site} stays blocked.");
            row.See += (_, _) =>
            {
                using var window = new SitePreviewWindow(q.Site, () => SendChecked(new IpcRequest { Command = IpcCommands.PreviewSite, Site = q.Site, Pin = _pin }));
                window.ShowDialog(this);
            };
            panel.Controls.Add(row);
        }
        panel.ResumeLayout();
        panel.Resize -= ResizeRows;
        panel.Resize += ResizeRows;
    }

    /// <summary>Allows a request for a different time than was asked for. Picking a time is the answer.</summary>
    private ContextMenuStrip ShowTimeMenu(Control anchor, string name, int asked, Func<object?, Task> allow)
    {
        var menu = new ContextMenuStrip { Font = Theme.Body, ShowImageMargin = false };
        MenuRenderer.Apply(menu);
        foreach (var (_, minutes) in Durations)
            if (minutes != asked) menu.Items.Add($"Allow for {DurationOf(minutes)}", null, async (_, _) => await allow(minutes));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Another time…", null, async (_, _) =>
        {
            using var dialog = new LimitDialog("How long to allow", $"{name}. The time starts now.", asked);
            if (dialog.ShowDialog(this) == DialogResult.OK) await allow(dialog.Minutes);
        });
        menu.Show(anchor, new Point(0, anchor.Height));
        return menu;
    }

    private bool IsSite(string ruleId) => SiteNames.FromId(ruleId) is not null || _last?.Rules.Any(x => x.Id == ruleId && x.Kind == RuleKind.Site) == true;

    private static Size EmptySize(Control panel) => new(Math.Max(Px(300), panel.ClientSize.Width - Px(8)), Math.Max(Px(240), panel.ClientSize.Height - Px(8)));

    private static void ResizeRows(object? sender, EventArgs e)
    {
        if (sender is not FlowLayoutPanel p) return;
        foreach (Control c in p.Controls)
        {
            if (c is RequestRow or AskRow or SiteQuestionRow) c.Width = Math.Max(Px(300), p.ClientSize.Width - Px(8));
            else if (c is EmptyStatePanel) c.Size = EmptySize(p);
        }
    }

    // ---------- Settings ----------

    private Control BuildSettingsPage()
    {
        var unlisted = new Card { Padding = PxPad(16, 12, 16, 12), Margin = PxPad(0, 0, 0, 12) };
        var unlistedTitle = Theme.Label("Unsorted apps are", Theme.CardTitle);
        unlistedTitle.Dock = DockStyle.Top;
        var radios = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Theme.CardBg, Padding = PxPad(0, 8, 0, 0) };
        radios.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        radios.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _blockUnlisted.Dock = _allowUnlisted.Dock = DockStyle.Fill;
        radios.Controls.Add(_blockUnlisted, 0, 0);
        radios.Controls.Add(_allowUnlisted, 1, 0);
        _blockUnlisted.Click += async (_, _) => await SetDefaultAsync(Group.Blocked);
        _allowUnlisted.Click += async (_, _) => await SetDefaultAsync(Group.Always);
        var checkRow = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = Px(60), ColumnCount = 2, BackColor = Theme.CardBg, Padding = PxPad(0, 8, 0, 0) };
        checkRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        checkRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _checkHint.Anchor = AnchorStyles.Left;
        var checkPrograms = new FlatButton("Check running programs") { Anchor = AnchorStyles.Right };
        checkPrograms.Click += async (_, _) =>
        {
            checkPrograms.SetBusy("Checking…");
            await CheckProgramsAsync();
            if (!IsDisposed) checkPrograms.SetBusy(null);
        };
        checkRow.Controls.Add(_checkHint, 0, 0);
        checkRow.Controls.Add(checkPrograms, 1, 0);
        unlisted.Controls.Add(radios);
        unlisted.Controls.Add(checkRow);
        unlisted.Controls.Add(unlistedTitle);

        var learnCard = new Card { Padding = PxPad(16, 12, 16, 12), Margin = PxPad(0, 0, 0, 12) };
        var learnGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Theme.CardBg };
        learnGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        learnGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var learnText = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left };
        learnText.Controls.Add(Theme.Label("Learn about this PC", Theme.CardTitle));
        _learnHint.MaximumSize = PxSize(460, 0);
        learnText.Controls.Add(_learnHint);
        _learnButton.Anchor = AnchorStyles.Right;
        _learnButton.Click += async (_, _) => await StartLearningAsync();
        learnGrid.Controls.Add(learnText, 0, 0);
        learnGrid.Controls.Add(_learnButton, 1, 0);
        learnCard.Controls.Add(learnGrid);

        var sendCard = new Card { Padding = PxPad(16, 12, 16, 12), Margin = PxPad(0, 0, 0, 12) };
        var sendGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Theme.CardBg };
        sendGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        sendGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var sendText = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left };
        sendText.Controls.Add(Theme.Label("Help identify unknown programs", Theme.CardTitle));
        _sendHint.MaximumSize = PxSize(520, 0);
        sendText.Controls.Add(_sendHint);
        var seeNames = new LinkLabel { Text = "See what’s sent", AutoSize = true, Font = Theme.Body, LinkColor = Theme.Accent, ActiveLinkColor = Theme.AccentDark, BackColor = Theme.CardBg, Margin = PxPad(3, 4, 3, 0) };
        seeNames.LinkClicked += (_, _) => ShowPage("names");
        sendText.Controls.Add(seeNames);
        _sendUnknown.AccessibleName = "Help identify unknown programs";
        _sendUnknown.Toggled += async (_, _) =>
        {
            if (_last is null) return;
            var on = _last.SendUnknown != true;
            await SendAsync(new IpcRequest { Command = IpcCommands.SetSendUnknown, Enabled = on },
                on ? "Turned on. Sending starts in 5 minutes, so you can look at the names first." : "No names will be sent.");
        };
        sendGrid.Controls.Add(sendText, 0, 0);
        sendGrid.Controls.Add(_sendUnknown, 1, 0);
        sendCard.Controls.Add(sendGrid);

        var sitesCard = new Card { Padding = PxPad(16, 12, 16, 12), Margin = PxPad(0, 0, 0, 12) };
        var sitesGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Theme.CardBg };
        sitesGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        sitesGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var sitesText = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left };
        sitesText.Controls.Add(Theme.Label("Look up unknown websites", Theme.CardTitle));
        var sitesHint = Theme.Label("Sends the name of a website FocusCollie doesn’t know, such as example.com, so it can be looked up. If it turns out to be a kind you block, it closes by itself. If it looks fine, you’re asked whether to allow it. " +
            "The page and what was searched for are never sent, and we are never told your child’s name or your PC’s name.", Theme.Body, Theme.TextSecondary);
        sitesHint.MaximumSize = PxSize(520, 0);
        sitesText.Controls.Add(sitesHint);
        var seeSites = new LinkLabel { Text = "See the names", AutoSize = true, Font = Theme.Body, LinkColor = Theme.Accent, ActiveLinkColor = Theme.AccentDark, BackColor = Theme.CardBg, Margin = PxPad(3, 4, 3, 0), AccessibleName = "See the names of the websites that were sent" };
        seeSites.LinkClicked += async (_, _) =>
        {
            var response = await SendChecked(new IpcRequest { Command = IpcCommands.SitesSent, Pin = _pin });
            if (IsDisposed || IsLocked) return;
            if (response.SentSites is not { } sent) { ShowMessage(false, response.Error ?? "That didn’t work. Try again."); return; }
            using var dialog = new SentSitesDialog(sent);
            dialog.ShowDialog(this);
        };
        sitesText.Controls.Add(seeSites);
        _sendSites.AccessibleName = "Look up unknown websites";
        _sendSites.Toggled += async (_, _) =>
        {
            if (_last is null) return;
            var on = _last.SendSites != true;
            await SendAsync(new IpcRequest { Command = IpcCommands.SetSendSites, Enabled = on },
                !on ? "No more names of websites will be sent." : _last.WebsitesOn ? "Turned on." : "Turned on. It starts when you turn website rules on, on the Websites page.");
        };
        sitesGrid.Controls.Add(sitesText, 0, 0);
        sitesGrid.Controls.Add(_sendSites, 1, 0);
        sitesCard.Controls.Add(sitesGrid);

        var pinCard = new Card { Padding = PxPad(16, 12, 16, 12), Margin = PxPad(0, 0, 0, 12) };
        var pinGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Theme.CardBg };
        pinGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pinGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var pinText = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left };
        pinText.Controls.Add(Theme.Label("Parent PIN", Theme.CardTitle));
        pinText.Controls.Add(Theme.Label("Needed to open this panel and to allow extra time.", Theme.Body, Theme.TextSecondary));
        var changePin = new FlatButton("Change PIN…") { Anchor = AnchorStyles.Right };
        changePin.Click += async (_, _) => await ChangePinAsync();
        pinGrid.Controls.Add(pinText, 0, 0);
        pinGrid.Controls.Add(changePin, 1, 0);
        pinCard.Controls.Add(pinGrid);

        var sortCard = new Card { Padding = PxPad(16, 12, 16, 12), Margin = PxPad(0, 0, 0, 12) };
        var sortGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Theme.CardBg };
        sortGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        sortGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var sortText = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left };
        sortText.Controls.Add(Theme.Label("Sort new apps automatically", Theme.CardTitle));
        var sortHint = Theme.Label("Games (from Steam, Epic, Xbox and other launchers), video and social apps go into those groups by themselves. You can still move any app.", Theme.Body, Theme.TextSecondary);
        sortHint.MaximumSize = PxSize(520, 0);
        sortText.Controls.Add(sortHint);
        _autoSort.Toggled += async (_, _) =>
        {
            if (_last is null) return;
            var on = !_last.AutoSortApps;
            await SendAsync(new IpcRequest { Command = IpcCommands.SetAutoSort, Enabled = on },
                on ? "New apps will be sorted automatically." : "New apps will wait for you to sort them.");
        };
        sortGrid.Controls.Add(sortText, 0, 0);
        sortGrid.Controls.Add(_autoSort, 1, 0);
        sortCard.Controls.Add(sortGrid);

        var startupCard = new Card { Padding = PxPad(16, 12, 16, 12), Margin = PxPad(0, 0, 0, 12) };
        var startupGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Theme.CardBg };
        startupGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        startupGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var startupText = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left };
        startupText.Controls.Add(Theme.Label("Stop blocked apps starting with the PC", Theme.CardTitle));
        _startupHint.MaximumSize = PxSize(500, 0);
        startupText.Controls.Add(_startupHint);
        _stopStartup.Toggled += async (_, _) =>
        {
            if (_last is null) return;
            var on = !_last.StopStartupApps;
            await SendAsync(new IpcRequest { Command = IpcCommands.SetStartup, Enabled = on },
                on ? "Blocked apps won't open by themselves when the PC starts." : "Apps can start with the PC again. Blocked ones are still closed.");
        };
        startupGrid.Controls.Add(startupText, 0, 0);
        startupGrid.Controls.Add(_stopStartup, 1, 0);
        startupCard.Controls.Add(startupGrid);

        // Windows itself refuses to open what FocusGuard has closed.
        var rulesCard = new Card { Padding = PxPad(16, 12, 16, 12), Margin = PxPad(0, 0, 0, 12) };
        var rulesGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Theme.CardBg };
        rulesGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        rulesGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var rulesText = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left };
        rulesText.Controls.Add(Theme.Label(AppRulesWords.Title, Theme.CardTitle));
        _appRulesHint.MaximumSize = PxSize(500, 0);
        rulesText.Controls.Add(_appRulesHint);
        _appRules.Toggled += async (_, _) =>
        {
            if (_last is null) return;
            var on = !_last.StopAppsOpening;
            await SendAsync(new IpcRequest { Command = IpcCommands.SetAppRules, Enabled = on },
                on ? "Windows will refuse to open apps FocusCollie has closed." : "Windows no longer refuses apps. Blocked ones are still closed.");
        };
        rulesGrid.Controls.Add(rulesText, 0, 0);
        rulesGrid.Controls.Add(_appRules, 1, 0);
        rulesCard.Controls.Add(rulesGrid);

        var emailCard = new Card { Padding = PxPad(16, 12, 16, 12), Margin = PxPad(0, 0, 0, 12) };
        var emailGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Theme.CardBg };
        emailGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        emailGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var emailText = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left };
        emailText.Controls.Add(Theme.Label("Parent email", Theme.CardTitle));
        _emailStatus.MaximumSize = PxSize(460, 0);
        emailText.Controls.Add(_emailStatus);
        _emailButton.Anchor = AnchorStyles.Right;
        _emailButton.Click += async (_, _) => await ChangeEmailAsync();
        emailGrid.Controls.Add(emailText, 0, 0);
        emailGrid.Controls.Add(_emailButton, 1, 0);
        emailCard.Controls.Add(emailGrid);

        var authCard = new Card { Padding = PxPad(16, 12, 16, 12), Margin = PxPad(0, 0, 0, 12) };
        var authGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Theme.CardBg };
        authGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        authGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var authText = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left };
        authText.Controls.Add(Theme.Label("Authenticator app", Theme.CardTitle));
        _authStatus.MaximumSize = PxSize(460, 0);
        authText.Controls.Add(_authStatus);
        _authButton.Anchor = AnchorStyles.Right;
        _authButton.Click += async (_, _) => await ChangeAuthenticatorAsync();
        authGrid.Controls.Add(authText, 0, 0);
        authGrid.Controls.Add(_authButton, 1, 0);
        authCard.Controls.Add(authGrid);

        var wordCard = new Card { Padding = PxPad(16, 12, 16, 12), Margin = PxPad(0, 0, 0, 12) };
        var wordGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Theme.CardBg };
        wordGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        wordGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var wordText = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left };
        wordText.Controls.Add(Theme.Label("Memorable word", Theme.CardTitle));
        _wordStatus.MaximumSize = PxSize(460, 0);
        wordText.Controls.Add(_wordStatus);
        _wordButton.Anchor = AnchorStyles.Right;
        _wordButton.Click += async (_, _) => await ChangeWordAsync();
        wordGrid.Controls.Add(wordText, 0, 0);
        wordGrid.Controls.Add(_wordButton, 1, 0);
        wordCard.Controls.Add(wordGrid);

        var accountCard = new Card { Padding = PxPad(16, 12, 16, 12), Margin = PxPad(0, 0, 0, 12) };
        var accountGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Theme.CardBg };
        accountGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        accountGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var accountText = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left };
        accountText.Controls.Add(Theme.Label("Separate Windows account for you", Theme.CardTitle));
        _accountStatus.MaximumSize = PxSize(440, 0);
        accountText.Controls.Add(_accountStatus);
        _accountButton.Anchor = AnchorStyles.Right;
        _accountButton.Click += async (_, _) => await ChangeParentAccountAsync();
        accountGrid.Controls.Add(accountText, 0, 0);
        accountGrid.Controls.Add(_accountButton, 1, 0);
        accountCard.Controls.Add(accountGrid);

        var virusGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Theme.CardBg };
        virusGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        virusGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var virusText = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left };
        virusText.Controls.Add(_virusTitle);
        _virusTodo.MaximumSize = _virusStatus.MaximumSize = PxSize(440, 0);
        virusText.Controls.Add(_virusTodo);
        virusText.Controls.Add(_virusStatus);
        _virusButton.Anchor = AnchorStyles.Right;
        _virusButton.Click += async (_, _) => await ShowAntivirusStepsAsync();
        virusGrid.Controls.Add(virusText, 0, 0);
        virusGrid.Controls.Add(_virusButton, 1, 0);
        _virusCard.Controls.Add(virusGrid);
        _virusCard.Visible = false;

        // The choices about apps live on their own page, opened from Apps; Settings keeps the PIN, email and privacy.
        var back = new LinkLabel { Text = "Back to apps", AutoSize = true, Font = Theme.Body, LinkColor = Theme.Accent, ActiveLinkColor = Theme.AccentDark, BackColor = Theme.WindowBg, Margin = PxPad(0, 0, 0, 8) };
        back.LinkClicked += (_, _) => ShowPage("apps");
        _handlingPage = Rows((PageTitle("Rules for apps"), SizeType.AutoSize, 0), (back, SizeType.AutoSize, 0), (unlisted, SizeType.Absolute, Px(204)),
            (learnCard, SizeType.Absolute, Px(104)), (sortCard, SizeType.Absolute, Px(104)), (startupCard, SizeType.Absolute, Px(142)), (rulesCard, SizeType.Absolute, Px(172)), (new Panel { BackColor = Theme.WindowBg, Margin = Padding.Empty }, SizeType.Percent, 100));
        _handlingPage.AutoScroll = true;
        KeepWordsWhole(_handlingPage, () => 844);
        // The rules for apps and websites are on their own pages, next to their lists; Settings points to both.
        var appsCard = new Card { Padding = PxPad(16, 12, 16, 12), Margin = PxPad(0, 0, 0, 12) };
        var appsGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, BackColor = Theme.CardBg };
        appsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        appsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        appsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var appsText = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left };
        appsText.Controls.Add(Theme.Label("Rules for apps and websites", Theme.CardTitle));
        var appsHint = Theme.Label("Unsorted apps and websites, learning, apps that start with the PC, and other browsers.", Theme.Body, Theme.TextSecondary);
        appsHint.MaximumSize = PxSize(360, 0);
        appsText.Controls.Add(appsHint);
        var openHandling = new FlatButton("Apps", FlatButton.Kind.Secondary, Theme.Glyph.Settings) { Anchor = AnchorStyles.Right, Margin = PxPad(8, 0, 0, 0) };
        openHandling.Click += (_, _) => ShowPage("handling");
        var openWebRules = new FlatButton("Websites", FlatButton.Kind.Secondary, Theme.Glyph.Settings) { Anchor = AnchorStyles.Right, Margin = PxPad(8, 0, 0, 0) };
        openWebRules.Click += (_, _) => ShowPage("webrules");
        appsGrid.Controls.Add(appsText, 0, 0);
        appsGrid.Controls.Add(openHandling, 1, 0);
        appsGrid.Controls.Add(openWebRules, 2, 0);
        appsCard.Controls.Add(appsGrid);

        var noticeCard = new Card { Padding = PxPad(16, 12, 16, 12), Margin = PxPad(0, 0, 0, 12) };
        var noticeGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Theme.CardBg };
        noticeGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        noticeGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var noticeText = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left };
        noticeText.Controls.Add(Theme.Label("Warn before closing", Theme.CardTitle));
        var noticeHint = Theme.Label("How early your child is told that an app or website is about to close, so there is time to find you and ask for more.", Theme.Body, Theme.TextSecondary);
        noticeHint.MaximumSize = PxSize(360, 0);
        noticeText.Controls.Add(noticeHint);
        _closingNotice.SetItems(ClosingNotice.Choices.Select(m => ($"{m} min", (object)m)), ClosingNotice.Choices.ToList().IndexOf(ClosingNotice.Default));
        _closingNotice.SelectionChanged += async (_, _) =>
        {
            if (_last is null || _closingNotice.SelectedValue is not int minutes || minutes == _last.ClosingNotice) return;
            if (!await SendAsync(new IpcRequest { Command = IpcCommands.SetClosingNotice, Minutes = minutes }, $"Your child will be told {minutes} minutes before something closes.") && _last is { } last)
                ShowClosingNotice(last);
        };
        noticeGrid.Controls.Add(noticeText, 0, 0);
        noticeGrid.Controls.Add(_closingNotice, 1, 0);
        noticeCard.Controls.Add(noticeGrid);

        var languageCard = new Card { Padding = PxPad(16, 12, 16, 12), Margin = PxPad(0, 0, 0, 12) };
        var languageGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Theme.CardBg };
        languageGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        languageGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var languageText = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left };
        languageText.Controls.Add(Theme.Label("Language", Theme.CardTitle));
        var languageHint = Theme.Label("What you and your child see on this PC. Your phone has its own choice.", Theme.Body, Theme.TextSecondary);
        languageHint.MaximumSize = PxSize(400, 0);
        languageText.Controls.Add(languageHint);
        _language.Items.Add("Same as Windows");
        foreach (var (_, name) in Core.Words.Languages) _language.Items.Add(name);
        _language.SelectionChangeCommitted += async (_, _) => await ChooseLanguageAsync();
        languageGrid.Controls.Add(languageText, 0, 0);
        languageGrid.Controls.Add(_language, 1, 0);
        languageCard.Controls.Add(languageGrid);

        var page = Rows((PageTitle("Settings"), SizeType.AutoSize, 0), (languageCard, SizeType.Absolute, Px(92)), (appsCard, SizeType.Absolute, Px(116)), (noticeCard, SizeType.Absolute, Px(116)),
            (pinCard, SizeType.Absolute, Px(92)), (_virusCard, SizeType.Absolute, 0), (emailCard, SizeType.Absolute, Px(92)), (authCard, SizeType.Absolute, Px(104)), (wordCard, SizeType.Absolute, Px(104)), (accountCard, SizeType.Absolute, Px(116)), (sendCard, SizeType.Absolute, Px(142)), (sitesCard, SizeType.Absolute, Px(172)), (new Panel { BackColor = Theme.WindowBg, Margin = Padding.Empty }, SizeType.Percent, 100));
        // Taller than the smallest window, so it scrolls there.
        page.AutoScroll = true;
        _virusRow = page.RowStyles[page.GetRow(_virusCard)];
        _fitSettings = KeepWordsWhole(page, () => SettingsHeight + (_virusRow.Height > 0 ? AntivirusHeight : 0));
        return page;
    }

    /// <summary>
    /// Makes a card taller when its words need more lines than at 100% scaling, as they can at 125%, and the page scrolls that
    /// much further.
    /// </summary>
    /// <param name="height">How tall the page is at 100% scaling.</param>
    /// <returns>To call after giving a card's row a new height.</returns>
    internal static Action<RowStyle> KeepWordsWhole(TableLayoutPanel page, Func<int> height)
    {
        var added = new Dictionary<RowStyle, int>();
        void Fit()
        {
            var changed = new List<Control>();
            foreach (var card in page.Controls.OfType<Card>())
            {
                var row = page.RowStyles[page.GetRow(card)];
                if (row.SizeType != SizeType.Absolute || row.Height == 0 || Words(card) is not { } words) continue;
                // Not its Height, which can be far too much before the page is first laid out, and the page would stay that long.
                var usual = (int)row.Height - added.GetValueOrDefault(row);
                var more = Math.Max(0, Tall(words) + words.Margin.Vertical + card.Padding.Vertical + card.Margin.Vertical - usual);
                if ((int)row.Height != usual + more) { PlaceAgain(page); changed.Add(words); }
                (added[row], row.Height) = (more, usual + more);
            }
            // The words stay where they were for the old height otherwise.
            if (changed.Count > 0 && page.IsHandleCreated) page.BeginInvoke(() => { foreach (var words in changed) words.Parent?.PerformLayout(); });
            page.AutoScrollMinSize = new Size(0, Px(height()) + added.Where(a => a.Key.Height > 0).Sum(a => a.Value));
        }
        foreach (var card in page.Controls.OfType<Card>())
            if (Words(card) is { } words) words.SizeChanged += (_, _) => Fit();
        Fit();
        return row => { added.Remove(row); Fit(); };

        // In the room beside the button, which can be less than the words would like.
        static int Tall(Control words)
        {
            var room = ((TableLayoutPanel)words.Parent!).GetColumnWidths()[0] - words.Margin.Horizontal;
            return Math.Max(words.PreferredSize.Height, room < Px(200) ? 0 : words.GetPreferredSize(new Size(room, 0)).Height);
        }

        // The words at a card's left, beside its button or switch.
        static Control? Words(Card card) => card.Controls.OfType<TableLayoutPanel>().FirstOrDefault()?.GetControlFromPosition(0, 0) as FlowLayoutPanel;
    }

    // ---------- About ----------

    // The lists, one row each: names on the left, versions on the right, and one line about updates underneath.
    private readonly Label _listNames = Theme.Label("", Theme.Body), _listVersions = Theme.Label("", Theme.Body, Theme.TextSecondary), _listsNote = Theme.Label("", Theme.Hint, Theme.TextSecondary);
    private readonly FlatButton _checkLists = new("Check lists now") { Anchor = AnchorStyles.Right, Margin = Padding.Empty };
    private readonly Label _aboutVersion = Theme.Label("", Theme.Body, Theme.TextSecondary);

    private readonly ToggleSwitch _beta = new() { Anchor = AnchorStyles.Right, AccessibleName = "Get beta versions" };
    private readonly Label _betaHint = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private Action? _fitAbout;

    // How FocusGuard's last check of itself went: laid out like the lists.
    private readonly Label _selfNames = Theme.Label("", Theme.Body), _selfSaid = Theme.Label("", Theme.Body, Theme.TextSecondary), _selfNote = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private readonly FlatButton _checkSelf = new("Check now") { Anchor = AnchorStyles.Right, Margin = Padding.Empty };
    private bool _askingSelf;

    /// <param name="now">Has it check itself again first.</param>
    private async Task LoadSelfCheckAsync(bool now = false)
    {
        if (_askingSelf) return;
        _askingSelf = true;
        try
        {
            var command = now ? IpcCommands.CheckSelfNow : IpcCommands.SelfCheck;
            // A check takes a few seconds, and longer when the website can't be reached.
            for (var i = 0; i < 60; i++)
            {
                var response = await SendChecked(new IpcRequest { Command = command, Pin = _pin });
                if (IsDisposed || IsLocked) return;
                if (response is not { Ok: true, SelfCheck: { } info })
                {
                    if (now) ShowMessage(false, response.Error);
                    _checkSelf.SetBusy(null);
                    return;
                }
                ShowSelfCheck(info);
                if (!info.Running) return;
                command = IpcCommands.SelfCheck;
                await Task.Delay(1000);
                if (IsDisposed || IsLocked) return;
            }
        }
        finally { _askingSelf = false; }
    }

    private void ShowSelfCheck(SelfCheckInfo info)
    {
        var lines = info.Last is { } last ? SelfCheck.Lines(last) : new();
        _selfNames.Text = string.Join("\n", lines.Select(l => l.Name));
        _selfSaid.Text = string.Join("\n", lines.Select(l => l.Said));
        _selfNames.Visible = _selfSaid.Visible = lines.Count > 0;
        _selfNote.Text = SelfCheck.Summary(info.Last) + (info.Last is { } at ? $" Checked at {at.At.ToLocalTime():HH:mm}." : "");
        _selfNote.ForeColor = lines.Any(l => !l.Ok) ? Theme.Stop : Theme.TextSecondary;
        if (info.Running == _checkSelf.Enabled) _checkSelf.SetBusy(info.Running ? "Checking…" : null);
        _fitAbout?.Invoke();
    }

    // The Windows edition and version, and the antivirus. For working out what went wrong on a PC.
    private readonly Label _pcFacts = Theme.Label("Looking…", Theme.Body, Theme.TextSecondary);
    private readonly FlatButton _copyFacts = new("Copy details") { Anchor = AnchorStyles.Right, Margin = PxPad(8, 0, 0, 0), Enabled = false };
    private string? _factsToCopy;

    private async Task LoadPcFactsAsync()
    {
        _copyFacts.Text = "Copy details";
        var response = await SendChecked(new IpcRequest { Command = IpcCommands.PcFacts, Pin = _pin });
        if (IsDisposed || IsLocked) return;
        if (response is { Ok: true, Windows: { } windows, AntivirusNames: { } antivirus }) ShowPcFacts(windows, antivirus);
        else if (_factsToCopy is null) _pcFacts.Text = "These couldn’t be read. Open this page again to try once more.";
        _fitAbout?.Invoke();
    }

    private void ShowPcFacts(string windows, string antivirus)
    {
        _pcFacts.Text = $"{windows}\nAntivirus: {antivirus}";
        _factsToCopy = PcFacts.Copy(_last?.AppVersion ?? "", windows, antivirus);
        _copyFacts.Enabled = true;
        _fitAbout?.Invoke();
    }

    private void CopyPcFacts()
    {
        if (_factsToCopy is null) return;
        try
        {
            Clipboard.SetText(_factsToCopy);
            _copyFacts.Text = "Copied";
        }
        catch (System.Runtime.InteropServices.ExternalException) { /* Another program is using the clipboard: the parent can try again. */ }
    }

    private async Task SetBetaAsync()
    {
        if (_last is not { } status) return;
        var on = !status.BetaUpdates;
        if (on)
        {
            using var ask = new BetaDialog();
            if (ask.ShowDialog(this) != DialogResult.OK || IsDisposed || IsLocked) return;
        }
        await SendAsync(new IpcRequest { Command = IpcCommands.SetBetaUpdates, Enabled = on },
            on ? "Looking for a beta… If there is one, FocusCollie downloads it, then closes and opens again here."
            : Updates.IsBetaVersion(status.AppVersion) ? "This PC won't get any more betas." : "This PC only gets full versions now.");
    }

    private Control BuildAboutPage()
    {
        var head = new Card { Padding = PxPad(20, 16, 20, 16), Margin = PxPad(0, 0, 0, 12) };
        var badge = new GlyphBadge(52) { Location = PxPoint(20, 14), Logo = true };
        badge.Set(Theme.Glyph.Shield, Theme.Accent, Theme.AccentLight);
        var name = Theme.Label("FocusCollie", Theme.PageTitle);
        name.Location = PxPoint(92, 12);
        _aboutVersion.Location = PxPoint(94, 50);
        var site = new LinkLabel { Text = "focuscollie.uk", AutoSize = true, Font = Theme.Body, LinkColor = Theme.Accent, ActiveLinkColor = Theme.AccentDark, BackColor = Theme.CardBg, Location = PxPoint(210, 50) };
        site.LinkClicked += (_, _) =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://focuscollie.uk") { UseShellExecute = true }); }
            catch { /* no browser */ }
        };
        head.Controls.AddRange(new Control[] { badge, name, _aboutVersion, site });

        // Sized by its text, so nothing is cut off at any scaling.
        var updates = new Card { Padding = PxPad(16, 12, 16, 12), Margin = PxPad(0, 0, 0, 12), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        var upGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, AutoSize = true, BackColor = Theme.CardBg, Margin = Padding.Empty };
        upGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        upGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var upText = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left };
        upText.Controls.Add(Theme.Label("Updates", Theme.CardTitle));
        upText.Controls.Add(_updateStatus);
        upText.Controls.Add(_updateBar);
        var check = new FlatButton("Check for updates") { Anchor = AnchorStyles.Right };
        check.Click += async (_, _) => await SendAsync(new IpcRequest { Command = IpcCommands.CheckForUpdates },
            "Checking for updates… If there is one, FocusCollie downloads it, then closes and opens again here.");
        upGrid.Controls.Add(upText, 0, 0);
        upGrid.Controls.Add(check, 1, 0);
        var divider = new Panel { Height = 1, Dock = DockStyle.Top, BackColor = Theme.Border, Margin = PxPad(3, 10, 3, 10) };
        upGrid.Controls.Add(divider, 0, 1);
        upGrid.SetColumnSpan(divider, 2);
        var betaText = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left };
        betaText.Controls.Add(Theme.Label("Get beta versions", Theme.Body));
        betaText.Controls.Add(_betaHint);
        _beta.Toggled += async (_, _) => await SetBetaAsync();
        upGrid.Controls.Add(betaText, 0, 2);
        upGrid.Controls.Add(_beta, 1, 2);
        updates.Controls.Add(upGrid);

        // Sized by its text, so nothing is cut off at any scaling.
        var lists = new Card { Padding = PxPad(16, 12, 16, 12), Margin = PxPad(0, 0, 0, 12), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        var listGrid = new TableLayoutPanel { ColumnCount = 2, RowCount = 3, Dock = DockStyle.Fill, AutoSize = true, BackColor = Theme.CardBg, Margin = Padding.Empty };
        listGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        listGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var listTitle = Theme.Label("Lists", Theme.CardTitle);
        listTitle.Anchor = AnchorStyles.Left;
        _checkLists.Click += async (_, _) => await SendAsync(new IpcRequest { Command = IpcCommands.CheckLists }, "Looking for newer lists…");
        listGrid.Controls.Add(listTitle, 0, 0);
        listGrid.Controls.Add(_checkLists, 1, 0);
        _listNames.Margin = PxPad(3, 6, 12, 0);
        _listVersions.Margin = PxPad(0, 6, 3, 0);
        _listVersions.TextAlign = ContentAlignment.TopRight;
        _listVersions.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _listsNote.Margin = PxPad(3, 8, 0, 0);
        listGrid.Controls.Add(_listNames, 0, 1);
        listGrid.Controls.Add(_listVersions, 1, 1);
        listGrid.Controls.Add(_listsNote, 0, 2);
        listGrid.SetColumnSpan(_listsNote, 2);
        lists.Controls.Add(listGrid);

        var self = new Card { Padding = PxPad(16, 12, 16, 12), Margin = PxPad(0, 0, 0, 12), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        var selfGrid = new TableLayoutPanel { ColumnCount = 2, RowCount = 3, Dock = DockStyle.Fill, AutoSize = true, BackColor = Theme.CardBg, Margin = Padding.Empty };
        selfGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        selfGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var selfTitle = Theme.Label("Is FocusCollie working?", Theme.CardTitle);
        selfTitle.Anchor = AnchorStyles.Left;
        _checkSelf.Click += async (_, _) => await LoadSelfCheckAsync(now: true);
        selfGrid.Controls.Add(selfTitle, 0, 0);
        selfGrid.Controls.Add(_checkSelf, 1, 0);
        _selfNote.Margin = PxPad(3, 6, 0, 0);
        selfGrid.Controls.Add(_selfNote, 0, 1);
        selfGrid.SetColumnSpan(_selfNote, 2);
        _selfNames.Margin = PxPad(3, 6, 12, 0);
        _selfSaid.Margin = PxPad(0, 6, 3, 0);
        _selfSaid.TextAlign = ContentAlignment.TopRight;
        _selfSaid.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        selfGrid.Controls.Add(_selfNames, 0, 2);
        selfGrid.Controls.Add(_selfSaid, 1, 2);
        self.Controls.Add(selfGrid);

        var pc = new Card { Padding = PxPad(16, 12, 16, 12), Margin = PxPad(0, 0, 0, 12), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        var pcGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, AutoSize = true, BackColor = Theme.CardBg, Margin = Padding.Empty };
        pcGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pcGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var pcText = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left };
        pcText.Controls.Add(Theme.Label("This PC", Theme.CardTitle));
        pcText.Controls.Add(_pcFacts);
        _copyFacts.Click += (_, _) => CopyPcFacts();
        pcGrid.Controls.Add(pcText, 0, 0);
        pcGrid.Controls.Add(_copyFacts, 1, 0);
        pc.Controls.Add(pcGrid);

        var support = new Card { Padding = PxPad(16, 12, 16, 12), Margin = PxPad(0, 0, 0, 12), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        var supGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, AutoSize = true, BackColor = Theme.CardBg, Margin = Padding.Empty };
        supGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        supGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        supGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var supText = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left };
        supText.Controls.Add(Theme.Label("Help and support", Theme.CardTitle));
        var supHint = Theme.Label("Read the help pages, or email us. The email says which version you have, and nothing about your child or their apps.", Theme.Body, Theme.TextSecondary);
        supText.Controls.Add(supHint);
        var help = new FlatButton("Help pages") { Anchor = AnchorStyles.Right, Margin = PxPad(8, 0, 0, 0) };
        help.Click += (_, _) => OpenLink("https://focuscollie.uk/help.html");
        var email = new FlatButton("Contact support", FlatButton.Kind.Primary) { Anchor = AnchorStyles.Right, Margin = PxPad(8, 0, 0, 0) };
        email.Click += (_, _) => OpenLink(SupportEmailLink());
        supGrid.Controls.Add(supText, 0, 0);
        supGrid.Controls.Add(help, 1, 0);
        supGrid.Controls.Add(email, 2, 0);
        support.Controls.Add(supGrid);

        var privacy = new Card { Padding = PxPad(16, 12, 16, 12), Margin = PxPad(0, 0, 0, 12) };
        var privacyText = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.CardBg, WrapContents = false };
        privacyText.Controls.Add(Theme.Label("Your privacy", Theme.CardTitle));
        foreach (var line in new[]
                 {
                     "Your rules, PIN and parent email stay on this PC. For websites, only the site's name and when and how long it was open are kept, for 30 days, never the page. Words searched for are kept only if you turn that on. Both switches are on the Activity page. If you connect a phone, it gets the lists of apps and websites and the activity history, encrypted.",
                     "FocusCollie goes online to check focusguard.uk for signed updates, and to ask the Microsoft Store which kind of app a new Store app is (only the app's name is sent).",
                     "While website rules are on it also downloads the ready-made website groups from ipfire.org once a day. Websites are checked on this PC, so which ones are opened is only sent to a phone you connect, encrypted.",
                     "If you turn on the homework list, FocusCollie opens your school’s homework website on this PC about once an hour and copies the list from it. The homework and your child’s sign-in stay on this PC, and turning the list off deletes them.",
                     "If you connect a phone, its messages pass through focusguard.uk end to end encrypted, so the website can't read them. Cloudflare tells this PC when one is waiting; it sees this PC's internet address but no messages.",
                     "If you press Send a report or Not right?, what it shows you is sent to focusguard.uk. Nothing from Activity is sent unless you do.",
                     "If you said yes to sending the names of programs FocusCollie doesn’t know, each one goes to focusguard.uk by itself: its name, maker, version, product name, original file name, folder names, what opens it and its file fingerprint. Nothing says whose PC it came from. The names and the switch are in Settings.",
                 })
        {
            var l = Theme.Label("•  " + line, Theme.Body, Theme.TextSecondary);
            privacyText.Controls.Add(l);
        }
        privacy.Controls.Add(privacyText);
        privacy.AutoSize = true;
        privacy.AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var credits = Theme.Label("Free and open source under the GPL-3.0 licence. Built with .NET. App icons come from each program's own files. Ready-made website groups: IPFire Domain Blocklist, © IPFire Team, CC BY-SA 4.0.", Theme.Hint, Theme.TextSecondary);
        credits.Margin = PxPad(4, 4, 0, 0);

        var rows = Rows((PageTitle("About"), SizeType.AutoSize, 0), (head, SizeType.Absolute, Px(94)), (self, SizeType.AutoSize, 0), (updates, SizeType.AutoSize, 0), (lists, SizeType.AutoSize, 0), (pc, SizeType.AutoSize, 0), (support, SizeType.AutoSize, 0),
            (privacy, SizeType.AutoSize, 0), (credits, SizeType.AutoSize, 0));
        rows.Dock = DockStyle.Top;
        // The panel scrolls, not the rows: rows that scroll by themselves keep the greatest length and width they ever had.
        var page = new Panel { BackColor = Theme.WindowBg, AutoScroll = true };
        page.Controls.Add(rows);
        // The words wrap at the room there really is, beside the buttons too, and the page is as long as its cards need.
        void Fit()
        {
            rows.SuspendLayout();
            var wide = Math.Max(Px(300), page.Width - SystemInformation.VerticalScrollBarWidth);
            var inCard = wide - updates.Padding.Horizontal - Px(6);
            Size Beside(int most, params Control[] buttons) => new(Math.Min(most, Math.Max(Px(120), inCard - buttons.Sum(b => b.Width + b.Margin.Horizontal) - Px(14))), 0);
            _updateStatus.MaximumSize = _betaHint.MaximumSize = Beside(int.MaxValue, check);
            _pcFacts.MaximumSize = Beside(int.MaxValue, _copyFacts);
            supHint.MaximumSize = Beside(Px(340), help, email);
            var line = new Size(Math.Min(Px(590), inCard), 0);
            _listsNote.MaximumSize = _selfNote.MaximumSize = line;
            foreach (var l in privacyText.Controls.OfType<Label>().Skip(1)) l.MaximumSize = line;
            credits.MaximumSize = new Size(Math.Min(Px(610), wide - Px(8)), 0);
            rows.Height = Tall(wide);
            rows.ResumeLayout(true);
            // A card can still have its size from the words before, and then the last lines don't fit.
            foreach (Control row in rows.Controls) row.PerformLayout();
            if (Tall(wide) is var tall && tall == rows.Height && rows.Controls.Cast<Control>().All(row => row.Bottom <= tall)) return;
            rows.Height = tall;
            rows.PerformLayout();
        }
        int Tall(int wide)
        {
            var tall = Px(12);
            foreach (Control row in rows.Controls)
            {
                var style = rows.RowStyles[rows.GetRow(row)];
                tall += style.SizeType == SizeType.Absolute ? (int)style.Height
                    : row.GetPreferredSize(new Size(wide - row.Margin.Horizontal, 0)).Height + row.Margin.Vertical;
            }
            return tall;
        }
        page.SizeChanged += (_, _) => Fit();
        _fitAbout = Fit;
        return page;
    }

    private void ShowLists(StatusInfo status)
    {
        static string At(DateTimeOffset at) => at.ToLocalTime().ToString("d MMM yyyy, HH:mm");
        _listNames.Text = string.Join("\n", status.Lists.Select(l => l.Name));
        _listVersions.Text = string.Join("\n", status.Lists.Select(l => l.UpdatedAt is { } at ? $"Version {l.Version}, updated {at.ToLocalTime():d MMM}" : $"Version {l.Version}"));
        _listsNote.Text = (status.ListsCheckedAt is { } looked ? $"Last checked for updates {At(looked)}." : "Not checked for updates yet.") + " " + (status.ListsResult ?? "Lists update by themselves.");
        if (status.ListsChecking == _checkLists.Enabled) _checkLists.SetBusy(status.ListsChecking ? "Checking…" : null);
    }

    private static void OpenLink(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { /* no browser or mail app */ }
    }

    /// <summary>The website's contact form, with this version filled in (the email address isn't shown anywhere).</summary>
    private string SupportEmailLink()
    {
        var version = _last?.AppVersion is { Length: > 0 } v ? v : "";
        return "https://focuscollie.uk/contact.html" + (version.Length > 0 ? "?v=" + Uri.EscapeDataString(version) : "");
    }

    private const string CheckHint = "Finds running programs to sort, and suggests what to do with each.";
    /// <summary>Beside the button. After a check with nothing to sort it says so, until the page is opened again.</summary>
    private readonly Label _checkHint = Theme.Label(CheckHint, Theme.Body, Theme.TextSecondary);

    private async Task CheckProgramsAsync()
    {
        var response = await SendFoundAsync(new IpcRequest { Command = IpcCommands.CheckPrograms });
        if (!IsDisposed && !IsLocked) ShowChecked(response);
    }

    /// <summary>What the check found: the programs waiting to be sorted, or that there is nothing to do.</summary>
    private void ShowChecked(IpcResponse response)
    {
        if (!response.Ok) { ShowMessage(false, response.Error); return; }
        var waiting = _allSeen.Count(a => a.Unchecked);
        var answer = RunningScan.Answer(response.LeftOpen ?? 0, waiting, response.ChildSignedIn != false);
        if (waiting == 0)
        {
            _checkHint.Text = answer;
            ShowMessage(true, null); // Nothing left over from an earlier check.
            return;
        }
        ShowMessage(true, answer, seconds: 20);
        ShowUnsortedApps();
    }

    private async Task SetDefaultAsync(Group group)
    {
        if (_last?.DefaultGroup == group) return;
        if (group == Group.Blocked) ShowMessage(true, "Checking what is running first. This can take a minute.");
        await SendAsync(new IpcRequest { Command = IpcCommands.SetDefaultGroup, Group = group },
            group == Group.Always ? "Unsorted apps are now allowed." : "Unsorted apps are now blocked.");
    }

    private readonly Label _emailStatus = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private readonly FlatButton _emailButton = new("Add email…");
    private bool _emailNudged;

    private bool _codeWaiting;

    private async Task ChangeEmailAsync()
    {
        if (_codeWaiting)
        {
            await SendAsync(new IpcRequest { Command = IpcCommands.CancelPinReset }, "Forgot PIN is cancelled.");
            return;
        }
        using var dialog = new EmailDialog();
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        await SendAsync(new IpcRequest { Command = IpcCommands.SetParentEmail, Email = dialog.Email },
            dialog.Email.Length > 0 ? "Parent email saved." : "Parent email removed.");
    }

    private readonly Label _wordStatus = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private readonly FlatButton _wordButton = new("Set…");

    private async Task ChangeWordAsync()
    {
        using var dialog = new WordDialog(async word =>
        {
            var reply = await SendChecked(new IpcRequest { Command = IpcCommands.SetWord, Word = word, Pin = _pin });
            if (reply.Ok && reply.Status is not null) ShowStatus(reply.Status);
            return reply.Ok ? null : reply.Error ?? "That didn't work.";
        }, _last?.WordSet == true);
        if (dialog.ShowDialog(this) == DialogResult.OK) ShowMessage(true, dialog.Removed ? "Memorable word removed." : "Memorable word saved.");
    }

    // ---------- A Windows account for the parent ----------

    private readonly Label _accountStatus = Theme.Label("Checking the accounts on this PC…", Theme.Body, Theme.TextSecondary);
    private readonly FlatButton _accountButton = new("Set up…") { Visible = false };
    private ParentAccountInfo? _account;

    private async Task LoadParentAccountAsync()
    {
        var response = await SendChecked(new IpcRequest { Command = IpcCommands.ParentAccountInfo, Pin = _pin });
        if (IsDisposed || IsLocked || response is not { Ok: true, ParentAccount: { } info }) return;
        ShowParentAccount(info);
    }

    public void ShowParentAccount(ParentAccountInfo info)
    {
        _account = info;
        _accountStatus.Text = ParentAccountWords.Card(info);
        _accountButton.SetText(info.Name is null ? "Set up…" : info.RestartNeeded ? "Restart…" : "Change…");
        _accountButton.Visible = info.Name is not null || info.Children.Count > 0;
    }

    private async Task ChangeParentAccountAsync()
    {
        if (_account is not { } info) return;
        if (info.Name is null)
        {
            if (info.Cannot is { } cannot) { ShowMessage(false, cannot); return; }
            using var make = new ParentAccountDialog(info, request => SendChecked(request with { Pin = _pin }));
            if (make.ShowDialog(this) != DialogResult.OK) { await LoadParentAccountAsync(); return; }
            if (make.Made is { } made) ShowParentAccount(info = made);
        }
        if (info.RestartNeeded)
        {
            using var restart = new ParentAccountRestartDialog(info);
            if (restart.ShowDialog(this) == DialogResult.OK) { ParentAccountWords.Restart(); return; }
            if (_account?.Name is null) return;
            ShowMessage(true, "Your account is ready. Restart the PC to finish.");
            return;
        }
        if (_account is not { Name: not null } now) return;
        using var manage = new ParentAccountManageDialog(now, request => SendChecked(request with { Pin = _pin }));
        manage.ShowDialog(this);
        if (manage.Done is { } done) ShowMessage(true, done);
        await LoadParentAccountAsync();
    }

    // ---------- Antivirus ----------

    /// <summary>The Settings page without the antivirus card, and that card, which is only there when there is an antivirus.</summary>
    private const int SettingsHeight = 1248, AntivirusHeight = 124;

    private readonly Card _virusCard = new() { Padding = PxPad(16, 12, 16, 12), Margin = PxPad(0, 0, 0, 12) };
    private readonly Label _virusTitle = Theme.Label("", Theme.CardTitle), _virusTodo = Theme.Label("", Theme.Body, Theme.Stop), _virusStatus = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private readonly FlatButton _virusButton = new("Show me how…");
    private RowStyle? _virusRow;
    private Action<RowStyle>? _fitSettings;
    private AntivirusInfo? _virus;
    private bool _virusNewsOpen, _virusNudged;

    private string _appRulesNote = "";
    private long _appRulesAsked;

    /// <summary>How "Stop blocked apps from opening" is going. Asked with the PIN: it isn't for a child to read.</summary>
    private async Task LoadAppRulesNoteAsync()
    {
        _appRulesAsked = Environment.TickCount64;
        var response = await SendChecked(new IpcRequest { Command = IpcCommands.AppRulesNote, Pin = _pin });
        if (IsDisposed || IsLocked || response is not { Ok: true, AppRulesNote: { } note }) return;
        ShowAppRulesNote(note);
    }

    public void ShowAppRulesNote(string note)
    {
        if (note == _appRulesNote) return;
        _appRulesNote = note;
        if (_last is not null) ShowStatus(_last);
    }

    private async Task LoadAntivirusAsync()
    {
        var response = await SendChecked(new IpcRequest { Command = IpcCommands.Antivirus, Pin = _pin });
        if (IsDisposed || IsLocked || response is not { Ok: true, Antivirus: { } info }) return;
        ShowAntivirus(info);
        await ShowAntivirusNewsAsync(info);
    }

    private void ShowAntivirus(AntivirusInfo info)
    {
        _virus = info;
        var product = Antivirus.ForCard(info);
        _virusCard.Visible = product is not null;
        if (product is not null)
        {
            var (todo, text) = Antivirus.CardText(product, info.WithPassword.Contains(product.Id));
            _virusTitle.Text = Antivirus.CardTitle(info);
            _virusTodo.Text = todo ?? "";
            _virusTodo.Visible = todo is not null;
            _virusStatus.Text = text;
            _virusButton.Visible = product.Steps.Length > 0;
            _virusButton.Text = todo is null ? "Show the steps…" : "Show me how…";
            // One thing at a time: the email comes first.
            if (todo is not null && !_virusNudged && _last?.ParentEmailMasked is not null)
            {
                _virusNudged = true;
                ShowMessage(false, $"Tip: put a password on {product.Name}. Settings shows you how.");
            }
        }
        if (_virusRow is null) return;
        _virusRow.Height = product is null ? 0 : Px(AntivirusHeight);
        _fitSettings?.Invoke(_virusRow);
    }

    private async Task ShowAntivirusStepsAsync()
    {
        if (_virus is not { } info || Antivirus.ForCard(info) is not { Steps.Length: > 0 } product) return;
        var had = info.WithPassword.Contains(product.Id);
        using var dialog = new AntivirusDialog(product, had);
        var answer = dialog.ShowDialog(this);
        if (IsDisposed || IsLocked || answer != (had ? DialogResult.No : DialogResult.Yes)) return;
        _idle.Reset();
        var response = await SendChecked(new IpcRequest { Command = IpcCommands.SetAntivirusPassword, Pin = _pin, ItemId = product.Id, Enabled = !had });
        if (IsDisposed || IsLocked) return;
        ShowMessage(response.Ok, response.Ok ? had ? $"Noted that {product.Name} has no password." : $"Noted that {product.Name} has a password." : response.Error);
        if (response.Antivirus is { } now) ShowAntivirus(now);
    }

    /// <summary>Says once which antivirus came or went, to the first parent who opens the panel.</summary>
    private async Task ShowAntivirusNewsAsync(AntivirusInfo info)
    {
        // Not on top of a window or question the parent opened in the meantime: then it waits for the next time.
        if (info.News.Count == 0 || _virusNewsOpen || !CanFocus || OwnedForms.Any(f => f.Visible)) return;
        _virusNewsOpen = true;
        try
        {
            foreach (var news in info.News)
            {
                using var dialog = new AntivirusNewsDialog(news);
                dialog.ShowDialog(this);
                if (IsDisposed || IsLocked) return; // Locking closed it, so it is shown again next time.
            }
            await SendChecked(new IpcRequest { Command = IpcCommands.AntivirusNewsSeen, Pin = _pin, SeenUpTo = info.News.Max(n => n.At) });
        }
        finally { _virusNewsOpen = false; }
    }

    private readonly Label _authStatus = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private readonly FlatButton _authButton = new("Set up…");

    private async Task ChangeAuthenticatorAsync()
    {
        if (_last?.AuthenticatorOn == true)
        {
            await SendAsync(new IpcRequest { Command = IpcCommands.SetAuthenticator, Enabled = false }, "Removed. You can delete FocusCollie from the authenticator app too.");
            return;
        }
        var made = await SendChecked(new IpcRequest { Command = IpcCommands.NewAuthenticator, Pin = _pin });
        if (made is not { Ok: true, Secret: { } secret, SecretLink: { } link }) { ShowMessage(false, made.Error); return; }
        using var dialog = new AuthenticatorDialog(secret, link, async code =>
        {
            var reply = await SendChecked(new IpcRequest { Command = IpcCommands.SetAuthenticator, AuthCode = code, Pin = _pin });
            if (reply.Ok && reply.Status is not null) ShowStatus(reply.Status);
            return reply.Ok ? null : reply.Error ?? "That didn't work.";
        });
        if (dialog.ShowDialog(this) == DialogResult.OK) ShowMessage(true, "The authenticator app is set up.");
    }

    private void ShowEmail(StatusInfo s)
    {
        _wordStatus.Text = s.WordSet ? "Set. It can change the PIN by itself, even if you lose your phone and your email."
            : "Not set yet. It's your way back in if you ever lose your phone and your email as well as the PIN.";
        _wordButton.Text = s.WordSet ? "Change…" : "Set…";
        _authStatus.Text = s.AuthenticatorOn ? "Set up. If you forget the PIN, you can use a code from the app as well as the one from your email."
            : "Not needed if you use the FocusCollie phone app. Without it, this stops someone who can read your email from resetting the PIN.";
        _authButton.Text = s.AuthenticatorOn ? "Remove" : "Set up…";
        _codeWaiting = s.PinResetAt is not null;
        if (s.PinResetAt is { } ready)
        {
            _emailStatus.Text = $"Forgot PIN was pressed. An emailed code works {(s.PinResetReady ? "now" : $"from {ready.ToLocalTime():dddd HH:mm}")}.";
            _emailStatus.ForeColor = Theme.Stop;
            _emailButton.Text = "Cancel it";
        }
        else if (s.ParentEmailMasked is { } masked)
        {
            _emailStatus.Text = $"PIN reset codes go to {masked}. It's kept only on this PC.";
            _emailStatus.ForeColor = Theme.TextSecondary;
            _emailButton.Text = "Change…";
        }
        else
        {
            _emailStatus.Text = "Not set yet. Add one so you can get a code if you forget the PIN.";
            _emailStatus.ForeColor = Theme.Stop;
            _emailButton.Text = "Add email…";
            if (!_emailNudged)
            {
                _emailNudged = true;
                ShowMessage(false, "Tip: add a parent email in Settings, so a forgotten PIN can be reset.");
            }
        }
    }

    private async Task ChangePinAsync()
    {
        using var dialog = new NewPinDialog();
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (await SendAsync(new IpcRequest { Command = IpcCommands.SetPin, NewPin = dialog.NewPin }, "PIN changed."))
        {
            _pin = dialog.NewPin;
            const string word = "A memorable word is set too. If you didn't set it, remove it in Settings.";
            if (_last is { WordSet: true, Phones.Count: 0 }) ShowMessage(true, "PIN changed. " + word, seconds: 12);
            if (_last?.Phones.Count > 0)
            {
                // Someone who knew the old PIN could have connected a phone, and a new PIN doesn't disconnect it.
                ShowPage("phones");
                ShowMessage(true, "PIN changed. These phones can still control the PC, so remove any you don't recognise." + (_last.WordSet ? " " + word : ""), seconds: 12);
            }
        }
    }

    // ---------- Status and messages ----------

    public void ShowStatus(StatusInfo status)
    {
        _last = status;
        _leftOut.Update(status.PendingRequests);
        ShowNowStatus(status);
        if (status.PinOff) Lock("The parent PIN was turned off from a phone.");
        ShowGettingStarted(status);
        ShowEmail(status);
        _allSeen = status.SeenApps;
        _apps.ShowStatus(status);
        _names.ShowStatus(status);
        _websites.ShowStatus(status);
        _siteGroup.ShowStatus(status);
        foreach (var item in _nav) if (item.Key == "apps") item.Badge = status.Learning is { NeedYou: { } need } ? Math.Min(need, 99) : 0;
        _learnHint.Text = status.Learning is not { } plan ? $"For {Learning.Days} days, only what you’ve blocked or timed is closed. FocusCollie then says what each program does and what to do with it."
            : plan.Early ? "FocusCollie has checked the apps on this PC. Unsorted programs stay open until you press Start blocking on the Now page."
            : plan.Finished ? "FocusCollie has finished learning. Unsorted programs stay open until you press Start blocking on the Now page."
            : $"FocusCollie is learning about this PC until {Format.When(plan.Until)}. You can end it early on the Now page.";
        _learnButton.SetText(status.Learning is null ? "Start learning…" : "Start again…");
        _sendUnknown.Checked = status.SendUnknown == true;
        _sendSites.Checked = status.SendSites == true;
        _sendHint.Text = "Sends us each program’s name, maker, version, product name, original file name, folder names, what opens it and its file fingerprint, but never whose PC it is." +
            (status is { SendUnknown: true, SendUnknownFrom: { } from } && from > DateTimeOffset.Now ? $" Nothing is sent before {Format.When(from)}." : "");
        ShowGroups(status.Groups);
        _homeworkPage.ShowStatus(status);
        _pcTime.ShowStatus(status);
        _holidays.ShowStatus(status);
        _siteTime.ShowStatus(status);
        _rewards.ShowStatus(status);
        _phones.ShowStatus(status);
        var asks = Asks.From(status.PendingRequests);
        FillRequestRows(_requestRows, asks, status.SiteQuestions);
        foreach (var item in _nav) if (item.Key == "requests") item.Badge = asks.Count + status.SiteQuestions.Count;
        _blockUnlisted.Checked = status.DefaultGroup == Group.Blocked;
        _allowUnlisted.Checked = status.DefaultGroup == Group.Always;
        _autoSort.Checked = status.AutoSortApps;
        ShowClosingNotice(status);
        ShowLanguage(status);
        _historyOn.Checked = status.SiteHistoryOn;
        _searchesOn.Checked = status.SearchWordsOn;
        _searchesOn.Enabled = status.SiteHistoryOn;
        if (status.PinSet && !status.SiteHistoryTold && Visible && !IsLocked) BeginInvoke(async () => await TellAboutHistoryAsync());
        _stopStartup.Checked = status.StopStartupApps;
        _startupHint.Text = "Apps you haven't always allowed won't open by themselves, when the PC starts or on a timer. They can again if you allow them." +
            (!status.StopStartupApps ? "" : !status.Enabled ? "\nThis begins when you turn blocking on."
                : status.StartupStopped.Count > 0 ? $"\nStopped: {StartupApps.Names(status.StartupStopped)}." : "\nNothing needs stopping at the moment.");
        _appRules.Checked = status.StopAppsOpening;
        _appRulesHint.Text = AppRulesWords.Hint + (!status.StopAppsOpening ? "" : !status.Enabled ? "\nThis begins when you turn blocking on."
            : _appRulesNote.Length > 0 ? "\n" + _appRulesNote : "");
        if (status.StopAppsOpening && status.Enabled && _page == "handling" && Environment.TickCount64 - _appRulesAsked > 3000) _ = LoadAppRulesNoteAsync();
        _navVersion.Text = string.IsNullOrEmpty(status.AppVersion) ? "" : $"Version {status.AppVersion}";
        _todayClosed.Text = status.ClosedToday == 1 ? "1 app closed" : $"{status.ClosedToday} apps closed";
        _todayAsked.Text = status.AskedToday == 1 ? "1 request" : $"{status.AskedToday} requests";
        var games = status.Groups.FirstOrDefault(g => g.Id == "games") ?? status.Groups.FirstOrDefault();
        _todayGames.Text = games is null ? "" : $"{games.Name}: {Format.Minutes((status.UsedToday.TryGetValue(games.Id, out var s) ? s : 0) / 60)} used";
        if (status.AlertsToday > 0)
        {
            _todayLink.Text = status.AlertsToday == 1 ? "1 thing to check" : $"{status.AlertsToday} things to check";
            _todayLink.LinkColor = Theme.Stop;
        }
        else if (status.ChangesUnseen > 0)
        {
            _todayLink.Text = status.ChangesUnseen == 1 ? "1 change since you last looked" : $"{status.ChangesUnseen} changes since you last looked";
            _todayLink.LinkColor = Theme.Accent;
        }
        else
        {
            _todayLink.Text = "View activity";
            _todayLink.LinkColor = Theme.Accent;
        }
        FitToday();
        ShowLists(status);
        _aboutVersion.Text = string.IsNullOrEmpty(status.AppVersion) ? "" : $"Version {status.AppVersion}";
        _beta.Checked = status.BetaUpdates;
        _betaHint.Text = Updates.BetaHint(status.BetaUpdates, status.AppVersion);
        _updateStatus.Text = string.IsNullOrEmpty(status.AppVersion) ? status.UpdateStatus : $"Version {Updates.VersionName(status.AppVersion)}. {status.UpdateStatus}";
        _updateBar.Visible = status.UpdatePercent is not null;
        if (status.UpdatePercent is { } percent) _updateBar.Value = Math.Clamp(percent, 0, 100);
        _fitAbout?.Invoke();
        if (status.UpdatingTo is { } version && _updatingShown != version)
        {
            _updatingShown = version;
            ShowMessage(true, $"Installing version {version}. This window will close and open again in about a minute.");
        }
        if (_pages.TryGetValue("activity", out var activityPage) && activityPage.Visible && DateTime.Now - _activityLoaded > TimeSpan.FromSeconds(10))
            _ = LoadActivityAsync();
    }

    // ---------- Schedule ----------

    private readonly FlowLayoutPanel _groupPills = new() { Dock = DockStyle.Fill, WrapContents = false, BackColor = Theme.WindowBg, Padding = PxPad(0, 6, 0, 0) };
    private readonly TextBox _groupName = new() { Font = Theme.Body };
    private readonly Label _groupApps = new() { AutoSize = true, Font = Theme.Body, ForeColor = Theme.TextSecondary, MaximumSize = PxSize(640, 0) };
    private FlowLayoutPanel? _groupInfo;
    private readonly Label _groupSummary = new() { AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, MaximumSize = PxSize(640, 0) };
    private readonly WeekGrid _grid = new() { Dock = DockStyle.Fill };
    private readonly FlatButton _saveGroup = new("Save changes", FlatButton.Kind.Primary);
    private readonly FlatButton _copyTimes = new("Copy times from…") { Anchor = AnchorStyles.Right };
    private readonly Segmented _limit = new() { Width = Px(490) };
    private readonly ToolTip _limitTip = new();
    private readonly Segmented _weekendLimit = new() { Width = Px(490) };
    private FlowLayoutPanel? _weekendRow;
    /// <summary>The weekend choice that means "the same as school days".</summary>
    private const int SameAsSchoolDays = -2;
    private readonly Label _usedToday = new() { AutoSize = true, Font = Theme.Body, ForeColor = Theme.TextSecondary, Margin = PxPad(0, 8, 16, 0) };
    private static readonly (string Label, int Minutes)[] Limits =
        { ("No limit", 0), ("30m", 30), ("1h", 60), ("1h 30m", 90), ("2h", 120), ("3h", 180) };
    private static readonly (string Label, int Minutes)[] WeekendLimits =
        { ("Same", SameAsSchoolDays), ("No limit", 0), ("1h", 60), ("2h", 120), ("3h", 180), ("4h", 240) };
    private string? _groupId;
    private bool _groupDirty;
    /// <summary>The whole chart and no limit: the group is always allowed.</summary>
    private bool AllDayNoLimit => _grid.IsFull && ChosenLimit(_limit) is null && _weekendLimit.SelectedValue is 0 or SameAsSchoolDays;
    private bool InHomework => _last?.Groups.FirstOrDefault(g => g.Id == _groupId)?.InHomework == true;
    private string _groupsKey = "";
    private readonly Label _limitLabel = new() { Text = "School days", AutoSize = true, Font = Theme.Body, ForeColor = Theme.TextSecondary, Margin = PxPad(0, 8, 8, 0) };
    private const string LimitHelp = "The most time the apps in this group can be used each day, inside their set times. Time when everything is allowed, and extra time from a parent, don't count.";

    private Control BuildSchedulePage()
    {
        var head = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, BackColor = Theme.WindowBg };
        var title = PageTitle(GroupTimes);
        title.Margin = PxPad(0, 0, 0, 2);
        head.Controls.Add(title);
        head.Controls.Add(Theme.Label("Choose a group, then paint when it is allowed.", Theme.Body, Theme.TextSecondary));

        var pillRow = new Panel { Height = Px(46), BackColor = Theme.WindowBg };
        var addGroup = new FlatButton("New group", FlatButton.Kind.Secondary) { Dock = DockStyle.Right };
        addGroup.Click += async (_, _) => await AddGroupAsync();
        pillRow.Controls.Add(_groupPills);
        pillRow.Controls.Add(addGroup);

        var card = new Card { Padding = PxPad(16, 12, 16, 12) };
        var top = new TableLayoutPanel { Dock = DockStyle.Top, Height = Px(40), ColumnCount = 2, BackColor = Theme.CardBg };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var nameRow = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty, WrapContents = false, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left };
        nameRow.Controls.Add(new Label { Text = "Name", AutoSize = true, Font = Theme.Body, ForeColor = Theme.TextSecondary, Margin = PxPad(0, 8, 8, 0) });
        nameRow.Controls.Add(new FieldFrame(_groupName, 220) { Margin = PxPad(0, 2, 0, 0) });
        // Ready-made times at the top right, as on Account hours and Homework.
        var presets = new FlowLayoutPanel { Dock = DockStyle.Top, Height = Px(40), FlowDirection = FlowDirection.RightToLeft, WrapContents = false, BackColor = Theme.CardBg };
        var allDay = new FlatButton("All day");
        var afterSchool = new FlatButton("After school");
        var weekends = new FlatButton("Weekends");
        var clear = new FlatButton("Clear");
        var weekdays = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };
        afterSchool.Click += (_, _) => _grid.Fill(weekdays, new TimeOnly(16, 0), new TimeOnly(19, 30));
        weekends.Click += (_, _) => _grid.Fill(new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }, new TimeOnly(9, 0), new TimeOnly(20, 0));
        clear.Click += (_, _) => _grid.ClearAll();
        new ToolTip().SetToolTip(afterSchool, "Adds Monday to Friday, 16:00 to 19:30");
        new ToolTip().SetToolTip(weekends, "Adds Saturday and Sunday, 09:00 to 20:00");
        allDay.Click += (_, _) => _grid.Fill(WeekGrid.AllWeek.Days, TimeOnly.MinValue, TimeOnly.MinValue);
        new ToolTip().SetToolTip(allDay, "Fills the whole week. With no daily limit, the group is always allowed");
        _copyTimes.Click += (_, _) => { _idle.Reset(); CopyMenu().Show(_copyTimes, new Point(0, _copyTimes.Height)); };
        new ToolTip().SetToolTip(_copyTimes, "Uses another group's times and daily limits for this one");
        presets.Controls.AddRange(new Control[] { clear, allDay, weekends, afterSchool });
        top.Controls.Add(nameRow, 0, 0);
        top.Controls.Add(_copyTimes, 1, 0); // Beside the name: the row of ready-made times is full in a narrow window.

        var limitRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = Px(46), WrapContents = false, BackColor = Theme.CardBg, Padding = PxPad(0, 8, 0, 0) };
        _limitLabel.MinimumSize = PxSize(100, 0);
        limitRow.Controls.Add(_limitLabel);
        SetLimitItems(_limit, Limits, 0);
        _limit.SelectionChanged += (_, _) => { _groupDirty = true; UpdateGroupSummary(); };
        _limit.ItemClicking = i => i == _limit.Count - 1 && AskCustomLimit(_limit, Limits, "school days");
        limitRow.Controls.Add(_limit);
        _limitTip.SetToolTip(_limit, LimitHelp);

        var weekendRow = _weekendRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = Px(42), WrapContents = false, BackColor = Theme.CardBg, Padding = PxPad(0, 4, 0, 0) };
        var weekendLabel = new Label { Text = "Weekends", AutoSize = true, MinimumSize = PxSize(100, 0), Font = Theme.Body, ForeColor = Theme.TextSecondary, Margin = PxPad(0, 8, 8, 0) };
        weekendRow.Controls.Add(weekendLabel);
        SetLimitItems(_weekendLimit, WeekendLimits, SameAsSchoolDays);
        _weekendLimit.SelectionChanged += (_, _) => { _groupDirty = true; UpdateGroupSummary(); };
        _weekendLimit.ItemClicking = i => i == _weekendLimit.Count - 1 && AskCustomLimit(_weekendLimit, WeekendLimits, "Saturdays and Sundays");
        _limitTip.SetToolTip(_weekendLimit, "The most time on Saturdays and Sundays. Same uses the school-day limit.");
        weekendRow.Controls.Add(_weekendLimit);
        // As wide as there is room for, in a narrow window or beside the page's scroll bar.
        foreach (var (row, label, choices) in new[] { (limitRow, _limitLabel, _limit), (weekendRow, weekendLabel, _weekendLimit) })
            row.SizeChanged += (_, _) => choices.Width = Math.Clamp(row.ClientSize.Width - label.Width - label.Margin.Horizontal - choices.Margin.Horizontal, Px(200), Px(490));

        var info = _groupInfo = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = Px(64), FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.CardBg, Padding = PxPad(0, 6, 0, 0) };
        info.Controls.Add(_groupSummary);
        info.Controls.Add(_groupApps);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = Px(44), FlowDirection = FlowDirection.RightToLeft, BackColor = Theme.CardBg, Padding = PxPad(0, 6, 0, 0) };
        var delete = new FlatButton("Delete group", FlatButton.Kind.Danger);
        _saveGroup.Click += async (_, _) => await SaveGroupAsync();
        delete.Click += async (_, _) => await DeleteGroupAsync();
        buttons.Controls.AddRange(new Control[] { _saveGroup, delete, _usedToday });

        var gridHolder = new Panel { Dock = DockStyle.Fill, BackColor = Theme.CardBg, Padding = PxPad(0, 10, 0, 0) };
        gridHolder.Controls.Add(_grid);
        card.Controls.Add(gridHolder);
        card.Controls.Add(info);
        // Docked controls added later sit nearer the bottom, so School days comes out above Weekends.
        card.Controls.Add(limitRow);
        card.Controls.Add(weekendRow);
        card.Controls.Add(buttons);
        card.Controls.Add(presets);
        card.Controls.Add(top);
        // The card's size, not the lines' own: a height set while the card places them would leave the rest where it was.
        card.SizeChanged += (_, _) => FitGroupInfo();

        _grid.Changed += (_, _) => { _groupDirty = true; UpdateGroupSummary(); };
        _groupName.TextChanged += (_, _) => { if (_groupName.Focused) _groupDirty = true; UpdateGroupSummary(); };

        var page = Rows((head, SizeType.AutoSize, 0), (pillRow, SizeType.Absolute, Px(46)), (card, SizeType.Percent, 100));
        // It scrolls on a small screen rather than squashing the chart until its days can't be read.
        page.ScrollUpAndDown();
        page.AutoScrollMinSize = PxSize(0, 600);
        return page;
    }

    private void ShowGroups(List<AppGroup> groups)
    {
        var key = string.Join("|", groups.Select(g => g.Id + ":" + g.Name));
        if (key != _groupsKey)
        {
            _groupsKey = key;
            _groupPills.SuspendLayout();
            foreach (Control c in _groupPills.Controls) c.Dispose();
            _groupPills.Controls.Clear();
            foreach (var g in groups)
            {
                var id = g.Id;
                var pill = new FilterPill(g.Name) { Selected = id == _groupId, Tag = id };
                pill.Click += (_, _) => SelectGroup(id);
                _groupPills.Controls.Add(pill);
            }
            _groupPills.ResumeLayout();
        }
        if (_groupId is null || groups.All(g => g.Id != _groupId))
        {
            _groupDirty = false;
            if (groups.Count > 0) SelectGroup(groups[0].Id);
        }
        else if (!_groupDirty)
        {
            LoadGroup(groups.First(g => g.Id == _groupId));
        }
        _copyTimes.Enabled = groups.Count > 1;
        UpdateGroupSummary();
    }

    private void SelectGroup(string id)
    {
        if (_groupDirty && id == _groupId) return; // Already open, with changes that aren't saved yet.
        if (_groupDirty && id != _groupId &&
            MessageBox.Show(this, "Leave without saving the changes to this group?", "FocusCollie", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        _groupId = id;
        _groupDirty = false;
        foreach (Control c in _groupPills.Controls) if (c is FilterPill p) p.Selected = (string?)p.Tag == id;
        if (_last?.Groups.FirstOrDefault(g => g.Id == id) is { } group) LoadGroup(group);
    }

    private void LoadGroup(AppGroup group)
    {
        if (!_groupName.Focused) _groupName.Text = Core.Words.Tr(group.Name);
        ShowTimes(group);
        UpdateGroupSummary();
    }

    /// <summary>Puts a group's times and daily limits on the page.</summary>
    private void ShowTimes(AppGroup group)
    {
        // One that is always allowed can have older times and limits saved, which don't count.
        _grid.SetWindows(group.AlwaysAllowed ? new() { WeekGrid.AllWeek } : group.Schedule);
        SetLimitItems(_limit, Limits, group.AlwaysAllowed ? 0 : group.DailyLimitMinutes ?? 0);
        SetLimitItems(_weekendLimit, WeekendLimits, group.AlwaysAllowed ? SameAsSchoolDays : group.WeekendLimitMinutes ?? SameAsSchoolDays);
    }

    /// <summary>The other groups, to copy the times and daily limits of one to the open group.</summary>
    private ContextMenuStrip CopyMenu()
    {
        var menu = new ContextMenuStrip { Font = Theme.Body, ShowImageMargin = false };
        MenuRenderer.Apply(menu);
        foreach (var group in (_last?.Groups ?? new List<AppGroup>()).Where(g => g.Id != _groupId))
            menu.Items.Add(group.Name.Replace("&", "&&"), null, (_, _) => CopyTimesFrom(group.Id));
        return menu;
    }

    /// <summary>
    /// Copies another group's saved times and daily limits to the open group. Nothing changes until the parent saves, and
    /// the group keeps its own name, apps and homework choice.
    /// </summary>
    private void CopyTimesFrom(string id)
    {
        if (id == _groupId || _last?.Groups.FirstOrDefault(g => g.Id == id) is not { } from) return;
        _idle.Reset();
        ShowTimes(from);
        _groupDirty = true;
        UpdateGroupSummary();
        ShowMessage(true, $"Times and limits copied from {from.Name}. Press Save changes to keep them.");
    }

    /// <summary>
    /// Fills a limit chooser: the ready-made times, then a last choice that is "Custom…" or, once a time not on the
    /// list is chosen, that time (e.g. "45m"). Clicking the last choice asks for a time.
    /// </summary>
    internal static void SetLimitItems(Segmented chooser, (string Label, int Minutes)[] presets, int minutes)
    {
        var index = Array.FindIndex(presets, l => l.Minutes == minutes);
        var items = presets.Select(l => (l.Label, (object)l.Minutes))
            .Append(index >= 0 || minutes <= 0 ? ("Custom…", (object)(-1)) : (Format.Minutes(minutes), (object)minutes)).ToList();
        chooser.SetItems(items, index >= 0 ? index : minutes > 0 ? items.Count - 1 : 0);
    }

    /// <summary>Asks for a custom limit. Always keeps the chooser's own click from changing the selection.</summary>
    private bool AskCustomLimit(Segmented chooser, (string Label, int Minutes)[] presets, string when)
    {
        var current = chooser.SelectedIndex == chooser.Count - 1 && chooser.SelectedValue is int m && m > 0 ? m : (int?)null;
        var name = _groupName.Text.Trim();
        using var dialog = new LimitDialog(name.Length > 0 ? $"{name} on {when}" : when, current);
        if (dialog.ShowDialog(this) != DialogResult.OK) return true;
        SetLimitItems(chooser, presets, dialog.Minutes);
        _groupDirty = true;
        UpdateGroupSummary();
        return true;
    }

    private static int? ChosenLimit(Segmented chooser) => chooser.SelectedValue is int m && m > 0 ? m : null;

    /// <summary>As tall as its two lines need once they wrap, so neither is cut off; the grid takes what is left.</summary>
    private void FitGroupInfo()
    {
        if (_groupInfo is not { Parent: { } card } info) return;
        foreach (var line in new[] { _groupSummary, _groupApps })
            line.MaximumSize = new Size(Math.Clamp(card.DisplayRectangle.Width - line.Margin.Horizontal, Px(200), Px(640)), 0);
        info.Height = Math.Max(Px(64), info.Padding.Vertical + _groupSummary.PreferredSize.Height + _groupSummary.Margin.Vertical + _groupApps.PreferredSize.Height + _groupApps.Margin.Vertical);
    }

    private void UpdateGroupSummary()
    {
        var windows = _grid.GetWindows();
        _saveGroup.SetText(_groupDirty ? "Save changes" : "Saved");
        _saveGroup.Enabled = _groupDirty;
        _grid.ShowHomework(_last?.Homework is { On: true } homework ? homework.Schedule : null, InHomework);
        _groupSummary.Text = (AllDayNoLimit ? "Allowed all day, every day, with no daily limit."
            : _grid.IsFull ? "Allowed all day, every day, up to the daily limit."
            : windows.Count == 0 ? "Never allowed. Paint some times on the grid, or the apps in this group stay blocked."
            : "Allowed: " + string.Join(" · ", windows.Select(Format.Times)) + ".")
            + (InHomework ? " Works in homework mode too." : " Closes in homework mode.");
        var apps = (_last?.SeenApps ?? new List<SeenApp>()).Where(a => a.GroupId == _groupId && a.Group == Group.Scheduled).Select(a => a.DisplayName)
            .Concat((_last?.Sites ?? new List<SiteSummary>()).Where(s => s.GroupId == _groupId && s.Group == Group.Scheduled).Select(s => s.Name + " website"))
            .Distinct().OrderBy(n => n).ToList();
        _groupApps.Text = apps.Count == 0
            ? $"Nothing in this group yet. On the Apps or Websites page, open an item's menu and pick {(AllDayNoLimit ? "this group" : "this group's times")}."
            : $"{apps.Count} in this group: {string.Join(", ", apps.Take(8))}{(apps.Count > 8 ? ", …" : "")}";
        var weekend = DateTime.Now.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || _last?.SpecialDays.Any(d => d.From <= DateOnly.FromDateTime(DateTime.Today)) == true;
        var limit = weekend && _weekendLimit.SelectedValue is int w && w != SameAsSchoolDays ? (w > 0 ? w : null) : ChosenLimit(_limit);
        var used = _groupId is not null && _last?.UsedToday.TryGetValue(_groupId, out var s) == true ? s / 60 : 0;
        // OneDrive is never closed and has no place on the apps list, so this is where a parent finds that out.
        if (_groupId == AppGroups.UtilitiesId && AllDayNoLimit) _groupApps.Text += (_groupApps.Text[^1] is '.' or '…' ? "" : ".") + " OneDrive is always left open too.";
        FitGroupInfo();
        _usedToday.Text = limit is { } l
            ? $"Used today: {Format.Minutes(used)} of {Format.Minutes(l)}"
            : used > 0 ? $"Used today: {Format.Minutes(used)}" : "";
    }

    /// <summary>What works in homework mode: always-allowed apps, plus any groups allowed for homework.</summary>
    internal static string HomeworkLine(IEnumerable<AppGroup> groups, bool single = false)
    {
        var list = groups.ToList();
        var allowed = list.Where(g => g.InHomework && !g.AlwaysAllowed).Select(g => g.Name).ToList();
        var closed = list.Where(g => g.AlwaysAllowed && !g.InHomework).Select(g => g.Name).ToList();
        if (allowed.Count == 0 && closed.Count == 0) return single ? "Always-allowed apps work" : "Only always-allowed apps work";
        var line = allowed.Count == 0 ? "Always-allowed apps work" : $"Always-allowed apps and {ModeLine.List(allowed)} work";
        return closed.Count == 0 ? line : $"{line}, but not {ModeLine.List(closed)}";
    }

    /// <summary>What normal rules mean right now: "Games are closed until 16:00. Always-allowed apps work."</summary>
    internal static string NormalLine(IReadOnlyList<ClosedGroup> closed)
    {
        if (closed.Count == 0) return "All groups are open at the moment. Blocked apps stay closed.";
        var names = ModeLine.List(closed.Select(c => c.Name).ToList());
        var opens = closed.Where(c => c.OpensAt is not null).Select(c => c.OpensAt!.Value).DefaultIfEmpty().Min();
        var when = closed.All(c => c.OpensAt == opens) && opens != default ? $" {Format.Until(opens)}" : closed.All(c => c.OpensAt is null) ? " for the rest of today" : " for now";
        return $"The {names} {(closed.Count == 1 ? "group is" : "groups are")} closed{when}. Always-allowed apps still work.";
    }

    /// <summary>"Daily limit: 1h on school days, 3h at weekends." or "No daily limit."</summary>
    internal static string LimitSummary(AppGroup g)
    {
        string Text(int? m) => m is { } v ? Format.Minutes(v) : "no limit";
        var school = g.LimitOn(DayOfWeek.Monday);
        var weekend = g.LimitOn(DayOfWeek.Saturday);
        if (school == weekend) return school is null ? "No daily limit." : $"Daily limit: {Text(school)}.";
        return $"Daily limit: {Text(school)} on school days, {Text(weekend)} at weekends.";
    }

    private async Task SaveGroupAsync()
    {
        if (_groupId is null || _last?.Groups.FirstOrDefault(g => g.Id == _groupId) is not { } group) return;
        _idle.Reset();
        var changed = group with
        {
            Name = _groupName.Text.Trim() is var name && name == Core.Words.Tr(group.Name) ? group.Name : name, // "Games" stays "Games" in every language.
            Schedule = _grid.GetWindows(),
            DailyLimitMinutes = ChosenLimit(_limit),
            WeekendLimitMinutes = _weekendLimit.SelectedValue is int w && w != SameAsSchoolDays ? Math.Max(w, 0) : null,
            AlwaysAllowed = AllDayNoLimit,
            AllowInHomework = group.InHomework, // Its own choice on the Homework page, not a part of "all day".
        };
        var response = await SendChecked(new IpcRequest { Command = IpcCommands.SaveGroup, AppGroup = changed, Pin = _pin });
        if (!response.Ok) { ShowMessage(false, response.Error); return; }
        _groupDirty = false;
        if (response.Status is not null) ShowStatus(response.Status);
        ShowMessage(true, changed.AlwaysAllowed
            ? $"{changed.Name} saved. Its apps are allowed all day{(changed.InHomework ? "" : ", except in homework mode")}."
            : $"{changed.Name} times saved. {LimitSummary(changed)}{(changed.InHomework ? " It works in homework mode too." : "")}");
    }

    private async Task AddGroupAsync()
    {
        _idle.Reset();
        var names = (_last?.Groups ?? new List<AppGroup>()).Select(g => g.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        var name = "New group";
        for (var n = 2; names.Contains(name); n++) name = $"New group {n}";
        var response = await SendChecked(new IpcRequest
        {
            Command = IpcCommands.SaveGroup, Pin = _pin,
            AppGroup = new AppGroup { Name = name, Schedule = AppGroups.StarterSchedule() },
        });
        if (!response.Ok) { ShowMessage(false, response.Error); return; }
        _groupDirty = false;
        _groupId = response.GroupId;
        if (response.Status is not null) ShowStatus(response.Status);
        _groupName.Focus();
        _groupName.SelectAll();
        ShowMessage(true, "Group added. Give it a name and its times, then Save.");
    }

    private async Task DeleteGroupAsync()
    {
        if (_groupId is null || _last?.Groups.FirstOrDefault(g => g.Id == _groupId) is not { } group) return;
        var after = group.AlwaysAllowed ? "will stay always allowed" : "will be blocked until you sort them again";
        if (MessageBox.Show(this, $"Delete {group.Name}? Its apps and websites {after}.", "FocusCollie",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        var response = await SendChecked(new IpcRequest { Command = IpcCommands.DeleteGroup, GroupId = group.Id, Pin = _pin });
        if (!response.Ok) { ShowMessage(false, response.Error); return; }
        _groupDirty = false;
        _groupId = null;
        if (response.Status is not null) ShowStatus(response.Status);
        ShowMessage(true, $"{group.Name} deleted.");
    }

    // ---------- Activity ----------

    private Control BuildActivityPage()
    {
        var card = new Card { Padding = new Padding(1) };
        card.Controls.Add(_activity);
        var head = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, BackColor = Theme.WindowBg };
        var title = PageTitle("Activity");
        title.Margin = PxPad(0, 0, 0, 2);
        head.Controls.Add(title);
        var views = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.WindowBg, Margin = PxPad(0, 4, 0, 8) };
        _happenedPill.Click += async (_, _) => { ShowVisits(false); await LoadActivityAsync(); };
        _visitsPill.Click += async (_, _) => { ShowVisits(true); await LoadActivityAsync(); };
        views.Controls.Add(_happenedPill);
        views.Controls.Add(_visitsPill);
        _historySwitch.Controls.Add(_historyOn);
        _historySwitch.Controls.Add(new Label { Text = "Keep this list", AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, Margin = PxPad(4, 5, 0, 0) });
        _historyOn.AccessibleName = "Keep a list of websites visited";
        _historyOn.Toggled += async (_, _) =>
        {
            if (_last is null) return;
            var on = !_last.SiteHistoryOn;
            var delete = !on ? AskToDelete("the list of websites visited") : DialogResult.No;
            if (delete == DialogResult.Cancel || IsLocked) { _historyOn.Checked = !on; return; }
            var saved = await SendAsync(new IpcRequest { Command = IpcCommands.SetSiteHistory, Enabled = on },
                on ? "FocusCollie will list the websites visited." : "Websites visited won't be listed from now on.");
            if (saved && delete == DialogResult.Yes) await SendAsync(new IpcRequest { Command = IpcCommands.DeleteSiteVisits }, "The list is off, and what was kept is deleted.");
            await LoadActivityAsync();
        };
        _historySwitch.Controls.Add(_searchesOn);
        _historySwitch.Controls.Add(new Label { Text = "Search words", AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, Margin = PxPad(4, 5, 0, 0) });
        _searchesOn.AccessibleName = "Keep the words searched for";
        _searchesOn.Toggled += async (_, _) =>
        {
            if (_last is null) return;
            var on = !_last.SearchWordsOn;
            var delete = !on ? AskToDelete("the search words") : DialogResult.No;
            if (delete == DialogResult.Cancel || IsLocked) { _searchesOn.Checked = !on; return; }
            var saved = await SendAsync(new IpcRequest { Command = IpcCommands.SetSearchWords, Enabled = on },
                on ? "Words searched for on Google, Bing and YouTube will be listed too." : "Words searched for won't be listed from now on.");
            if (saved && delete == DialogResult.Yes) await SendAsync(new IpcRequest { Command = IpcCommands.DeleteSiteVisits, OnlySearches = true }, "Search words are off, and what was kept is deleted.");
            await LoadActivityAsync();
        };
        views.Controls.Add(_historySwitch);
        head.Controls.Add(views);
        head.Controls.Add(_activitySummary);
        SetActivityFilters(0);
        _activity.UndoClicked += async (_, entry) => await UndoAsync(entry);
        _activity.CanOpen = entry => _last is { } status && ActivityPlaces.For(entry, status).Count > 0;
        _activity.EntryClicked += (_, e) => OpenSetting(e.Entry, e.At);
        _activityFilter.Margin = PxPad(0, 10, 0, 10);
        _activityFilter.SelectionChanged += async (_, _) =>
        {
            _activity.Filter = (ActivityFilter)_activityFilter.SelectedValue!;
            await MarkAlertsSeenAsync();
            await MarkChangesSeenAsync();
        };
        head.Controls.Add(_activityFilter);
        head.SizeChanged += (_, _) =>
        {
            _activityFilter.Width = Math.Clamp(head.ClientSize.Width - Px(2), Px(420), Px(720)); // Narrow windows too.
            for (var shorter = 0; shorter <= 2; shorter++)
            {
                SetActivityFilters(shorter);
                if (_activityFilter.NeededWidth <= _activityFilter.Width) break;
            }
        };
        // The row's height is worked out before the words wrap, so without another look the filter's bottom edge is cut off.
        _activitySummary.SizeChanged += (_, _) => { if (IsHandleCreated) BeginInvoke(() => head.Parent?.PerformLayout(head, nameof(Bounds))); };
        _activitySummary.Text = "Apps that were closed, requests for more time, what you allowed, and who signed in or locked the screen. Kept on this PC for 30 days.";

        var foot = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Theme.WindowBg, Margin = Padding.Empty };
        foot.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foot.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _reportHint.Anchor = AnchorStyles.Left;
        foot.Controls.Add(_reportHint, 0, 0);
        _reportButton.Anchor = AnchorStyles.Right;
        _reportButton.Click += async (_, _) => await SendReportAsync();
        foot.Controls.Add(_reportButton, 1, 0);
        return Rows((head, SizeType.AutoSize, 0), (card, SizeType.Percent, 100), (foot, SizeType.Absolute, Px(52)));
    }

    private readonly Segmented _activityFilter = new() { Width = Px(720), FitWords = true };

    /// <param name="shorter">0 for all the words, 1 for a shorter last but one, 2 for shorter ones wherever they can be.</param>
    private void SetActivityFilters(int shorter) => _activityFilter.SetItems(new (string, object)[]
    {
        ("All", ActivityFilter.All), ("To check", ActivityFilter.ToCheck), (shorter > 1 ? "Apps" : "Apps closed", ActivityFilter.Closed),
        (shorter > 1 ? "Sites" : "Sites closed", ActivityFilter.SitesClosed), ("Requests", ActivityFilter.Requests), ("Settings", ActivityFilter.Settings),
        (shorter > 0 ? "Changes" : "Changed by FocusCollie", ActivityFilter.Changed), ("Sign-ins", ActivityFilter.SignIns),
    }, _activityFilter.SelectedValue is ActivityFilter chosen ? (int)chosen : 0);
    private readonly FilterPill _happenedPill = new("What happened") { Selected = true };
    private readonly FilterPill _visitsPill = new("Websites visited");

    /// <summary>Switches the Activity page between what happened and the websites visited.</summary>
    private void ShowVisits(bool visits)
    {
        _showVisits = visits;
        _happenedPill.Selected = !visits;
        _visitsPill.Selected = visits;
        _historySwitch.Visible = visits;
        _activityFilter.Visible = !visits;
    }

    /// <summary>Opens the Activity page showing only one kind of entry (the Now page's "things to check" link).</summary>
    private void ShowActivity(ActivityFilter filter)
    {
        ShowVisits(false);
        _activityFilter.Select((int)filter);
        _activity.Filter = filter;
        ShowPage("activity");
    }

    private const string ReportQuestion = "Did FocusCollie close something this PC needs?";
    private readonly Label _reportHint = Theme.Label(ReportQuestion, Theme.Body, Theme.TextSecondary);
    private readonly FlatButton _reportButton = new("Send a report…");

    private async Task SendReportAsync()
    {
        _idle.Reset();
        _reportButton.SetBusy("Making the report…");
        _reportHint.Text = "Checking each program that was closed. This can take a minute.";
        var made = await SendChecked(new IpcRequest { Command = IpcCommands.MakeReport, Pin = _pin });
        if (IsDisposed) return;
        _reportButton.SetBusy(null);
        _reportHint.Text = ReportQuestion;
        if (IsLocked) return;
        if (!made.Ok || made.Report is null) { ShowMessage(false, made.Error ?? "The report couldn't be made."); return; }
        using var dialog = new ReportDialog(made.Report, _pin);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        ShowMessage(true, "Report sent. Thank you.");
        await LoadActivityAsync();
    }

    private bool _showVisits;
    private readonly ToggleSwitch _historyOn = new() { Margin = PxPad(12, 2, 0, 0) };
    private readonly ToggleSwitch _searchesOn = new() { Margin = PxPad(12, 2, 0, 0) };
    private readonly FlowLayoutPanel _historySwitch = new() { AutoSize = true, WrapContents = false, BackColor = Theme.WindowBg, Margin = Padding.Empty, Visible = false };

    private async Task LoadVisitsAsync()
    {
        var response = await SendChecked(new IpcRequest { Command = IpcCommands.SiteVisits, Pin = _pin });
        if (!response.Ok || response.SiteVisits is null || !_showVisits) return;
        _activity.Filter = ActivityFilter.All;
        _activity.SetEntries(response.SiteVisits.Select(v => v.Search is { } words
                ? new ActivityEntry(v.At, ActivityType.Searched, $"\u201C{words}\u201D", $"Searched on {v.Name}")
                : new ActivityEntry(v.At, ActivityType.Visited, v.Name, v.HowLong())).ToList(), "No websites yet",
            $"Websites opened in {Browsers.Named} show here, private windows included. Other browsers don't.");
        _activitySummary.Text = (_last?.SearchWordsOn == true ? "Names and search words only, never the pages." : "Names only, never the pages or searches.") + $" Kept on this PC for 30 days. Works in {Browsers.Named}.";
    }

    /// <summary>When keeping something is turned off: should what was kept so far go too? Cancel leaves it on.</summary>
    private DialogResult AskToDelete(string what) => MessageBox.Show(this,
        $"Delete {what} kept so far as well?\n\nIf you choose No, what was kept stays for up to 30 days.",
        "Websites visited", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);

    private bool _askingAboutHistory;

    /// <summary>Says once that the websites visited are listed, because that is on unless a parent turns it off.</summary>
    private async Task TellAboutHistoryAsync()
    {
        if (_askingAboutHistory || IsLocked) return;
        _askingAboutHistory = true;
        var keep = MessageBox.Show(this,
            "FocusCollie keeps a list of the websites visited on this PC, for you to look at on the Activity page.\n\n" +
            "It keeps the websites' names only, never the pages or searches. The list stays on this PC and goes back 30 days. " +
            "Your child can see that it's on, in FocusCollie's menu by the clock.\n\nKeep the list on?",
            "Websites visited", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
        // If the panel locked in the meantime, the answer isn't saved, and the question comes back once it's unlocked.
        if (!IsLocked)
            await SendAsync(new IpcRequest { Command = IpcCommands.SetSiteHistory, Enabled = keep },
                keep ? "The websites visited are on the Activity page." : "Websites visited won't be listed.");
        _askingAboutHistory = false;
    }

    private List<ActivityEntry> _activityEntries = new();
    private DateTimeOffset _alertsSeenSent = DateTimeOffset.MinValue;

    /// <summary>Once the parent has the things to check in front of them, the Now page stops counting those (they stay here).</summary>
    private async Task MarkAlertsSeenAsync()
    {
        // Only while the parent is using this window with the list in front of them: Activity reloads every few
        // seconds, and an open window nobody is looking at shouldn't clear new alerts.
        if (_activityFilter.SelectedValue is not ActivityFilter.ToCheck || _showVisits || !Visible || IsLocked ||
            ActiveForm != this || WindowState == FormWindowState.Minimized || !_pages["activity"].Visible) return;
        var newest = _activityEntries.Where(e => ActivityList.Matches(ActivityFilter.ToCheck, e)).Select(e => e.At).DefaultIfEmpty().Max();
        if (newest == default || newest <= _alertsSeenSent) return;
        var response = await SendChecked(new IpcRequest { Command = IpcCommands.AlertsSeen, Pin = _pin, SeenUpTo = newest });
        if (response.Ok) _alertsSeenSent = newest; // One that failed is sent again at the next reload.
        if (response.Ok && response.Status is { } status) ShowStatus(status);
    }

    private DateTimeOffset _changesSeenSent = DateTimeOffset.MinValue;

    /// <summary>The same for what FocusGuard changed by itself.</summary>
    private async Task MarkChangesSeenAsync()
    {
        if (_activityFilter.SelectedValue is not ActivityFilter.Changed || _showVisits || !Visible || IsLocked ||
            ActiveForm != this || WindowState == FormWindowState.Minimized || !_pages["activity"].Visible) return;
        var newest = _activityEntries.Where(OwnChanges.IsOne).Select(e => e.At).DefaultIfEmpty().Max();
        if (newest == default || newest <= _changesSeenSent) return;
        var response = await SendChecked(new IpcRequest { Command = IpcCommands.ChangesSeen, Pin = _pin, SeenUpTo = newest });
        if (response.Ok) _changesSeenSent = newest; // One that failed is sent again at the next reload.
        if (response.Ok && response.Status is { } status) ShowStatus(status);
    }

    /// <summary>Goes to the setting behind an Activity entry, or asks which one when there are more.</summary>
    private void OpenSetting(ActivityEntry entry, Point at)
    {
        if (_last is not { } status) return;
        var places = ActivityPlaces.For(entry, status);
        if (places.Count == 1) { GoTo(places[0]); return; }
        if (places.Count == 0) return;
        var menu = new ContextMenuStrip { Font = Theme.Body, ShowImageMargin = false };
        MenuRenderer.Apply(menu);
        foreach (var place in places) menu.Items.Add(place.Label.Replace("&", "&&"), null, (_, _) => GoTo(place));
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(_activity, at);
    }

    private void GoTo(SettingPlace place)
    {
        if (IsLocked) return; // The panel locked itself while the menu was open.
        switch (place.Page)
        {
            case SettingPage.App: ShowPage("apps"); _apps.Find(place.Target!); break;
            case SettingPage.Website: ShowPage("websites"); _websites.Find(place.Target!); break;
            case SettingPage.GroupTimes: ShowPage("schedule"); SelectGroup(place.Target!); break;
            case SettingPage.Homework: ShowPage("homework"); break;
            case SettingPage.AccountHours: ShowPage("pctime"); break;
            case SettingPage.WebsiteTime: ShowPage("sitetime"); break;
            case SettingPage.Phones: ShowPage("phones"); break;
        }
    }

    private async Task UndoAsync(ActivityEntry entry)
    {
        var response = await SendChecked(new IpcRequest { Command = IpcCommands.UndoChange, Pin = _pin, RuleId = entry.RuleId });
        if (response.Status is { } status) ShowStatus(status);
        ShowMessage(response.Ok, response.Ok ? response.Said ?? "Undone." : response.Error ?? "That didn't work. Try again.");
        await LoadActivityAsync();
    }

    private async Task LoadActivityAsync()
    {
        _activityLoaded = DateTime.Now;
        if (_showVisits)
        {
            await LoadVisitsAsync();
            return;
        }
        var response = await SendChecked(new IpcRequest { Command = IpcCommands.Activity, Pin = _pin });
        if (!response.Ok || response.Activity is null || _showVisits) return;
        var entries = response.Activity;
        _activity.Filter = (ActivityFilter)_activityFilter.SelectedValue!;
        _activity.SetEntries(entries);
        _activityEntries = entries;
        await MarkAlertsSeenAsync();
        await MarkChangesSeenAsync();
        var today = entries.Where(a => a.At.LocalDateTime.Date == DateTime.Today).ToList();
        int Count(ActivityType t) => today.Count(a => a.Kind == t);
        _activitySummary.Text = today.Count == 0
            ? "Nothing yet today. Kept on this PC for 30 days."
            : $"Today: {Count(ActivityType.Blocked)} closed · {Count(ActivityType.Asked)} request{(Count(ActivityType.Asked) == 1 ? "" : "s")} for more time · {Count(ActivityType.Allowed)} allowed · {Count(ActivityType.Declined)} declined{(Count(ActivityType.LimitReached) > 0 ? $" · {Count(ActivityType.LimitReached)} daily limit reached" : "")}. Kept on this PC for 30 days.";
    }

    /// <summary>What to say after the running programs were checked.</summary>
    private static string LeftOpen(int? count) => count switch
    {
        null => "",
        0 => " Every running program is known or sorted.",
        1 => " 1 unknown program was left open. Sort it under Unsorted on the Apps page.",
        _ => $" {count} unknown programs were left open. Sort them under Unsorted on the Apps page.",
    };

    private readonly ComboBox _language = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = Px(190), Font = Theme.Body, Anchor = AnchorStyles.Right, AccessibleName = "Language" };

    /// <summary>The parent chose another language, so the panel has to be made again: its words are put in when it is made.</summary>
    public event EventHandler<StatusInfo>? LanguageChosen;
    /// <summary>The PIN this was opened with, to open it again in another language.</summary>
    internal string OpenedWith => _pin;
    internal string Page => _page;
    internal void OpenPage(string page) => ShowPage(page);
    internal bool HasUnsaved => _groupDirty || _homeworkPage.HasUnsaved || _pcTime.HasUnsaved || _rewards.HasUnsaved;

    private void ShowLanguage(StatusInfo status)
    {
        if (!_language.DroppedDown) _language.SelectedIndex = Core.Words.Languages.ToList().FindIndex(l => l.Key == status.Language) + 1;
    }

    private async Task ChooseLanguageAsync()
    {
        var chosen = _language.SelectedIndex <= 0 ? null : Core.Words.Languages[_language.SelectedIndex - 1].Key;
        if (_last is not { } status || chosen == status.Language) return;
        if (HasUnsaved)
        {
            ShowLanguage(status);
            ShowMessage(false, _groupDirty ? "You changed the times of a group and haven’t saved them. Save them first." : "You have changes that aren’t saved yet. Save them first.");
            return;
        }
        if (await SendAsync(new IpcRequest { Command = IpcCommands.SetLanguage, Language = chosen }, "The language is changed.")) LanguageChosen?.Invoke(this, _last!);
        else ShowLanguage(_last!);
    }

    private void ShowClosingNotice(StatusInfo status) => _closingNotice.Select(ClosingNotice.Choices.ToList().IndexOf(status.ClosingNotice));

    private async Task<bool> SendAsync(IpcRequest request, string successMessage)
    {
        _idle.Reset();
        UseWaitCursor = true;
        var response = await SendChecked(request with { Pin = _pin });
        UseWaitCursor = false;
        ShowMessage(response.Ok, response.Ok ? successMessage + LeftOpen(response.LeftOpen) : response.Error);
        if (response.Ok && response.Status is not null) ShowStatus(response.Status);
        return response.Ok;
    }

    private void ShowMessage(bool ok, string? text) => ShowMessage(ok, text, seconds: 6);

    private void ShowMessage(bool ok, string? text, int seconds)
    {
        _toastTimer.Interval = seconds * 1000;
        _toast.ForeColor = ok ? Theme.Ok : Theme.Stop;
        _toast.Text = text;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    // ---------- Small controls used only here ----------

    private sealed class NavItem : DrawnControl
    {
        private bool _selected;
        private int _badge;

        public NavItem(string key, string glyph, string text)
        {
            Key = key;
            Glyph = glyph;
            Text = text;
            Size = PxSize(180, 44);
            Margin = PxPad(0, 0, 0, 4);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        }

        public string Key { get; }
        public string Glyph { get; }
        public bool Selected { get => _selected; set { _selected = value; Invalidate(); } }
        public int Badge { get => _badge; set { if (_badge != value) { _badge = value; Invalidate(); } } }
        private bool _hover;
        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Accent);
            if (_selected || _hover)
            {
                using var path = Theme.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), Height / 2);
                using var b = new SolidBrush(Color.FromArgb(_selected ? 48 : 22, 255, 255, 255));
                g.FillPath(b, path);
            }
            var fore = _selected ? Color.White : Color.FromArgb(225, 245, 242);
            using var icon = Theme.Icon(13f);
            TextRenderer.DrawText(g, Glyph, icon, new Rectangle(Px(14), 0, Px(28), Height), fore, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
            // Room for the badge only when there is one; a label too long for one line wraps onto two rather than being cut.
            var badgeSize = Px(22);
            var textWidth = Width - (_badge > 0 ? Px(64) + badgeSize : Px(52));
            // A long label isn't bold, and is a little smaller if that keeps it on one line.
            using var bold = new Font(Theme.Nav, FontStyle.Bold);
            using var smaller = new Font(Theme.Nav.FontFamily, Theme.Nav.SizeInPoints * 0.92f);
            using var smallest = new Font(Theme.Nav.FontFamily, Theme.Nav.SizeInPoints * 0.84f);
            bool Fits(Font f) => TextRenderer.MeasureText(g, Text, f, Size.Empty, TextFormatFlags.NoPadding).Width <= textWidth;
            var font = _selected && Fits(bold) ? bold : Fits(Theme.Nav) ? Theme.Nav : Fits(smaller) ? smaller : Fits(smallest) ? smallest : Theme.Nav;
            var flags = TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding;
            var size = TextRenderer.MeasureText(g, Text, font, new Size(textWidth, Height), flags);
            var top = Math.Max(0, (Height - size.Height) / 2);
            TextRenderer.DrawText(g, Text, font, new Rectangle(Px(48), top, textWidth, Height - top), fore, flags);
            if (_badge > 0)
            {
                // A round badge the same distance from the pill's right end as the icon is from its left, at any display scaling.
                var r = new Rectangle(Width - badgeSize - Px(14), (Height - badgeSize) / 2, badgeSize, badgeSize);
                using var b = new SolidBrush(Color.White);
                g.FillEllipse(b, r);
                TextRenderer.DrawText(g, _badge > 9 ? "9+" : _badge.ToString(), Theme.BodyBold, r, Theme.Accent,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            }
        }
    }

    private sealed class Tile : DrawnControl
    {
        private bool _hover;

        public Tile(string glyph, string title, string hint)
        {
            Glyph = glyph;
            Text = title;
            Hint = hint;
            Dock = DockStyle.Fill;
            Margin = PxPad(4);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        public string Glyph { get; }
        public string Hint { get; set; }
        public bool Selected { get; set; }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.CardBg);
            using (var path = Theme.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), Px(8)))
            using (var fill = new SolidBrush(Selected ? Theme.AccentLight : _hover ? Theme.WindowBg : Color.White))
            using (var pen = new Pen(Selected || _hover ? Theme.Accent : Theme.Border, Selected ? 2 : 1))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }
            using var icon = Theme.Icon(20f);
            TextRenderer.DrawText(g, Glyph, icon, new Rectangle(0, Px(10), Width, Px(34)), Theme.Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, Text, Theme.BodyBold, new Rectangle(0, Px(48), Width, Px(24)), Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, Hint, Theme.Hint, new Rectangle(Px(4), Px(72), Width - Px(8), Px(22)), Theme.TextSecondary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    internal sealed class FilterPill : DrawnControl
    {
        private bool _selected;

        public FilterPill(string text)
        {
            Text = text;
            Height = Px(32);
            Margin = PxPad(0, 0, 8, 0);
            Cursor = Cursors.Hand;
            Font = Theme.Body;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            Resize();
        }

        public bool Selected { get => _selected; set { _selected = value; Invalidate(); } }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Resize(); Invalidate(); }

        // The space beside the text and after the pill: as designed, for a narrow window, and for a narrow window with long words.
        // Last in smaller letters too.
        private static readonly (int Beside, int After)[] Spaces = { (32, 8), (18, 5), (8, 4), (8, 4) };
        private static Font FontFor(int space) => space == 3 ? Theme.Hint : Theme.Body;
        private int _space;

        /// <summary>Gives a row of pills less space beside their words when it is too narrow for them.</summary>
        public static void Fit(IReadOnlyCollection<FilterPill> row, int room, int other = 0)
        {
            int Needed(int space) => row.Sum(p => TextRenderer.MeasureText(p.Text, FontFor(space)).Width + Px(Spaces[space].Beside) + Px(Spaces[space].After));
            var space = Needed(0) + other <= room ? 0 : Needed(1) <= room ? 1 : Needed(2) <= room ? 2 : 3;
            foreach (var pill in row)
            {
                if (pill._space == space) continue;
                pill._space = space;
                pill.Margin = PxPad(0, 0, Spaces[space].After, 0);
                pill.Resize();
                pill.Invalidate();
            }
        }

        private new void Resize() => Width = TextRenderer.MeasureText(Text, FontFor(_space)).Width + Px(Spaces[_space].Beside);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.WindowBg);
            using var path = Theme.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), (Height - 1) / 2);
            using var fill = new SolidBrush(_selected ? Theme.Accent : Color.White);
            using var pen = new Pen(_selected ? Theme.Accent : Theme.Border);
            g.FillPath(fill, path);
            g.DrawPath(pen, path);
            TextRenderer.DrawText(g, Text, FontFor(_space), ClientRectangle, _selected ? Color.White : Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    internal sealed class RadioCard : DrawnControl
    {
        private bool _checked;

        public RadioCard(string title, string hint)
        {
            Text = title;
            Hint = hint;
            Margin = PxPad(0, 0, 10, 0);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        public string Hint { get; }
        public bool Checked { get => _checked; set { _checked = value; Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.CardBg);
            using (var path = Theme.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), Px(8)))
            using (var fill = new SolidBrush(_checked ? Theme.AccentLight : Color.White))
            using (var pen = new Pen(_checked ? Theme.Accent : Theme.Border, _checked ? 2 : 1))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }
            using (var ring = new Pen(_checked ? Theme.Accent : Theme.TextSecondary, Px(2))) g.DrawEllipse(ring, Px(14), Px(16), Px(18), Px(18));
            if (_checked) using (var dot = new SolidBrush(Theme.Accent)) g.FillEllipse(dot, Px(19), Px(21), Px(8), Px(8));
            TextRenderer.DrawText(g, Text, Theme.BodyBold, new Rectangle(Px(42), Px(12), Width - Px(50), Px(26)), Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, Hint, Theme.Hint, new Rectangle(Px(42), Px(38), Width - Px(50), Height - Px(44)), Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.WordBreak);
        }
    }

    private sealed class RequestRow : Panel
    {
        /// <param name="isSite">It is about one website, whose front page can be looked at first.</param>
        public RequestRow(TimeRequest r, string path, bool isSite = false)
        {
            Height = Px(52);
            BackColor = Theme.CardBg;
            Margin = PxPad(0, 0, 0, 2);
            var allow = new FlatButton("Allow", FlatButton.Kind.Primary);
            var decline = new FlatButton("Not now");
            allow.Click += (_, _) => Allow?.Invoke(this, EventArgs.Empty);
            TimeButton.Click += (_, _) => ChangeTime?.Invoke(this, EventArgs.Empty);
            decline.Click += (_, _) => Decline?.Invoke(this, EventArgs.Empty);
            var pic = new PictureBox { Size = PxSize(32, 32), Location = PxPoint(4, 10) };
            pic.Paint += (_, e) => e.Graphics.DrawImage(AppIcons.Soon(path, r.ItemName, pic), pic.ClientRectangle);
            var name = Theme.Label(r.ItemName, Theme.BodyBold);
            name.Location = PxPoint(48, 15);
            var detail = Theme.Label($"{r.Minutes} min · asked {r.At.ToLocalTime():HH:mm}", Theme.Body, Theme.TextSecondary);
            var nameSize = name.PreferredSize;
            var dot = Theme.Label(" · ", Theme.Body, Theme.TextSecondary);
            (name.AutoSize, name.AutoEllipsis) = (false, true);
            var see = new LinkLabel { Text = "See the page", AutoSize = true, Visible = isSite, Font = Theme.Body, LinkColor = Theme.Accent, ActiveLinkColor = Theme.AccentDark, BackColor = Theme.CardBg, AccessibleName = $"See the front page of {r.ItemName}" };
            see.LinkClicked += (_, _) => See?.Invoke(this, EventArgs.Empty);
            Controls.AddRange(new Control[] { pic, name, dot, detail, see, allow, TimeButton, decline });
            Layout += (_, _) =>
            {
                // Across first: the buttons sit at the right, and a long name is cut short, never the time or the buttons.
                decline.Left = Width - decline.Width - Px(4);
                TimeButton.Left = decline.Left - TimeButton.Width - Px(8);
                allow.Left = TimeButton.Left - allow.Width - Px(8);
                var room = allow.Left - Px(8) - name.Left;
                // The time goes under a name that would be cut beside it.
                var under = !isSite && nameSize.Width + dot.Width + detail.Width > room;
                dot.Visible = !isSite && !under;
                name.Size = new Size(Math.Clamp(isSite || under ? room : room - dot.Width - detail.Width, Math.Min(Px(40), nameSize.Width), nameSize.Width), nameSize.Height);
                if (!isSite)
                {
                    name.Top = under ? Px(5) : Px(15);
                    dot.Location = new Point(name.Right, Px(15));
                    detail.Location = under ? new Point(name.Left, Px(26)) : new Point(dot.Right, Px(15));
                    decline.Top = TimeButton.Top = allow.Top = Px(9);
                    return;
                }
                // A website has its page to see as well, so the time goes on a second line.
                name.Top = Px(10);
                detail.Location = new Point(Px(48), name.Bottom + Px(2));
                see.Location = detail.Width + Px(4) + see.Width <= room ? new Point(detail.Right + Px(4), detail.Top) : new Point(Px(48), detail.Bottom + Px(3));
                // The height is settled before anything is centred in it, as a size asked for inside Layout isn't laid out again.
                var height = Math.Max(Px(64), see.Bottom + Px(11));
                if (Height != height) Height = height;
                var top = (height - decline.Height) / 2;
                decline.Top = TimeButton.Top = allow.Top = top;
                pic.Top = (height - pic.Height) / 2;
            };
            Paint += (_, e) => { using var pen = new Pen(Theme.Border); e.Graphics.DrawLine(pen, 0, Height - 1, Width, Height - 1); };
        }

        public FlatButton TimeButton { get; } = new("Change time");
        public event EventHandler? Allow;
        public event EventHandler? ChangeTime;
        public event EventHandler? Decline;
        public event EventHandler? See;
    }

    /// <summary>A website that was looked up, looks fine and is blocked: "Allow it?"</summary>
    private sealed class SiteQuestionRow : Panel
    {
        public SiteQuestionRow(SiteQuestion q)
        {
            Height = Px(64);
            BackColor = Theme.CardBg;
            Margin = PxPad(0, 0, 0, 2);
            var allow = new FlatButton(q.GroupName is { } times ? $"Allow at {times} times" : "Allow", FlatButton.Kind.Primary);
            var keep = new FlatButton("Keep it blocked");
            allow.Click += (_, _) => Allow?.Invoke(this, EventArgs.Empty);
            keep.Click += (_, _) => Keep?.Invoke(this, EventArgs.Empty);
            var icon = new GlyphBadge(32) { Location = PxPoint(4, 16) };
            icon.Set(Theme.Glyph.Globe, Theme.Accent, Theme.AccentLight);
            var name = new Label { Text = $"Allow {q.Site}?", Font = Theme.BodyBold, ForeColor = Theme.Text, AutoSize = false, AutoEllipsis = true, UseMnemonic = false, Location = PxPoint(48, 10), Height = Px(22) };
            var about = new Label { Text = q.About, Font = Theme.Body, ForeColor = Theme.TextSecondary, AutoSize = true, UseMnemonic = false, Location = PxPoint(48, 32) };
            var see = new LinkLabel { Text = "See the page", AutoSize = true, Font = Theme.Body, LinkColor = Theme.Accent, ActiveLinkColor = Theme.AccentDark, BackColor = Theme.CardBg, AccessibleName = $"See the front page of {q.Site}" };
            see.LinkClicked += (_, _) => See?.Invoke(this, EventArgs.Empty);
            Controls.AddRange(new Control[] { icon, name, about, see, allow, keep });
            Layout += (_, _) =>
            {
                keep.Location = new Point(Width - keep.Width - Px(4), (Height - keep.Height) / 2);
                allow.Location = new Point(keep.Left - allow.Width - Px(8), keep.Top);
                icon.Top = (Height - icon.Height) / 2;
                // The name gets the whole line, because it is what the parent is deciding about.
                var room = Math.Max(Px(60), allow.Left - Px(56));
                name.Width = room;
                about.MaximumSize = new Size(room, 0);
                var beside = about.Right + Px(4) + see.Width <= Px(48) + room;
                see.Location = beside ? new Point(about.Right + Px(4), about.Top) : new Point(Px(48), about.Bottom + Px(3));
                Height = Math.Max(Px(64), see.Bottom + Px(11));
            };
            Paint += (_, e) => { using var pen = new Pen(Theme.Border); e.Graphics.DrawLine(pen, 0, Height - 1, Width, Height - 1); };
        }

        public event EventHandler? Allow;
        public event EventHandler? Keep;
        public event EventHandler? See;
    }

    /// <summary>Several apps asked for in one go, each with a tick so the parent can leave some out.</summary>
    private sealed class AskRow : Panel
    {
        private readonly List<(CheckBox Tick, TimeRequest Request)> _ticks = new();

        public AskRow(Ask ask, bool listed, LeftOut leftOut)
        {
            var lineHeight = Px(28);
            Height = Px(52) + (listed ? ask.Items.Count * lineHeight + Px(8) : 0);
            BackColor = Theme.CardBg;
            Margin = PxPad(0, 0, 0, 2);
            var allow = new FlatButton(listed ? "Allow ticked" : "Review", FlatButton.Kind.Primary);
            allow.Click += (_, _) => (listed ? Allow : Review)?.Invoke(this, EventArgs.Empty);
            TimeButton.Visible = listed;
            TimeButton.Click += (_, _) => ChangeTime?.Invoke(this, EventArgs.Empty);
            var decline = new FlatButton("Not now") { Visible = listed };
            decline.Click += (_, _) => Decline?.Invoke(this, EventArgs.Empty);
            var name = Theme.Label(ask.What, Theme.BodyBold);
            name.Location = PxPoint(8, 15);
            var detail = Theme.Label($"{ask.Minutes} min · asked {ask.At.ToLocalTime():HH:mm}", Theme.Body, Theme.TextSecondary);
            var dot = Theme.Label(" · ", Theme.Body, Theme.TextSecondary);
            Controls.AddRange(new Control[] { name, dot, detail, allow, TimeButton, decline });
            if (listed)
                foreach (var r in ask.Items)
                {
                    var tick = new CheckBox
                    {
                        Text = r.ItemName.Replace("&", "&&"), Checked = !leftOut.Has(r.RuleId), AutoSize = false, AutoEllipsis = true, Font = Theme.Body,
                        ForeColor = Theme.Text, Location = new Point(Px(12), Px(50) + _ticks.Count * lineHeight), Height = lineHeight, Cursor = Cursors.Hand,
                    };
                    tick.CheckedChanged += (_, _) => leftOut.Set(r.RuleId, !tick.Checked);
                    _ticks.Add((tick, r));
                    Controls.Add(tick);
                }
            Layout += (_, _) =>
            {
                decline.Location = new Point(Width - decline.Width - Px(4), Px(9));
                TimeButton.Location = new Point(decline.Left - TimeButton.Width - Px(8), Px(9));
                allow.Location = new Point((listed ? TimeButton.Left - Px(8) : Width - Px(4)) - allow.Width, Px(9));
                var under = name.Right + dot.Width + detail.Width > allow.Left - Px(8);
                dot.Visible = !under;
                name.Top = under ? Px(5) : Px(15);
                dot.Location = new Point(name.Right, Px(15));
                detail.Location = under ? new Point(name.Left, Px(26)) : new Point(dot.Right, Px(15));
                foreach (var (tick, _) in _ticks) tick.Width = Width - Px(24);
            };
            Paint += (_, e) => { using var pen = new Pen(Theme.Border); e.Graphics.DrawLine(pen, 0, Height - 1, Width, Height - 1); };
        }

        /// <summary>What is ticked, and what isn't.</summary>
        public (List<TimeRequest> Yes, List<TimeRequest> No) Choice() =>
            (_ticks.Where(t => t.Tick.Checked).Select(t => t.Request).ToList(), _ticks.Where(t => !t.Tick.Checked).Select(t => t.Request).ToList());

        public FlatButton TimeButton { get; } = new("Change time");
        public event EventHandler? Allow;
        public event EventHandler? ChangeTime;
        public event EventHandler? Decline;
        public event EventHandler? Review;
    }

    /// <summary>For the id of one app on no list ("*unlisted*:game.exe"), that app as seen on this PC.</summary>
    private SeenApp? SeenUnlisted(string? ruleId)
    {
        if (ruleId is null || !ruleId.StartsWith(RuleEngine.UnlistedRuleId + ":", StringComparison.Ordinal)) return null;
        var exe = ruleId[(RuleEngine.UnlistedRuleId.Length + 1)..];
        return _allSeen.Where(a => string.Equals(a.ExeName, exe, StringComparison.OrdinalIgnoreCase)).OrderByDescending(a => a.LastSeen).FirstOrDefault();
    }

    private string? UnlistedName(string? ruleId) =>
        SeenUnlisted(ruleId) is { } app ? (app.DisplayName is { Length: > 0 } d ? d : Path.GetFileNameWithoutExtension(app.ExeName))
        : ruleId is not null && ruleId.StartsWith(RuleEngine.UnlistedRuleId + ":", StringComparison.Ordinal) ? Path.GetFileNameWithoutExtension(ruleId[(RuleEngine.UnlistedRuleId.Length + 1)..])
        : null;

}

/// <summary>
/// Notices when nobody has used a window (keys, clicks, the mouse wheel or moving the mouse over it) for
/// <see cref="ParentForm.IdleLimit"/>, counting the dialogs it owns as part of it.
/// </summary>
internal sealed class IdleWatch : IMessageFilter, IDisposable
{
    private const int WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104, WM_MOUSEMOVE = 0x200, WM_LBUTTONDOWN = 0x201,
        WM_RBUTTONDOWN = 0x204, WM_MBUTTONDOWN = 0x207, WM_MOUSEWHEEL = 0x20A, WM_NCMOUSEMOVE = 0xA0, WM_NCLBUTTONDOWN = 0xA1;

    private readonly Form _form;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 10_000 };
    private long _lastInput = Environment.TickCount64;
    private Point _lastPointer = Cursor.Position;

    public event EventHandler? TimedOut;

    public IdleWatch(Form form)
    {
        _form = form;
        Application.AddMessageFilter(this);
        _timer.Tick += (_, _) =>
        {
            if (Environment.TickCount64 - _lastInput >= (long)ParentForm.IdleLimit.TotalMilliseconds) TimedOut?.Invoke(this, EventArgs.Empty);
        };
        _timer.Start();
    }

    public void Reset() => _lastInput = Environment.TickCount64;

    public bool PreFilterMessage(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_KEYDOWN or WM_SYSKEYDOWN or WM_MOUSEMOVE or WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN
                or WM_MOUSEWHEEL or WM_NCMOUSEMOVE or WM_NCLBUTTONDOWN:
                if (!BelongsToForm(m.HWnd)) break;
                // Windows also sends a mouse move when the window under a still pointer changes (the panel redraws
                // with each status), so only a pointer that really moved counts.
                if (m.Msg is WM_MOUSEMOVE or WM_NCMOUSEMOVE)
                {
                    var at = Cursor.Position;
                    if (at == _lastPointer) break;
                    _lastPointer = at;
                }
                Reset();
                break;
        }
        return false; // only watching
    }

    private bool BelongsToForm(IntPtr hwnd)
    {
        var form = Control.FromChildHandle(hwnd)?.FindForm() ?? Control.FromHandle(hwnd) as Form;
        // A menu opened from the panel is a separate window with no form; count it if the panel is the active window.
        if (form is null) return Form.ActiveForm == _form;
        for (var f = form; f is not null; f = f.Owner) if (f == _form) return true;
        return false;
    }

    public void Dispose()
    {
        Application.RemoveMessageFilter(this);
        _timer.Dispose();
    }
}
