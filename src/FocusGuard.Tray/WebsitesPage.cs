using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>
/// The Parent panel's Websites page: turn website rules on, add a site, and sort sites into always allowed, a group's
/// times or blocked. Sites that were opened and are on no list show as new, the same as apps. The choices about how
/// websites are handled are on <see cref="RulesPage"/>, opened from the strip's Change button, as for apps.
/// </summary>
internal sealed class WebsitesPage : UserControl
{
    /// <summary>Sends a change to the service with the PIN and shows the message. Returns false if it was refused.</summary>
    private readonly Func<IpcRequest, string, Task<bool>> _send;

    private readonly ToggleSwitch _on = new() { Anchor = AnchorStyles.Right };
    private readonly ToggleSwitch _stripOn = new();
    private readonly RulesStrip _rules;
    private readonly ParentForm.RadioCard _blockSites = new("Blocked (stricter)", "Any website not on a list is blocked. Best once you've sorted the websites.");
    private readonly ParentForm.RadioCard _allowSites = new("Allowed, except websites I block", "Any website not on a list can be opened.");
    private readonly GroupPicker _groups = new() { Width = Px(150) };
    private readonly Label _state = Theme.Label("", Theme.CardTitle);
    private readonly Label _hint = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private readonly TextBox _add = new() { Font = Theme.Body, PlaceholderText = "Add a website, e.g. example.com", Width = Px(240) };
    private readonly FlatButton _addButton = new("Add…", FlatButton.Kind.Primary);
    private readonly ToggleSwitch _gamesOff = new() { Anchor = AnchorStyles.Right };
    private readonly ToggleSwitch _othersBlocked = new() { Anchor = AnchorStyles.Right };
    private readonly ToggleSwitch _noAiAnswers = new() { Anchor = AnchorStyles.Right };
    private const string NoAiHint = "Adds our extension to Chrome and Brave, and a child can't remove it.\nBlocks Incognito, searching in Edge, Bing and others, in free time too.";
    private readonly Card _noAiCard;
    private readonly Label _noAiHint;
    private readonly ToggleSwitch _safeSearch = new() { Anchor = AnchorStyles.Right };
    private readonly SearchBox _search = new() { Width = Px(260) };
    private readonly List<ParentForm.FilterPill> _filters = new();
    private readonly AppList _list = new() { Dock = DockStyle.Fill, Websites = true };
    private readonly Card _selectionBar = new() { Height = Px(60), Dock = DockStyle.Bottom, Padding = PxPad(16, 12, 12, 12), Visible = false };
    private readonly Label _selectionText = Theme.Label("", Theme.BodyBold);
    private int _filter;
    private StatusInfo? _status;
    private bool _noAiShown;
    private Action<RowStyle>? _fitRules;

    /// <summary>"Rules for websites": the switch, unsorted websites and the browser switches.</summary>
    public Control RulesPage { get; }
    /// <summary>The strip's Change button was pressed.</summary>
    public event EventHandler? OpenRules;
    /// <summary>The parent wants to see what is in a ready-made group.</summary>
    public event EventHandler<SeenApp>? LookInside;
    /// <summary>"Back to websites" on the rules page.</summary>
    public event EventHandler? Back;

    public WebsitesPage(Func<IpcRequest, string, Task<bool>> send)
    {
        _send = send;
        _rules = new RulesStrip("Rules for websites", _stripOn);
        _rules.Change.Click += (_, _) => OpenRules?.Invoke(this, EventArgs.Empty);
        _stripOn.AccessibleName = "Website rules";
        _stripOn.Toggled += async (_, _) => await ToggleAsync();
        BackColor = Theme.WindowBg;
        Font = Theme.Body;

        var title = new Label { Text = "Websites", Font = Theme.PageTitle, ForeColor = Theme.Text, AutoSize = true, Location = PxPoint(0, 4) };
        var header = new Panel { BackColor = Theme.WindowBg, Margin = Padding.Empty };

        var switchCard = new Card { Padding = PxPad(16, 10, 16, 10), Margin = PxPad(0, 0, 0, 8) };
        var switchGrid = Columns(Theme.CardBg);
        var switchText = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left };
        _state.Margin = PxPad(3, 0, 3, 2);
        _hint.MaximumSize = PxSize(520, 0);
        switchText.Controls.AddRange(new Control[] { _state, _hint });
        switchGrid.Controls.Add(switchText, 0, 0);
        switchGrid.Controls.Add(_on, 1, 0);
        switchCard.Controls.Add(switchGrid);
        _on.AccessibleName = "Website rules";
        _on.Toggled += async (_, _) => await ToggleAsync();

        var addRow = Columns(Theme.WindowBg);
        var addBox = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.WindowBg, Anchor = AnchorStyles.Left };
        _add.Margin = PxPad(0, 0, 8, 0);
        var addFrame = new FieldFrame(_add, 260);
        _addButton.Margin = Padding.Empty;
        _addButton.Height = addFrame.Height; // Level with the text box, top and bottom.
        addBox.Controls.AddRange(new Control[] { addFrame, _addButton });
        addRow.Controls.Add(addBox, 0, 0);
        _addButton.Click += (_, _) => ShowAddMenu();
        _add.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ShowAddMenu(); } };

        // The same first choice, drawn the same way, as on Rules for apps.
        var unlisted = new Card { Padding = PxPad(16, 12, 16, 12), Margin = PxPad(0, 0, 0, 12) };
        var unlistedTitle = Theme.Label("Unsorted websites are", Theme.CardTitle);
        unlistedTitle.Dock = DockStyle.Top;
        var radios = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Theme.CardBg, Padding = PxPad(0, 8, 0, 0) };
        radios.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        radios.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _blockSites.Dock = _allowSites.Dock = DockStyle.Fill;
        radios.Controls.Add(_blockSites, 0, 0);
        radios.Controls.Add(_allowSites, 1, 0);
        _blockSites.Click += async (_, _) => await SetUnsortedAsync(Group.Blocked);
        _allowSites.Click += async (_, _) => await SetUnsortedAsync(Group.Always);
        unlisted.Controls.Add(radios);
        unlisted.Controls.Add(unlistedTitle);

        // Two cards side by side, in the style of the website rules card above them.
        var browserCards = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, BackColor = Theme.WindowBg, Margin = Padding.Empty };
        browserCards.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Card SwitchCard(ToggleSwitch toggle, string name, string hint, Padding margin)
        {
            var card = new Card { Dock = DockStyle.Fill, Padding = PxPad(16, 6, 16, 6), Margin = margin };
            var grid = Columns(Theme.CardBg);
            var text = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left };
            var label = Theme.Label(name, Theme.CardTitle);
            label.Margin = PxPad(3, 0, 3, 2);
            text.Controls.AddRange(new Control[] { label, Theme.Label(hint, Theme.Body, Theme.TextSecondary) });
            grid.Controls.Add(text, 0, 0);
            grid.Controls.Add(toggle, 1, 0);
            card.Controls.Add(grid);
            return card;
        }
        void BrowserCard(ToggleSwitch toggle, string name, string hint, Padding margin)
        {
            browserCards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            browserCards.Controls.Add(SwitchCard(toggle, name, hint, margin));
        }
        var safeCard = SwitchCard(_safeSearch, "Safe search", "Google, Bing, DuckDuckGo and YouTube leave out adult results.\nMost other search engines are blocked unless you allow them.", PxPad(0, 0, 0, 8));
        _safeSearch.AccessibleName = "Safe search";
        _safeSearch.Toggled += async (_, _) =>
        {
            if (_status is not { } status) return;
            var on = !status.SafeSearchOn;
            if (!await _send(new IpcRequest { Command = IpcCommands.SetSafeSearch, Enabled = on },
                    !on ? "Safe search is off, so each search engine goes by its own setting and your website rules."
                    : status.WebsitesOn ? "Safe search is on. Pages already open change when they're next loaded."
                    : "Safe search will work once website rules are on.")) ShowStatus(_status);
        };
        _noAiCard = SwitchCard(_noAiAnswers, "Google without AI answers", NoAiHint, PxPad(0, 0, 0, 8));
        _noAiCard.Visible = false; // Until there is something to turn on: its row has no height.
        _noAiHint = _noAiCard.Controls[0].Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<Label>().Last();
        _noAiAnswers.AccessibleName = "Google without AI answers";
        _noAiAnswers.Toggled += async (_, _) =>
        {
            if (_status is not { } status) return;
            var on = !status.NoAiAnswersOn;
            if (!await _send(new IpcRequest { Command = IpcCommands.SetNoAiAnswers, Enabled = on },
                    !on ? "Google can show AI answers again."
                    : status.WebsitesOn ? "Chrome is adding the extension. Google searches are blocked until it has."
                    : "AI answers will be off once website rules are on.")) ShowStatus(_status);
        };
        BrowserCard(_othersBlocked, "Block other browsers", FirefoxRules.Ready ? "Opera and others. Firefox until you allow it" : "Firefox, Opera and others", PxPad(0, 0, 4, 8));
        BrowserCard(_gamesOff, "Block browser games", "Such as Chrome's dinosaur", PxPad(4, 0, 0, 8));
        _othersBlocked.AccessibleName = "Block other browsers";
        _othersBlocked.Toggled += async (_, _) =>
        {
            if (_status is not { } status) return;
            var block = !status.OtherBrowsersBlocked;
            if (!await _send(new IpcRequest { Command = IpcCommands.SetOtherBrowsers, Enabled = block },
                    block ? "Browsers that website rules can't reach are blocked, unless you allow one on the Apps page."
                    : status.DefaultGroup == Group.Blocked ? "Turned off. Other browsers are still blocked for now, because unsorted apps are."
                    : "Other browsers now open, and website rules don't work in them.")) ShowStatus(_status);
        };
        _gamesOff.AccessibleName = "Block the browsers' own games";
        _gamesOff.Toggled += async (_, _) =>
        {
            if (_status is not { } status) return;
            var off = !status.BrowserGamesOff;
            if (!await _send(new IpcRequest { Command = IpcCommands.SetBrowserGamesOff, Enabled = off },
                    $"The browsers' own games are {(off ? "blocked" : "allowed")} from the next time each browser is opened.")) ShowStatus(_status);
        };

        var pillRow = new Panel { BackColor = Theme.WindowBg };
        var pills = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.WindowBg, WrapContents = false, Padding = PxPad(0, 6, 0, 0) };
        var searchHolder = new Panel { Dock = DockStyle.Right, Width = Px(270), BackColor = Theme.WindowBg };
        _search.Location = PxPoint(10, 4);
        _search.Box.PlaceholderText = _search.Box.AccessibleName = "Search websites";
        _search.Box.TextChanged += (_, _) => Fill();
        searchHolder.Controls.Add(_search);
        pillRow.Controls.Add(pills);
        header.Controls.Add(title);
        header.Controls.Add(searchHolder);
        // The same filters as Apps, in the same order, with the groups at the right.
        _groups.Dock = DockStyle.Right;
        _groups.Margin = Padding.Empty;
        _groups.Chosen += (_, _) => Fill();
        var groupsHolder = new Panel { Dock = DockStyle.Right, Width = Px(150), BackColor = Theme.WindowBg, Padding = PxPad(0, 6, 0, 0) };
        groupsHolder.Controls.Add(_groups);
        pillRow.Controls.Add(groupsHolder);
        foreach (var (i, text) in new[] { (0, "All"), (1, "Unsorted"), (2, "Allowed"), (3, "Blocked") })
        {
            var pill = new ParentForm.FilterPill(text) { Selected = i == 0 };
            pill.Click += (_, _) => ShowFilter(i);
            _filters.Add(pill);
            pills.Controls.Add(pill);
        }

        var listCard = new Card { Padding = new Padding(1), Dock = DockStyle.Fill };
        listCard.Controls.Add(_list);
        listCard.Controls.Add(new SelectAllHeader(_list) { Dock = DockStyle.Top });
        _list.CheckedChanged += (_, _) => UpdateSelectionBar();
        _list.GroupChosen += async (_, e) => await SetAsync(new[] { e.App }, e.Group, e.GroupId);
        _list.LookInside += (_, group) => LookInside?.Invoke(this, group);
        _list.RemoveChosen += async (_, app) => await RemoveAsync(new[] { app });

        var selection = Columns(Theme.CardBg);
        _selectionText.Anchor = AnchorStyles.Left;
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, BackColor = Theme.CardBg };
        var allow = new FlatButton("Always allow", FlatButton.Kind.Primary);
        var times = new FlatButton("Set times", FlatButton.Kind.Secondary, Theme.Glyph.Clock);
        var block = new FlatButton("Block", FlatButton.Kind.Danger, Theme.Glyph.Blocked);
        var remove = new FlatButton("Remove");
        allow.Click += async (_, _) => await SetAsync(_list.CheckedApps, Group.Always);
        block.Click += async (_, _) => await SetAsync(_list.CheckedApps, Group.Blocked);
        remove.Click += async (_, _) => await RemoveAsync(_list.CheckedApps);
        times.Click += (_, _) =>
        {
            var menu = NewMenu();
            foreach (var g in _status?.Groups ?? new List<AppGroup>())
                menu.Items.Add(g.Label, null, async (_, _) => await SetAsync(_list.CheckedApps, Group.Scheduled, g.Id));
            menu.Show(times, new Point(0, times.Height));
        };
        buttons.Controls.AddRange(new Control[] { allow, times, block, remove });
        // No space above or below the buttons, or the bar's padding cuts off their bottom edge.
        buttons.Margin = Padding.Empty;
        foreach (Control b in buttons.Controls) b.Margin = PxPad(8, 0, 0, 0);
        selection.Controls.Add(_selectionText, 0, 0);
        selection.Controls.Add(buttons, 1, 0);
        _selectionBar.Controls.Add(selection);

        var gap = new Panel { Dock = DockStyle.Bottom, Height = Px(10), BackColor = Theme.WindowBg, Visible = false };
        _selectionBar.VisibleChanged += (_, _) => gap.Visible = _selectionBar.Visible;
        var listArea = new Panel { BackColor = Theme.WindowBg };
        listArea.Controls.Add(listCard);
        listArea.Controls.Add(gap);
        listArea.Controls.Add(_selectionBar);

        Controls.Add(Stack((header, SizeType.Absolute, Px(50)), (_rules, SizeType.Absolute, Px(56)), (addRow, SizeType.Absolute, Px(42)),
            (pillRow, SizeType.Absolute, Px(46)), (listArea, SizeType.Percent, 100)));

        var rulesTitle = new Label { Text = "Rules for websites", Font = Theme.PageTitle, ForeColor = Theme.Text, AutoSize = true, Margin = PxPad(0, 4, 0, 4) };
        var back = new LinkLabel { Text = "Back to websites", AutoSize = true, Font = Theme.Body, LinkColor = Theme.Accent, ActiveLinkColor = Theme.AccentDark, BackColor = Theme.WindowBg, Margin = PxPad(0, 0, 0, 8) };
        back.LinkClicked += (_, _) => Back?.Invoke(this, EventArgs.Empty);
        var rulesPage = Stack((rulesTitle, SizeType.AutoSize, 0), (back, SizeType.AutoSize, 0), (unlisted, SizeType.Absolute, Px(144)), (switchCard, SizeType.Absolute, Px(102)),
            (safeCard, SizeType.Absolute, Px(102)), (_noAiCard, SizeType.Absolute, 0), (browserCards, SizeType.Absolute, Px(102)), (new Panel { BackColor = Theme.WindowBg, Margin = Padding.Empty }, SizeType.Percent, 100));
        ((PageRows)rulesPage).ScrollUpAndDown(); // Never sideways: at 150% the scroll bar took room and the cards ran under it.
        _fitRules = Tray.ParentForm.KeepWordsWhole(rulesPage, () => 582 + (_noAiShown ? 102 : 0));
        RulesPage = rulesPage;
    }

    private void ShowFilter(int filter)
    {
        _filter = filter;
        _list.NewFirst = filter == 0;
        for (var n = 0; n < _filters.Count; n++) _filters[n].Selected = n == filter;
        Fill();
    }

    /// <summary>Opens the page at one website, wherever it is sorted.</summary>
    public void Find(string name)
    {
        _groups.Selected = null;
        _search.Box.Text = name;
        ShowFilter(0);
    }

    private static TableLayoutPanel Stack(params (Control Control, SizeType Type, float Size)[] rows)
    {
        var t = new PageRows { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = rows.Length, BackColor = Theme.WindowBg, Padding = Padding.Empty, Margin = Padding.Empty };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < rows.Length; i++)
        {
            t.RowStyles.Add(new RowStyle(rows[i].Type, rows[i].Size));
            rows[i].Control.Dock = DockStyle.Fill;
            t.Controls.Add(rows[i].Control, 0, i);
        }
        return t;
    }

    private async Task SetUnsortedAsync(Group group)
    {
        if (group == _status?.SiteDefaultGroup) return;
        if (!await _send(new IpcRequest { Command = IpcCommands.SetSiteDefault, Group = group },
                group == Group.Always ? "Unsorted websites are now allowed." : "Unsorted websites are now blocked.")) ShowStatus(_status);
    }

    private static TableLayoutPanel Columns(Color back)
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = back, Margin = Padding.Empty };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        return grid;
    }

    private static ContextMenuStrip NewMenu()
    {
        var menu = new ContextMenuStrip { Font = Theme.Body, ShowImageMargin = false };
        MenuRenderer.Apply(menu);
        return menu;
    }

    public void ShowStatus(StatusInfo? status)
    {
        if (status is null) return;
        _status = status;
        _on.Checked = _stripOn.Checked = status.WebsitesOn;
        _rules.Say(RulesStrip.ForWebsites(status));
        _blockSites.Checked = status.SiteDefaultGroup != Group.Always;
        _allowSites.Checked = status.SiteDefaultGroup == Group.Always;
        _gamesOff.Checked = status.BrowserGamesOff;
        _safeSearch.Checked = status.SafeSearchOn;
        _noAiAnswers.Checked = status.NoAiAnswersOn;
        _noAiHint.Text = status.NoAiAnswersWaiting ? "The browser is still adding the extension, which needs the internet.\nGoogle searches are blocked until it has." : NoAiHint;
        ShowNoAiCard(status.NoAiAnswersReady || status.NoAiAnswersOn);
        _othersBlocked.Checked = status.OtherBrowsersBlocked;
        _state.Text = status.WebsitesOn ? status.Enabled ? "Website rules are on" : "Website rules are ready" : "Website rules are off";
        _hint.Text = !status.WebsitesOn
            ? $"Look through the list first, then turn this on. Works in {Browsers.Named}." + (Browsers.AllowedOthers(status.SeenApps).Count > 0 ? " " + Others(status) : "")
            : status.SiteListsProblem is { } problem
                ? problem
            : !status.Enabled
                ? "Blocking is off, so nothing is blocked yet. Turn blocking on from the Now page."
                : $"Working in {Browsers.Named}. " + Others(status);
        _list.SetGroups(status.Groups);
        _list.NewFirst = _filter == 0;
        Fill();
    }

    /// <summary>The card for AI answers, once there is something to turn on.</summary>
    private void ShowNoAiCard(bool show)
    {
        var page = (TableLayoutPanel)RulesPage;
        var row = page.RowStyles[page.GetRow(_noAiCard)];
        var height = show ? LogicalToDeviceUnits(102) : 0;
        if (_noAiShown == show) return;
        _noAiCard.Visible = _noAiShown = show;
        row.Height = height;
        _fitRules?.Invoke(row);
    }

    /// <summary>Apps on no list are closed: not while FocusGuard is learning, when they stay open whatever the setting says.</summary>
    private static bool UnlistedBlocked(StatusInfo status) => status.DefaultGroup == Group.Blocked && status.Learning is null;

    /// <summary>What applies to browsers the rules don't reach. One allowed on the Apps page wins over the switch.</summary>
    private static string Others(StatusInfo status) =>
        Browsers.AllowedOthers(status.SeenApps) is { Count: > 0 } allowed ? $"You've allowed {string.Join(" and ", allowed)} on the Apps page, where the rules don't work."
        : status.OtherBrowsersBlocked || UnlistedBlocked(status) ? "Other browsers are blocked unless you allow them on the Apps page."
        : "Other browsers are allowed, and the rules don't work in them.";

    private void Fill()
    {
        var all = _status?.Sites ?? new List<SiteSummary>();
        var fresh = all.Count(IsNew);
        _filters[1].Text = fresh > 0 ? $"Unsorted ({fresh})" : "Unsorted";
        var term = _search.Box.Text.Trim();
        var lists = _status?.SiteLists ?? new();
        var sites = all.Where(s => term.Length == 0 || s.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) || s.Domains.Any(d => d.Contains(term, StringComparison.OrdinalIgnoreCase)))
            .Where(s => _filter switch
            {
                1 => IsNew(s),
                2 => !IsNew(s) && _status!.IsAlways(s.Group, s.GroupId),
                3 => s.Group == Group.Blocked && !IsNew(s),
                _ => true,
            }).ToList();
        var readyMade = lists.Where(l => term.Length == 0 || l.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase))
            .Where(l => _filter == 0 || (_filter == 2 && _status!.IsAlways(l.Group, l.GroupId)) || (_filter == 3 && l.Group == Group.Blocked)).ToList();
        // The groups box counts what the filter and search leave, as on Apps.
        _groups.SetGroups(_status?.Groups ?? new(), sites.Count + readyMade.Count,
            id => sites.Count(s => s.Group == Group.Scheduled && s.GroupId == id) + readyMade.Count(l => l.Group == Group.Scheduled && l.GroupId == id));
        if (_groups.Selected is { } groupId)
        {
            sites = sites.Where(s => s.Group == Group.Scheduled && s.GroupId == groupId).ToList();
            readyMade = readyMade.Where(l => l.Group == Group.Scheduled && l.GroupId == groupId).ToList();
        }
        _list.SetApps(sites.Select(AsRow).Concat(readyMade.Select(AsRow)).ToList());
        UpdateSelectionBar();
    }

    /// <summary>The list draws apps; a website fits the same row, with its domains where the file name goes.</summary>
    private static SeenApp AsRow(SiteSummary s) => new()
    {
        Path = s.Site, DisplayName = s.Name, ExeName = s.ListName is { } list ? $"In the group {list}" : SiteNames.IsInExtension(s.Site) ? "Pages inside a browser extension" : string.Join(", ", s.Domains),
        RuleId = s.RuleId ?? (s.ListName is null ? null : InList), RuleName = s.Name,
        Group = s.Group, GroupId = s.GroupId, GroupName = s.GroupName, GroupAlways = s.GroupAlways, InHomework = s.InHomework, Starts = s.Visits, LastSeen = s.LastSeen ?? DateTimeOffset.MinValue,
    };

    private SeenApp AsRow(SiteListSummary l) => new()
    {
        Path = l.Id, DisplayName = l.Name, InHomework = l.InHomework, RuleId = InList, RuleName = l.Name, Group = l.Group, GroupId = l.GroupId, GroupName = l.GroupName, GroupAlways = l.Group == Group.Scheduled && _status?.IsAlways(l.Group, l.GroupId) == true,
        ExeName = l.Id == SiteListGroups.IdFor(SiteListGroups.Ai) ? $"{l.Count:N0} websites and their apps" : l.Count > 0 ? $"{l.Count:N0} websites" : "Downloads when website rules are on",
    };

    /// <summary>Marks a row that goes by a ready-made group and not by a rule of its own.</summary>
    internal const string InList = "*list*";

    /// <summary>Only a website the parent (or the starter list) has a rule for can be taken off the list.</summary>
    internal static bool CanRemove(SeenApp row) => row.RuleId is not null and not InList;

    /// <summary>Opened, and neither a rule nor a ready-made group covers it.</summary>
    private static bool IsNew(SiteSummary s) => s.RuleId is null && s.ListName is null;

    private void UpdateSelectionBar()
    {
        var n = _list.CheckedApps.Count;
        _selectionBar.Visible = n > 0;
        _selectionText.Text = $"{n} selected";
    }

    private async Task ToggleAsync()
    {
        if (_status is not { } status) return;
        var on = !status.WebsitesOn;
        var notes = new List<string>();
        if (status.SiteDefaultGroup == Group.Blocked)
            notes.Add("Every website that isn't on the list will be blocked. Check that the sites needed for homework are set to Always allowed.");
        var others = Browsers.AllowedOthers(status.SeenApps);
        if (others.Count > 0)
            notes.Add($"You have allowed {string.Join(" and ", others)}, where website rules don't work. To limit websites there too, set it to Blocked on the Apps page.");
        else if (!status.OtherBrowsersBlocked && !status.OtherBrowsersFollowWebsites && !UnlistedBlocked(status))
            notes.Add($"Other browsers, such as {(FirefoxRules.Ready ? "Opera" : "Firefox")}, are allowed, and website rules don't work in them. You can block them under Rules for websites.");
        if (on && notes.Count > 0 && MessageBox.Show(this,
                string.Join("\n\n", notes) + "\n\nTurn website rules on?",
                "FocusCollie", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        await _send(new IpcRequest { Command = IpcCommands.SetWebsites, Enabled = on }, on ? "Website rules are on." : "Website rules are off.");
    }

    private void ShowAddMenu()
    {
        if (SiteNames.ToAdd(_add.Text) is not { } site)
        {
            MessageBox.Show(this, "That doesn't look like a website. Try something like example.com.", "FocusCollie");
            _add.Focus();
            return;
        }
        var menu = NewMenu();
        void Item(string text, Group group, string? groupId, string done) => menu.Items.Add(text, null, async (_, _) =>
        {
            if (await _send(new IpcRequest { Command = IpcCommands.SetSiteGroup, Site = site, Group = group, GroupId = groupId }, $"{site}: {done}.")) _add.Clear();
        });
        Item("Always allowed", Group.Always, null, "always allowed");
        foreach (var g in _status?.Groups ?? new List<AppGroup>()) Item(g.Label, Group.Scheduled, g.Id, _status!.Choice(Group.Scheduled, g.Id));
        Item("Blocked", Group.Blocked, null, "blocked");
        menu.Show(_addButton, new Point(0, _addButton.Height));
    }

    private async Task SetAsync(IReadOnlyList<SeenApp> sites, Group group, string? groupId = null)
    {
        var how = (_status ?? new StatusInfo()).Choice(group, groupId);
        await EachAsync(sites, s => new IpcRequest { Command = IpcCommands.SetSiteGroup, Site = s.Path, Group = group, GroupId = groupId }, how);
    }

    private Task RemoveAsync(IReadOnlyList<SeenApp> sites) =>
        EachAsync(sites.Where(CanRemove).ToList(), s => new IpcRequest { Command = IpcCommands.RemoveSite, RuleId = s.RuleId }, "taken off the list");

    private async Task EachAsync(IReadOnlyList<SeenApp> sites, Func<SeenApp, IpcRequest> request, string how)
    {
        var what = sites.Count == 1 ? sites[0].DisplayName : $"{sites.Count} websites";
        foreach (var site in sites)
            if (!await _send(request(site), $"{what}: {how}.")) return;
        _list.ClearChecks();
    }
}
