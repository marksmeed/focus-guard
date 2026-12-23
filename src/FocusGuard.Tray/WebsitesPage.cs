using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>
/// The Parent panel's Websites page: turn website rules on, add a site, and sort sites into always allowed, a group's
/// times or blocked. Sites that were opened and are on no list show as new, the same as apps.
/// </summary>
internal sealed class WebsitesPage : UserControl
{
    /// <summary>Sends a change to the service with the PIN and shows the message. Returns false if it was refused.</summary>
    private readonly Func<IpcRequest, string, Task<bool>> _send;

    private readonly ToggleSwitch _on = new() { Anchor = AnchorStyles.Right };
    private readonly Label _state = Theme.Label("", Theme.CardTitle);
    private readonly Label _hint = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private readonly TextBox _add = new() { Font = Theme.Body, PlaceholderText = "Add a website, e.g. example.com", Width = 240 };
    private readonly FlatButton _addButton = new("Add…", FlatButton.Kind.Primary);
    private readonly Segmented _unlisted = new() { Width = 190 };
    private readonly ToggleSwitch _gamesOff = new() { Anchor = AnchorStyles.Right };
    private readonly ToggleSwitch _othersBlocked = new() { Anchor = AnchorStyles.Right };
    private readonly SearchBox _search = new() { Width = 260 };
    private readonly List<ParentForm.FilterPill> _filters = new();
    private readonly AppList _list = new() { Dock = DockStyle.Fill, Websites = true };
    private readonly Card _selectionBar = new() { Height = 60, Dock = DockStyle.Bottom, Padding = new Padding(16, 12, 12, 12), Visible = false };
    private readonly Label _selectionText = Theme.Label("", Theme.BodyBold);
    private int _filter;
    private StatusInfo? _status;

    public WebsitesPage(Func<IpcRequest, string, Task<bool>> send)
    {
        _send = send;
        BackColor = Theme.WindowBg;
        Font = Theme.Body;

        var title = new Label { Text = "Websites", Font = Theme.PageTitle, ForeColor = Theme.Text, AutoSize = true, Location = new Point(0, 4) };
        var header = new Panel { BackColor = Theme.WindowBg, Margin = Padding.Empty };

        var switchCard = new Card { Padding = new Padding(16, 10, 16, 10), Margin = new Padding(0, 0, 0, 8) };
        var switchGrid = Columns(Theme.CardBg);
        var switchText = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left };
        _state.Margin = new Padding(3, 0, 3, 2);
        _hint.MaximumSize = new Size(520, 0);
        switchText.Controls.AddRange(new Control[] { _state, _hint });
        switchGrid.Controls.Add(switchText, 0, 0);
        switchGrid.Controls.Add(_on, 1, 0);
        switchCard.Controls.Add(switchGrid);
        _on.AccessibleName = "Website rules";
        _on.Toggled += async (_, _) => await ToggleAsync();

        var addRow = Columns(Theme.WindowBg);
        var addBox = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.WindowBg, Anchor = AnchorStyles.Left };
        _add.Margin = new Padding(0, 0, 8, 0);
        var addFrame = new FieldFrame(_add, 260);
        _addButton.Margin = Padding.Empty;
        _addButton.Height = addFrame.Height; // Level with the text box, top and bottom.
        addBox.Controls.AddRange(new Control[] { addFrame, _addButton });
        var unlistedBox = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Theme.WindowBg, Anchor = AnchorStyles.Right };
        unlistedBox.Controls.Add(new Label { Text = "Sites on no list:", AutoSize = true, ForeColor = Theme.TextSecondary, Margin = new Padding(0, 8, 8, 0) });
        _unlisted.Margin = Padding.Empty;
        unlistedBox.Controls.Add(_unlisted);
        addRow.Controls.Add(addBox, 0, 0);
        addRow.Controls.Add(unlistedBox, 1, 0);
        _addButton.Click += (_, _) => ShowAddMenu();
        _add.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ShowAddMenu(); } };
        _unlisted.SelectionChanged += async (_, _) =>
        {
            var group = (Group)_unlisted.SelectedValue!;
            if (group == _status?.SiteDefaultGroup) return;
            if (!await _send(new IpcRequest { Command = IpcCommands.SetSiteDefault, Group = group },
                    group == Group.Always ? "Websites on no list are now allowed." : "Websites on no list are now blocked.")) ShowStatus(_status);
        };

        // Two cards side by side, in the style of the website rules card above them.
        var browserCards = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, BackColor = Theme.WindowBg, Margin = Padding.Empty };
        browserCards.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        void BrowserCard(ToggleSwitch toggle, string name, string hint, Padding margin)
        {
            var card = new Card { Dock = DockStyle.Fill, Padding = new Padding(16, 6, 16, 6), Margin = margin };
            var grid = Columns(Theme.CardBg);
            var text = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, BackColor = Theme.CardBg, Anchor = AnchorStyles.Left };
            var label = Theme.Label(name, Theme.CardTitle);
            label.Margin = new Padding(3, 0, 3, 2);
            text.Controls.AddRange(new Control[] { label, Theme.Label(hint, Theme.Body, Theme.TextSecondary) });
            grid.Controls.Add(text, 0, 0);
            grid.Controls.Add(toggle, 1, 0);
            card.Controls.Add(grid);
            browserCards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            browserCards.Controls.Add(card);
        }
        BrowserCard(_othersBlocked, "Block other browsers", "Firefox, Opera and others", new Padding(0, 0, 4, 8));
        BrowserCard(_gamesOff, "Block browser games", "Such as Chrome's dinosaur", new Padding(4, 0, 0, 8));
        _othersBlocked.AccessibleName = "Block other browsers";
        _othersBlocked.Toggled += async (_, _) =>
        {
            if (_status is not { } status) return;
            var block = !status.OtherBrowsersBlocked;
            if (!await _send(new IpcRequest { Command = IpcCommands.SetOtherBrowsers, Enabled = block },
                    block ? "Browsers that website rules can't reach are blocked, unless you allow one on the Apps page."
                    : status.DefaultGroup == Group.Blocked ? "Turned off. Other browsers are still blocked for now, because apps on no list are."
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
        var pills = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.WindowBg, WrapContents = false, Padding = new Padding(0, 6, 0, 0) };
        var searchHolder = new Panel { Dock = DockStyle.Right, Width = 270, BackColor = Theme.WindowBg };
        _search.Location = new Point(10, 4);
        _search.Box.PlaceholderText = "Search websites";
        _search.Box.TextChanged += (_, _) => Fill();
        searchHolder.Controls.Add(_search);
        pillRow.Controls.Add(pills);
        header.Controls.Add(title);
        header.Controls.Add(searchHolder);
        foreach (var (i, text) in new[] { (0, "All"), (1, "Allowed"), (2, "Timed"), (3, "Blocked"), (4, "Unsorted"), (5, "Groups") })
        {
            var pill = new ParentForm.FilterPill(text) { Selected = i == 0 };
            pill.Click += (_, _) =>
            {
                _filter = i;
                _list.NewFirst = i == 0;
                for (var n = 0; n < _filters.Count; n++) _filters[n].Selected = n == i;
                Fill();
            };
            _filters.Add(pill);
            pills.Controls.Add(pill);
        }

        var listCard = new Card { Padding = new Padding(1), Dock = DockStyle.Fill };
        listCard.Controls.Add(_list);
        listCard.Controls.Add(new SelectAllHeader(_list) { Dock = DockStyle.Top });
        _list.CheckedChanged += (_, _) => UpdateSelectionBar();
        _list.GroupChosen += async (_, e) => await SetAsync(new[] { e.App }, e.Group, e.GroupId);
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
        selection.Controls.Add(_selectionText, 0, 0);
        selection.Controls.Add(buttons, 1, 0);
        _selectionBar.Controls.Add(selection);

        var gap = new Panel { Dock = DockStyle.Bottom, Height = 10, BackColor = Theme.WindowBg, Visible = false };
        _selectionBar.VisibleChanged += (_, _) => gap.Visible = _selectionBar.Visible;
        var listArea = new Panel { BackColor = Theme.WindowBg };
        listArea.Controls.Add(listCard);
        listArea.Controls.Add(gap);
        listArea.Controls.Add(_selectionBar);

        var rows = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, BackColor = Theme.WindowBg };
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var (control, type, size) in new (Control, SizeType, float)[]
                 {
                     (header, SizeType.Absolute, 50), (switchCard, SizeType.Absolute, 102), (browserCards, SizeType.Absolute, 74), (addRow, SizeType.Absolute, 42),
                     (pillRow, SizeType.Absolute, 46), (listArea, SizeType.Percent, 100),
                 })
        {
            rows.RowStyles.Add(new RowStyle(type, size));
            control.Dock = DockStyle.Fill;
            rows.Controls.Add(control);
        }
        Controls.Add(rows);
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
        _on.Checked = status.WebsitesOn;
        _gamesOff.Checked = status.BrowserGamesOff;
        _othersBlocked.Checked = status.OtherBrowsersBlocked;
        _state.Text = status.WebsitesOn ? status.Enabled ? "Website rules are on" : "Website rules are ready" : "Website rules are off";
        _hint.Text = !status.WebsitesOn
            ? "Look through the list first, then turn this on. Works in Chrome, Edge and Brave." + (Browsers.AllowedOthers(status.SeenApps).Count > 0 ? " " + Others(status) : "")
            : status.SiteListsProblem is { } problem
                ? problem
            : !status.Enabled
                ? "Blocking is off, so nothing is blocked yet. Turn blocking on from the Now page."
                : "Working in Chrome, Edge and Brave. " + Others(status);
        _unlisted.SetItems(new[] { ("Blocked", (object)Group.Blocked), ("Allowed", (object)Group.Always) }, status.SiteDefaultGroup == Group.Always ? 1 : 0);
        _list.SetGroups(status.Groups);
        _list.NewFirst = _filter == 0;
        Fill();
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
        _filters[4].Text = fresh > 0 ? $"Unsorted ({fresh})" : "Unsorted";
        var term = _search.Box.Text.Trim();
        _list.SetApps(all.Where(s =>
                (term.Length == 0 || s.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) || s.Domains.Any(d => d.Contains(term, StringComparison.OrdinalIgnoreCase))) &&
                _filter switch
                {
                    1 => _status!.IsAlways(s.Group, s.GroupId),
                    2 => s.Group == Group.Scheduled && !s.GroupAlways,
                    3 => s.Group == Group.Blocked && !IsNew(s),
                    4 => IsNew(s),
                    5 => false,
                    _ => true,
                })
            .Select(AsRow).Concat((_status?.SiteLists ?? new())
                .Where(l => (term.Length == 0 || l.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase)) &&
                    (_filter is 0 or 5 || (_filter == 1 && _status!.IsAlways(l.Group, l.GroupId)) || (_filter == 2 && l.Group == Group.Scheduled && !_status!.IsAlways(l.Group, l.GroupId)) || (_filter == 3 && l.Group == Group.Blocked)))
                .Select(AsRow)).ToList());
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
        ExeName = l.Id == SiteListGroups.IdFor(SiteListGroups.Ai) ? $"Ready-made group · {l.Count:N0} websites, and the ChatGPT, Claude and Copilot apps" : l.Count > 0 ? $"Ready-made group · {l.Count:N0} websites" : "Ready-made group · downloads when website rules are on",
    };

    /// <summary>Marks a row that goes by a ready-made group and not by a rule of its own.</summary>
    private const string InList = "*list*";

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
            notes.Add("Other browsers, such as Firefox, are allowed, and website rules don't work in them. You can block them on this page.");
        if (on && notes.Count > 0 && MessageBox.Show(this,
                string.Join("\n\n", notes) + "\n\nTurn website rules on?",
                "FocusGuard", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        await _send(new IpcRequest { Command = IpcCommands.SetWebsites, Enabled = on }, on ? "Website rules are on." : "Website rules are off.");
    }

    private void ShowAddMenu()
    {
        if (SiteNames.ToAdd(_add.Text) is not { } site)
        {
            MessageBox.Show(this, "That doesn't look like a website. Try something like example.com.", "FocusGuard");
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
