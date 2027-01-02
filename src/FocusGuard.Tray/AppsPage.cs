using System.Drawing.Drawing2D;
using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>
/// The Parent panel's Apps page: every app on this PC and where it is. "Unsorted" holds the ones waiting for a parent, in two
/// lists: those FocusGuard has a suggestion for, with one button that accepts them all, and the rest, where the ones it
/// doesn't know say where their name has got to. Nothing is applied before a parent presses something.
/// </summary>
internal sealed class AppsPage : UserControl
{
    private enum View { All, Unsorted, Allowed, Blocked, NotNeeded }

    private readonly Func<IpcRequest, Task<IpcResponse>> _send;
    private readonly Action<bool, string?> _say;
    private readonly Label _title = new() { Text = "Apps on this PC", Font = Theme.PageTitle, ForeColor = Theme.Text, AutoSize = true, Location = PxPoint(0, 4) };
    private readonly SearchBox _search = new() { Width = Px(260) };
    private readonly Dictionary<View, ParentForm.FilterPill> _pills = new();
    private readonly FlowLayoutPanel _pillFlow = new() { BackColor = Theme.WindowBg, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty };
    private readonly GroupPicker _groups = new();
    private readonly RulesStrip _rules = new("Rules for apps");
    private readonly LineTab _suggested = new("Suggestions") { Selected = true };
    private readonly LineTab _noSuggestion = new("No suggestion");
    private readonly FlowLayoutPanel _tabs = new() { BackColor = Theme.WindowBg, WrapContents = false, Margin = Padding.Empty, Visible = false };
    private readonly AppList _list = new() { Dock = DockStyle.Fill, NewFirst = true };
    private readonly SelectAllHeader _selectAll;
    private readonly UninstallList _uninstall = new() { Dock = DockStyle.Fill, Visible = false };
    private readonly Card _listCard = new() { Padding = new Padding(1), Dock = DockStyle.Fill };
    private const string NotNeededText = "Not needed?";
    /// <summary>Under the All list: the programs that are never closed are only shown when asked for.</summary>
    private readonly LinkLabel _needed = PlainLink();
    private readonly Card _selectionBar = new() { Padding = PxPad(16, 12, 12, 12), Margin = PxPad(0, 10, 0, 0), Visible = false };
    private readonly Label _selectionText = Theme.Label("", Theme.BodyBold);
    /// <summary>At the bottom of every view while there is something to accept: the suggestions, then what comes after them.</summary>
    private readonly StepBar _next = new() { Visible = false };
    /// <summary>Above the programs FocusGuard doesn't recognise: whether their names are sent.</summary>
    private readonly StepBar _names = new() { Dock = DockStyle.Fill, Margin = PxPad(0, 0, 0, 10) };
    private readonly Panel _bars = new() { BackColor = Theme.WindowBg, Margin = Padding.Empty, Padding = PxPad(0, 10, 0, 0), Visible = false };
    private readonly TableLayoutPanel _rows = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, BackColor = Theme.WindowBg };
    private const int PillsRow = 2, TabsRow = 3, NamesRow = 4, BarRow = 6;

    private View _view = View.All;
    private bool _offersSending;
    private bool _showOthers;
    private bool _showNeeded;
    private bool _loading, _loadAgain;
    private StatusInfo? _status;
    /// <summary>What can be uninstalled, from Windows' own list. Null until it has been read.</summary>
    private List<InstalledProgram>? _installed;
    private List<GuideEntry> _uninstallAdvice = new();
    private List<UninstallOffer> _offers = new();
    private List<SeenApp> _apps = new();
    /// <summary>What FocusGuard knows about each program, by path. Null until the service has looked at them.</summary>
    private Dictionary<string, FoundItem>? _found;
    /// <summary>Unsorted programs that weren't in the last answer, so that each is only asked about once.</summary>
    private HashSet<string> _missing = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The parent says what FocusGuard thinks of a program isn't right.</summary>
    public event EventHandler<FoundItem>? NotRight;
    /// <summary>The parent wants to uninstall an app. Nothing has been asked yet.</summary>
    public event EventHandler<UninstallOffer>? UninstallWanted;
    /// <summary>The parent wants learning to end and blocking to start.</summary>
    public event EventHandler? StartBlocking;
    /// <summary>The parent wants to read exactly what is sent about the programs FocusGuard doesn't know.</summary>
    public event EventHandler? SeeNames;

    /// <summary>"Rules for apps": the page with all the choices about apps, opened from the strip's Change button.</summary>
    public event EventHandler? Handling;
    /// <summary>What FocusGuard knows about the programs has changed.</summary>
    public event EventHandler? FoundChanged;

    /// <param name="send">Sends a request to the service with the PIN, and shows any new status on the other pages.</param>
    /// <param name="say">Shows a message at the bottom of the panel.</param>
    public AppsPage(Func<IpcRequest, Task<IpcResponse>> send, Action<bool, string?> say)
    {
        (_send, _say) = (send, say);
        BackColor = Theme.WindowBg;
        Font = Theme.Body;
        _selectAll = new SelectAllHeader(_list) { Dock = DockStyle.Top };

        // The search box shares the title's row, so the filters below have the full width.
        var header = new Panel { BackColor = Theme.WindowBg, Margin = Padding.Empty };
        _search.Box.PlaceholderText = "Search apps";
        _search.Box.TextChanged += (_, _) => Fill();
        header.Controls.Add(_title);
        header.Controls.Add(_search);
        // Title on the left, then the search box, which gives up width first in a narrow window.
        header.Resize += (_, _) =>
        {
            var gap = Px(16);
            var width = header.ClientSize.Width;
            _search.Width = Math.Clamp(width - _title.Right - gap, Px(120), Px(260));
            _search.Location = new Point(width - _search.Width, Px(4));
        };
        _rules.Change.Click += (_, _) => Handling?.Invoke(this, EventArgs.Empty);

        var filters = new Panel { BackColor = Theme.WindowBg, Margin = Padding.Empty };
        foreach (var view in Enum.GetValues<View>())
        {
            var pill = new ParentForm.FilterPill(view == View.NotNeeded ? NotNeededText : view.ToString()) { Selected = view == _view };
            pill.Click += (_, _) => Show(view);
            _pills[view] = pill;
            _pillFlow.Controls.Add(pill);
        }
        _groups.Chosen += (_, _) => Fill();
        filters.Controls.Add(_pillFlow);
        filters.Controls.Add(_groups);
        _pillFlow.SizeChanged += (_, _) => PlaceFilters();

        _suggested.Click += (_, _) => ShowTab(others: false);
        _noSuggestion.Click += (_, _) => ShowTab(others: true);
        _tabs.Controls.Add(_suggested);
        _tabs.Controls.Add(_noSuggestion);

        var lists = new Panel { BackColor = Theme.WindowBg, Margin = Padding.Empty };
        _needed.AutoSize = false;
        _needed.Dock = DockStyle.Bottom;
        _needed.Height = Px(34);
        _needed.Padding = PxPad(16, 0, 16, 0);
        _needed.TextAlign = ContentAlignment.MiddleLeft;
        _needed.AutoEllipsis = true;
        _needed.Visible = false;
        _needed.LinkClicked += (_, _) => { _showNeeded = !_showNeeded; Fill(); };
        _listCard.Controls.Add(_list);
        _listCard.Controls.Add(_needed);
        _listCard.Controls.Add(_selectAll); // Docked above the list (added after the Fill control so it docks first).
        _listCard.SizeChanged += (_, _) => FitNeeded();
        lists.Controls.Add(_listCard);
        lists.Controls.Add(_uninstall);
        _uninstall.Chosen += (_, offer) => UninstallWanted?.Invoke(this, offer);
        _uninstall.MenuWanted += _list.ShowMenu;
        _list.CanUninstall = app => OfferFor(app) is not null;
        _list.UninstallChosen += (_, app) => { if (OfferFor(app) is { } offer) UninstallWanted?.Invoke(this, offer); };
        _list.CheckedChanged += (_, _) => ShowBars();
        _list.GroupChosen += async (_, e) => await SetGroupAsync(new[] { e.App }, e.Group, e.GroupId);
        _list.NotRight += (_, item) => NotRight?.Invoke(this, item);
        _list.SendChanged += async (_, item) => await SetSendAsync(item);

        BuildSelectionBar();
        _next.LinkClicked += (_, _) => { if (_offersSending) SeeNames?.Invoke(this, EventArgs.Empty); else ShowUnsorted(); };
        _names.LinkClicked += (_, _) => SeeNames?.Invoke(this, EventArgs.Empty);
        _next.Dock = _selectionBar.Dock = DockStyle.Fill;
        _bars.Controls.Add(_next);
        _bars.Controls.Add(_selectionBar);

        _rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var (control, type, size) in new (Control, SizeType, float)[]
                 {
                     (header, SizeType.Absolute, Px(50)), (_rules, SizeType.Absolute, Px(56)), (filters, SizeType.Absolute, Px(48)), (_tabs, SizeType.Absolute, 0), (_names, SizeType.Absolute, 0), (lists, SizeType.Percent, 100), (_bars, SizeType.Absolute, 0),
                 })
        {
            _rows.RowStyles.Add(new RowStyle(type, size));
            control.Dock = DockStyle.Fill;
            _rows.Controls.Add(control, 0, _rows.RowStyles.Count - 1); // Named, because a hidden control would let the next one take its row.
        }
        Controls.Add(_rows);
        Resize += (_, _) => { PlaceFilters(); FitNeeded(); ShowBars(); };
        Fill();
    }

    internal static LinkLabel PlainLink() => new()
    {
        Font = Theme.Hint, ForeColor = Theme.TextSecondary, LinkColor = Theme.Accent, ActiveLinkColor = Theme.AccentDark, BackColor = Theme.CardBg, UseMnemonic = false,
    };

    private void BuildSelectionBar()
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Theme.CardBg };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _selectionText.Anchor = AnchorStyles.Left;
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, BackColor = Theme.CardBg };
        var allow = new FlatButton("Always allow", FlatButton.Kind.Primary);
        var times = new FlatButton("Set times", FlatButton.Kind.Secondary, Theme.Glyph.Clock);
        var block = new FlatButton("Block", FlatButton.Kind.Danger, Theme.Glyph.Blocked);
        allow.Click += async (_, _) => await SetGroupAsync(_list.CheckedApps, Group.Always);
        // "Set times" asks which group's times, from the parent's app groups.
        times.Click += (_, _) =>
        {
            var menu = new ContextMenuStrip { Font = Theme.Body };
            MenuRenderer.Apply(menu);
            foreach (var g in _status?.Groups ?? new List<AppGroup>())
            {
                var id = g.Id;
                menu.Items.Add(g.Label, null, async (_, _) => await SetGroupAsync(_list.CheckedApps, Group.Scheduled, id));
            }
            if (menu.Items.Count == 0) menu.Items.Add("At set times", null, async (_, _) => await SetGroupAsync(_list.CheckedApps, Group.Scheduled));
            menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
            menu.Show(times, new Point(0, times.Height));
        };
        block.Click += async (_, _) => await SetGroupAsync(_list.CheckedApps, Group.Blocked);
        new ToolTip().SetToolTip(times, "Puts them in a group, such as Games, and its times apply.");
        buttons.Controls.AddRange(new Control[] { allow, times, block });
        // No space above or below the buttons, or the bar's padding cuts off their bottom edge.
        buttons.Margin = Padding.Empty;
        foreach (Control b in buttons.Controls) b.Margin = PxPad(8, 0, 0, 0);
        grid.Controls.Add(_selectionText, 0, 0);
        grid.Controls.Add(buttons, 1, 0);
        _selectionBar.Controls.Add(grid);
    }

    /// <summary>What FocusGuard knows about every program it has looked at.</summary>
    public IReadOnlyCollection<FoundItem> Found => _found is { } found ? found.Values : Array.Empty<FoundItem>();
    public bool Loading => _found is null;

    public void ShowStatus(StatusInfo status)
    {
        _status = status;
        _apps = status.SeenApps;
        _rules.Say(RulesStrip.ForApps(status));
        _list.SetGroups(status.Groups);
        _list.NamesSent = (status.SendUnknown, status.SendUnknownFrom, status.SendSoon);
        Fill();
        // A program that has turned up since the last look, while the parent has the page open.
        if (_found is not { } found || _loading || !Visible) return;
        var missing = _apps.Where(a => a.IsUnsorted && !found.ContainsKey(a.Path)).Select(a => a.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (missing.IsSubsetOf(_missing)) return;
        _missing = missing;
        _ = LoadAsync();
    }

    /// <summary>Opens the page at the unsorted apps: at the suggestions, or at the others when there are none.</summary>
    public void ShowUnsorted()
    {
        _search.Box.Text = "";
        _groups.Selected = null;
        Show(View.Unsorted);
    }

    /// <summary>Opens the page at one app, wherever it is sorted.</summary>
    public void Find(string name)
    {
        _groups.Selected = null;
        Show(View.All);
        _search.Box.Text = name;
    }

    private void Show(View view)
    {
        _view = view;
        foreach (var (v, pill) in _pills) pill.Selected = v == view;
        if (view == View.Unsorted) _showOthers = _found is not null && !_apps.Any(a => IsUnsorted(a) && !HasNoSuggestion(a)) && _apps.Any(IsUnsorted);
        ClearChoices();
        Fill();
    }

    private void ShowTab(bool others)
    {
        _showOthers = others;
        ClearChoices();
        Fill();
    }

    /// <summary>Ticks on apps that another filter hides would be a surprise.</summary>
    private void ClearChoices() => _list.ClearChecks();

    /// <summary>Asks the service what it knows. The first time it looks at every program, so it can take a minute.</summary>
    public async Task LoadAsync()
    {
        if (_loading) { _loadAgain = true; return; } // Something may have changed since it was asked.
        _loading = true;
        IpcResponse response;
        do
        {
            _loadAgain = false;
            response = await _send(new IpcRequest { Command = IpcCommands.WhatWeFound });
            if (IsDisposed) return;
        }
        while (_loadAgain);
        _loading = false;
        if (response.Found is { } found)
        {
            _uninstallAdvice = response.UninstallAdvice ?? new();
            SetFound(found);
            var installed = await Task.Run(InstalledPrograms.Read);
            if (!IsDisposed) SetInstalled(installed, _uninstallAdvice);
            return;
        }
        _say(false, response.Error);
        if (_found is null) SetFound(new()); // The apps can be sorted without it.
    }

    internal void SetFound(List<FoundItem> found)
    {
        var first = _found is null;
        _found = found.DistinctBy(i => i.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(i => i.Path, StringComparer.OrdinalIgnoreCase);
        if (first && _view == View.Unsorted) Show(View.Unsorted); // Now it is known which of the two lists has something in it.
        else Fill();
        FoundChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void SetInstalled(List<InstalledProgram> installed, List<GuideEntry> advice)
    {
        (_installed, _uninstallAdvice) = (installed, advice);
        Fill();
    }

    /// <summary>Only for an app of which that is the only one known by this program's folder.</summary>
    private UninstallOffer? OfferFor(SeenApp app) =>
        _installed is { } installed && Uninstall.Of(app.Path, installed) is { } program ? _offers.FirstOrDefault(o => o.Program == program) : null;

    private FoundItem? ItemFor(SeenApp app) => _found is { } found && found.TryGetValue(app.Path, out var item) ? item : null;

    private bool IsUnsorted(SeenApp app) => app.IsUnsorted && ItemFor(app) is not { AlwaysOpen: true };

    /// <summary>FocusGuard doesn't know it or, as with a browser, the choice depends on the family.</summary>
    private bool HasNoSuggestion(SeenApp app) => ProgramGuide.Suggested(ItemFor(app), _status?.Groups ?? new()) is null;

    /// <summary>
    /// The kind of app for the list of groups: the group it is in or, for a blocked or always allowed one, the group it
    /// would belong in. So "Games" shows a blocked game too.
    /// </summary>
    private string? KindOf(SeenApp app) => app.GroupId ?? ItemFor(app)?.GroupId;

    private bool IsIn(View view, SeenApp app) => view switch
    {
        View.Unsorted => IsUnsorted(app),
        View.Allowed => !app.IsUnsorted && (app.Group == Group.Always || app.GroupAlways),
        View.Blocked => app.Group == Group.Blocked && app.RuleId is not null,
        _ => true,
    };

    private bool Matches(SeenApp app, string term) => term.Length == 0 ||
        new[] { app.DisplayName, app.ExeName, app.RuleName, ItemFor(app)?.Name, ItemFor(app)?.What, ItemFor(app)?.Company }
            .Any(t => t?.Contains(term, StringComparison.CurrentCultureIgnoreCase) == true);

    /// <summary>Programs that are never closed and so aren't on the apps list: antivirus, and what the PC's own parts need.</summary>
    private List<SeenApp> Needed()
    {
        var listed = _apps.Select(a => a.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Found.Where(i => i.AlwaysOpen && !listed.Contains(i.Path))
            .Select(i => new SeenApp { Path = i.Path, ExeName = Path.GetFileName(i.Path), DisplayName = i.Name, Group = Group.Always, KeptOpen = true }).ToList();
    }

    private void Fill()
    {
        var term = _search.Box.Text.Trim();
        var unsorted = _view == View.Unsorted;
        var waiting = _apps.Where(IsUnsorted).ToList();
        _pills[View.Unsorted].Text = waiting.Count > 0 ? $"Unsorted ({waiting.Count})" : "Unsorted";

        _offers = _installed is null || _found is null ? new() : Uninstall.Offers(_installed, _apps, _found.Values, _uninstallAdvice, _status?.OtherAccounts == true, DateTimeOffset.Now);
        var listed = _offers.Where(o => o.Listed).ToList();
        _pills[View.NotNeeded].Text = listed.Count > 0 ? $"{NotNeededText} ({listed.Count})" : NotNeededText;
        var notNeeded = _view == View.NotNeeded;

        var inView = notNeeded ? listed.Select(o => o.App).ToList() : _apps.Where(a => IsIn(_view, a)).ToList();
        _groups.SetGroups(_status?.Groups ?? new(), inView.Count, id => inView.Count(a => KindOf(a) == id));
        if (_groups.Selected is { } kind) inView = inView.Where(a => KindOf(a) == kind).ToList();

        // Before the first look is over nothing is known, so the two lists would be a guess.
        var (suggestions, others) = _found is null ? (0, 0) : (inView.Count(a => !HasNoSuggestion(a)), inView.Count(HasNoSuggestion));
        _suggested.Text = suggestions > 0 ? $"Suggestions ({suggestions})" : "Suggestions";
        _noSuggestion.Text = others > 0 ? $"No suggestion ({others})" : "No suggestion";
        (_suggested.Selected, _noSuggestion.Selected) = (!_showOthers, _showOthers);
        if (unsorted) inView = _found is null ? new() : inView.Where(a => HasNoSuggestion(a) == _showOthers).ToList();

        if (notNeeded)
        {
            var kindOnly = _groups.Selected;
            var paths = _apps.Select(a => a.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _uninstall.SetOffers(listed.Where(o => (kindOnly is null || KindOf(o.App) == kindOnly) && (Matches(o.App, term) || o.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase))).ToList(),
                a => paths.Contains(a.Path), _installed is null ? "Looking at the apps on this PC. The first time can take a minute." : EmptyText(term) ?? "FocusCollie hasn’t found any apps you may not need.");
        }
        (_uninstall.Visible, _listCard.Visible) = (notNeeded, !notNeeded);

        var shown = inView.Where(a => Matches(a, term)).ToList();
        var needed = _view == View.All && _groups.Selected is null ? Needed() : new();
        _needed.Visible = needed.Count > 0 && term.Length == 0;
        if (_needed.Visible)
        {
            var link = _showNeeded ? "Hide the programs this PC needs" : needed.Count == 1 ? "Show 1 program this PC needs" : $"Show {needed.Count} programs this PC needs";
            link = Words.Tr(link); // The same words as are shown, for how long the link is.
            _needed.Text = link + "  " + Words.Tr("Never closed, so there’s nothing to choose.");
            _needed.LinkArea = new LinkArea(0, link.Length);
            FitNeeded();
        }
        // Someone who looks for one by name is told that it is fine.
        var fixedApps = _showNeeded || term.Length > 0 ? needed.Where(a => Matches(a, term)).ToList() : new();
        shown.AddRange(fixedApps);

        _list.NewFirst = _view == View.All;
        _list.Explain = !unsorted ? NewKind.None : _showOthers ? NewKind.Others : NewKind.Suggested;
        _list.Found = _found;
        _list.BlockingOn = _status?.Enabled == true;
        _list.EmptyText = EmptyText(term);
        _list.SetApps(shown, fixedApps.Select(a => a.Path));
        _selectAll.Invalidate();
        _tabs.Visible = unsorted;
        SetRow(TabsRow, unsorted ? LogicalToDeviceUnits(42) : 0);
        ShowBars();
    }

    /// <summary>One line, or two where the words are too long for the width.</summary>
    private void FitNeeded() => _needed.Height = Math.Max(Px(34),
        TextRenderer.MeasureText(_needed.Text, _needed.Font, new Size(Math.Max(Px(100), _needed.Width - _needed.Padding.Horizontal - Px(26)), 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + Px(8));

    private string? EmptyText(string term)
    {
        // Someone who has just read a website's name in a pop-up may well look for it here.
        if (term.Length > 1 && _status?.Sites.FirstOrDefault(s => s.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase)) is { } site) return $"{site.Name} is on the Websites page.";
        if (_view == View.Unsorted && _found is null) return "Looking at each program. The first time can take a minute.";
        if (term.Length > 0) return "No apps match.";
        if (_groups.SelectedName is { } name) return $"No apps here belong in {name}.";
        return _view switch
        {
            View.Unsorted when _showOthers => "Every app here has a suggestion or is sorted.",
            View.Unsorted => "There are no suggestions waiting for you.",
            View.Blocked => "No apps are blocked.",
            _ => null,
        };
    }

    // ---------- The bar at the bottom ----------

    /// <summary>The bar at the bottom is about the ticked apps or, with none ticked, the suggestions, whichever view is open.</summary>
    private void ShowBars()
    {
        var ticked = _list.CheckedApps.Count;
        _selectionText.Text = $"{ticked} selected";
        var next = ticked == 0 && NextStep();
        _selectionBar.Visible = ticked > 0;
        _next.Visible = next;
        _bars.Visible = ticked > 0 || next;
        SetRow(BarRow, ticked > 0 ? LogicalToDeviceUnits(70) : next ? LogicalToDeviceUnits(10) + _next.HeightFor(Width) : 0);
        var names = _view == View.Unsorted && _showOthers && AboutNames();
        _names.Visible = names;
        SetRow(NamesRow, names ? LogicalToDeviceUnits(10) + _names.HeightFor(Width) : 0);
    }

    private bool OnSuggestions => _view == View.Unsorted && !_showOthers;

    /// <summary>Works out what the bar at the bottom says. False when there is nothing to say.</summary>
    private bool NextStep()
    {
        if (_found is null || _status is not { } status || _view == View.NotNeeded) return false; // Accepting there would look like removing.
        var ready = ToAccept().Count;
        var learning = status.Learning;
        _offersSending = false;
        // Its answers bring more suggestions. On their own page the ones that are ready come first, and starting to block always does.
        if (learning is not { Finished: true } && !(OnSuggestions && ready > 0) && !(_view == View.Unsorted && _showOthers) && WaitingADay is > 0 and var waiting)
        {
            _offersSending = true;
            _next.Say(waiting == 1 ? "1 name waits a day" : $"{waiting} names wait a day", "Their names wait a day before they’re sent to us. You can send them now instead, and new ones within minutes.", "See what’s sent");
            _next.Buttons("Send them now", FlatButton.Kind.Primary, SendNowAsync, ready == 0 ? null : ready == 1 ? "Accept 1 suggestion" : $"Accept all {ready}", AcceptAsync);
            return true;
        }
        if (ready > 0)
        {
            _next.Say(ready == 1 ? "1 suggestion" : $"{ready} suggestions", "Change any you don’t agree with, then accept the rest.", OnSuggestions ? null : ready == 1 ? "See it" : "See them");
            // Accepting comes first, but a parent can start without it. The question that follows says how many are waiting.
            _next.Buttons(ready == 1 ? "Accept it" : $"Accept all {ready}", FlatButton.Kind.Primary, AcceptAsync, learning is { Finished: true } ? "Start blocking" : null, Start);
            return true;
        }
        // On its own list, some may only be hidden by the search or the group.
        if (learning is null || (OnSuggestions && _apps.Any(a => IsUnsorted(a) && !HasNoSuggestion(a)))) return false;
        if (learning.Finished)
        {
            if (learning.Early) _next.Say(Learning.ReadyTitle, Learning.ReadyText(0, learning.Unknown ?? 0, learning.Choose ?? 0));
            else _next.Say("Learning has finished", "You can start blocking when you’re ready." + Learning.MayClose(learning.Choose ?? 0, others: false));
            _next.Buttons("Start blocking", FlatButton.Kind.Primary, Start);
            return true;
        }
        if (!OnSuggestions) return false;
        _next.Say("No suggestions left", "FocusCollie is still learning about this PC. It will tell you when it has finished.");
        _next.Buttons("End learning", FlatButton.Kind.Secondary, Start);
        return true;

        Task Start() { StartBlocking?.Invoke(this, EventArgs.Empty); return Task.CompletedTask; }
    }

    /// <summary>Names on the one-day wait of a parent who said yes before 0.8.0.</summary>
    public int WaitingADay => _status is { } s ? UnknownPrograms.WaitingADay(Found, s.SendUnknown, s.SendUnknownFrom, s.SendSoon, DateTimeOffset.Now) : 0;

    /// <summary>Ends the one-day wait, for these names and new ones.</summary>
    public async Task SendNowAsync()
    {
        var response = await _send(new IpcRequest { Command = IpcCommands.SetSendUnknown, Enabled = true, Confirmed = true });
        if (IsDisposed) return;
        _say(response.Ok, response.Ok ? "Thank you. The names are sent one at a time, about one a minute. Most answers come within a few hours." : response.Error);
    }

    private bool AboutNames()
    {
        const string link = "See what’s sent";
        var apps = _apps.Where(a => IsUnsorted(a) && ItemFor(a) is not { Known: true }).ToList();
        if (_status is not { } status || apps.Count == 0) return false;
        var canSend = apps.Any(a => ItemFor(a) is { } item && UnknownPrograms.StageOf(item, status.SendUnknown, status.SendUnknownFrom, status.SendSoon).Stage is not (NameStage.None or NameStage.Private));
        var closed = _apps.Count(a => IsUnsorted(a) && HasNoSuggestion(a) && AppList.IsClosedForNow(a, status.Enabled)); // Every one on this list, browsers too.
        var alert = closed == 0 ? null : closed == 1 ? "1 is closed until it’s sorted" : $"{closed} are closed until they’re sorted";
        if (!canSend)
        {
            _names.Say(alert ?? "You can leave these for now", "Their names aren’t sent to us. Choose for any you know.");
            _names.Buttons(null);
        }
        else if (status.SendUnknown != true)
        {
            _names.Say(alert ?? "Can we look these up for you?", "Send us the names we don’t know and we’ll find out what they are.", link);
            _names.Buttons("Send names", FlatButton.Kind.Secondary, () => SetSendingAsync(true));
        }
        else
        {
            var text = status.SendUnknownFrom is { } from && from > DateTimeOffset.Now ? $"The names we don’t know will be sent to us after {Format.When(from)}, so we can look them up." : "We’re looking up the ones we don’t know. Any answer goes to Suggestions.";
            _names.Say(alert ?? "You don’t need to do anything here", text + (alert is null ? "" : " Choose for any you need now."), link);
            if (WaitingADay > 0)
            {
                _names.Say(alert ?? "Their names wait a day before they’re sent", "You can send them now, and new ones within minutes, so that we can look them up sooner.", link);
                _names.Buttons("Send them now", FlatButton.Kind.Primary, SendNowAsync, "Stop sending", () => SetSendingAsync(false));
            }
            else _names.Buttons("Stop sending", FlatButton.Kind.Secondary, () => SetSendingAsync(false));
        }
        return true;
    }

    private void SetRow(int row, float height)
    {
        if (_rows.RowStyles.Count > row && Math.Abs(_rows.RowStyles[row].Height - height) > 0.5f) _rows.RowStyles[row].Height = height;
    }

    /// <summary>The list of groups sits at the right of the filters, or below them where the window is too narrow for both.</summary>
    private void PlaceFilters()
    {
        if (Width < Px(50)) return;
        Tray.ParentForm.FilterPill.Fit(_pills.Values, Width, _groups.Width);
        _pillFlow.Location = PxPoint(0, 6);
        var fits = _pillFlow.Width + _groups.Width <= Width;
        _groups.Location = fits ? new Point(Width - _groups.Width, LogicalToDeviceUnits(6)) : new Point(0, LogicalToDeviceUnits(46));
        SetRow(PillsRow, LogicalToDeviceUnits(fits ? 48 : 88));
    }

    // ---------- Changes ----------

    /// <summary>
    /// The suggestions the button would accept. Where they are on show, a search or a group decides what "all" means;
    /// on the other views it is every one of them.
    /// </summary>
    private List<FoundChoice> ToAccept()
    {
        var groups = _status?.Groups ?? new();
        return (OnSuggestions ? _list.Shown : _apps.Where(IsUnsorted)).Select(a => (App: a, Choice: ProgramGuide.Suggested(ItemFor(a), groups))).Where(x => x.Choice is not null)
            .Select(x => new FoundChoice(x.App.Path, x.Choice!.Value.Group, x.Choice.Value.GroupId)).ToList();
    }

    private async Task AcceptAsync()
    {
        var choices = ToAccept();
        if (choices.Count == 0) return;
        _next.SetBusy("Saving…");
        var response = await _send(new IpcRequest { Command = IpcCommands.AcceptFound, Choices = choices });
        if (IsDisposed) return;
        _next.SetBusy(null);
        ShowBars();
        if (!response.Ok) { _say(false, response.Error); return; }
        if (response.Found is { } found) SetFound(found);
        _say(true, choices.Count == 1 ? "1 app sorted." : $"{choices.Count} apps sorted.");
    }

    /// <summary>Blocks one app, for a parent who chose that over uninstalling it.</summary>
    public Task BlockAsync(SeenApp app) => SetGroupAsync(new[] { app }, Group.Blocked);

    /// <summary>Whether blocking an app is a choice: FocusGuard has it on its list, and it isn't blocked already.</summary>
    public bool CanBlock(SeenApp app) => _apps.Any(a => a.Path.Equals(app.Path, StringComparison.OrdinalIgnoreCase) && !(a.Group == Group.Blocked && a.RuleId is not null));

    private async Task SetGroupAsync(IReadOnlyList<SeenApp> apps, Group group, string? groupId = null)
    {
        if (apps.Count == 0) return;
        // The same request as for the suggestions, so one that is always allowed is tied to the company that signed it.
        var response = await _send(new IpcRequest { Command = IpcCommands.AcceptFound, Choices = apps.Select(a => new FoundChoice(a.Path, group, groupId)).ToList() });
        if (IsDisposed) return;
        if (!response.Ok) { _say(false, response.Error); return; }
        if (response.Found is { } found) SetFound(found);
        _list.ClearChecks();
        var what = apps.Count == 1 ? apps[0].DisplayName : $"{apps.Count} apps";
        _say(true, $"{what}: {(_status ?? new StatusInfo()).Choice(group, groupId)}.");
    }

    /// <summary>From here nothing is sent for a few minutes, so there is time to look at the names. The page with the names can start it at once.</summary>
    private async Task SetSendingAsync(bool on)
    {
        var response = await _send(new IpcRequest { Command = IpcCommands.SetSendUnknown, Enabled = on });
        if (IsDisposed) return;
        _say(response.Ok, !response.Ok ? response.Error : on ? "Thank you. Sending starts in 5 minutes, so you can look at the names first." : "No more names will be sent.");
    }

    /// <summary>Takes one program's name off the list to send, or puts it back.</summary>
    public async Task SetSendAsync(FoundItem item)
    {
        var response = await _send(new IpcRequest { Command = IpcCommands.SetSendProgram, ExePath = item.Path, Enabled = item.LeftOut });
        if (IsDisposed) return;
        if (!response.Ok) { _say(false, response.Error); return; }
        SetFound(Found.Select(i => i.Path.Equals(item.Path, StringComparison.OrdinalIgnoreCase) ? i with { LeftOut = !item.LeftOut } : i).ToList());
        _say(true, item.LeftOut ? $"{item.Name}: its name can be sent." : $"{item.Name}: its name won’t be sent.");
    }
}

/// <summary>A card with what the next step is, in a title and a line of text that may end in a link, and up to two buttons.</summary>
internal sealed class StepBar : Card
{
    private readonly Label _title = Theme.Label("", Theme.CardTitle);
    private readonly LinkLabel _text = AppsPage.PlainLink();
    private readonly FlatButton _main = new("Accept all", FlatButton.Kind.Primary) { Anchor = AnchorStyles.Right };
    private readonly FlatButton _other = new("Start blocking", FlatButton.Kind.Secondary) { Anchor = AnchorStyles.Right, Visible = false };
    private Func<Task>? _onMain, _onOther;
    private bool _hasMain, _hasOther;
    private readonly TableLayoutPanel _grid = new() { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2, BackColor = Theme.CardBg, Margin = Padding.Empty };

    public StepBar()
    {
        Padding = PxPad(16, 8, 12, 8);
        var grid = _grid;
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(22)));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        foreach (var label in new System.Windows.Forms.Label[] { _title, _text })
        {
            label.AutoSize = false;
            label.Dock = DockStyle.Fill;
            label.Margin = Padding.Empty;
        }
        _text.LinkClicked += (_, _) => LinkClicked?.Invoke(this, EventArgs.Empty);
        _main.Click += async (_, _) => { if (_onMain is { } action) await action(); };
        _other.Click += async (_, _) => { if (_onOther is { } action) await action(); };
        grid.Controls.Add(_title, 0, 0);
        grid.Controls.Add(_text, 0, 1);
        grid.Controls.Add(_other, 1, 0);
        grid.Controls.Add(_main, 2, 0);
        grid.SetRowSpan(_other, 2);
        grid.SetRowSpan(_main, 2);
        Controls.Add(grid);
    }

    public event EventHandler? LinkClicked;

    public void Say(string title, string text, string? link = null)
    {
        _title.Text = title;
        (text, link) = (Words.Tr(text), link is null ? null : Words.Tr(link)); // The same words as are shown, for where the link is.
        var all = link is null ? text : $"{text} {link}";
        if (_text.Text == all) return;
        _text.Text = all;
        _text.LinkArea = link is null ? new LinkArea(0, 0) : new LinkArea(text.Length + 1, link.Length);
    }

    public void Buttons(string? main, FlatButton.Kind kind = FlatButton.Kind.Primary, Func<Task>? onMain = null, string? other = null, Func<Task>? onOther = null)
    {
        (_onMain, _onOther) = (onMain, onOther);
        (_main.Visible, _other.Visible) = (_hasMain, _hasOther) = (main is not null, other is not null);
        if (main is not null) { _main.SetText(main); _main.SetKind(kind); }
        if (other is not null) _other.SetText(other);
    }

    public void SetBusy(string? text) => _main.SetBusy(text);

    /// <summary>Room for the title and for the text, which takes more lines in a narrow window.</summary>
    public int HeightFor(int width)
    {
        var buttons = (_hasMain ? _main.Width + Px(6) : 0) + (_hasOther ? _other.Width + Px(6) : 0);
        var room = Math.Max(Px(80), width - Padding.Horizontal - buttons - Px(12));
        var title = Math.Max(Px(22), TextRenderer.MeasureText(_title.Text, _title.Font, new Size(room, 0), TextFormatFlags.WordBreak).Height + Px(1));
        if (_grid.RowStyles[0].Height != title) _grid.RowStyles[0].Height = title;
        return Math.Max(Px(62), Padding.Vertical + title + TextRenderer.MeasureText(_text.Text, _text.Font, new Size(room, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + Px(6));
    }
}

/// <summary>A word with a line under it when chosen, to switch between two lists.</summary>
internal sealed class LineTab : DrawnControl
{
    private bool _selected;

    public LineTab(string text)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        Font = Theme.BodyBold;
        Height = Px(34);
        Margin = PxPad(0, 0, 18, 0);
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.PageTab;
        Text = text;
    }

    public bool Selected { get => _selected; set { if (_selected == value) return; _selected = value; Invalidate(); } }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        Width = TextRenderer.MeasureText(Text, Theme.BodyBold).Width + Px(8);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.WindowBg);
        TextRenderer.DrawText(e.Graphics, Text, _selected ? Theme.BodyBold : Theme.Body, new Rectangle(0, 0, Width, Height - Px(3)), _selected ? Theme.Accent : Theme.TextSecondary,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        if (!_selected) return;
        using var line = new SolidBrush(Theme.Accent);
        e.Graphics.FillRectangle(line, 0, Height - Px(3), Width, Px(3));
    }
}

/// <summary>Shows only one kind of app, such as Games. One box however many groups a parent makes.</summary>
internal sealed class GroupPicker : DrawnControl
{
    private const string All = "All groups";
    private List<AppGroup> _groups = new();
    private int _all;
    private Dictionary<string, int> _counts = new();
    private string? _selected;

    public GroupPicker()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Font = Theme.Body;
        Size = new Size(Math.Max(Px(150), TextRenderer.MeasureText(All, Font).Width + Px(42)), Px(32));
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.ComboBox;
        TabStop = true;
        Text = All;
    }

    public event EventHandler? Chosen;

    /// <summary>The group's id, or null for all of them.</summary>
    public string? Selected { get => _selected; set { _selected = value; Text = SelectedName ?? All; Invalidate(); } }
    public string? SelectedName => _groups.FirstOrDefault(g => g.Id == _selected)?.Name;
    /// <summary>The number shown beside the group with this id.</summary>
    public int CountOf(string id) => _counts.GetValueOrDefault(id);

    /// <param name="all">How many apps there are in all.</param>
    /// <param name="count">How many belong in the group with this id. Counted now, because the page then narrows its list to the chosen group.</param>
    public void SetGroups(List<AppGroup> groups, int all, Func<string, int> count)
    {
        (_groups, _all, _counts) = (groups, all, groups.Select(g => g.Id).Distinct().ToDictionary(id => id, count));
        Selected = SelectedName is null ? null : _selected; // Its group may have been deleted, or renamed.
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        Focus();
        Open();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Space or Keys.Enter or Keys.Down) { e.Handled = true; Open(); }
    }

    protected override bool IsInputKey(Keys keyData) => keyData == Keys.Down || base.IsInputKey(keyData);

    private void Open()
    {
        var menu = new ContextMenuStrip { Font = Theme.Body, ShowImageMargin = false };
        MenuRenderer.Apply(menu);
        void Add(string text, string? id, int count) => menu.Items.Add(new ToolStripMenuItem(text.Replace("&", "&&"), null, (_, _) => { Selected = id; Chosen?.Invoke(this, EventArgs.Empty); })
        {
            Font = id == _selected ? Theme.BodyBold : Theme.Body, ShortcutKeyDisplayString = count.ToString(),
        });
        Add(All, null, _all);
        foreach (var g in _groups) Add(g.Name, g.Id, CountOf(g.Id));
        menu.MinimumSize = new Size(Width, 0);
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(this, new Point(Width, Height + Px(2)), ToolStripDropDownDirection.BelowLeft);
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.WindowBg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var on = _selected is not null;
        using (var path = Theme.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), Px(6)))
        using (var pen = new Pen(on || Focused ? Theme.Accent : Theme.Border))
        {
            g.FillPath(Brushes.White, path);
            g.DrawPath(pen, path);
        }
        var colour = on ? Theme.Accent : Theme.Text;
        TextRenderer.DrawText(g, Text, on ? Theme.BodyBold : Theme.Body, new Rectangle(Px(10), 0, Width - Px(38), Height), colour,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        using var chevron = Theme.Icon(9f);
        TextRenderer.DrawText(g, Theme.Glyph.ChevronDown, chevron, new Rectangle(Width - Px(28), 0, Px(24), Height), on ? Theme.Accent : Theme.TextSecondary,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}
