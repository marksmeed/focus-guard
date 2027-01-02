using System.Drawing.Drawing2D;
using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>Raised when the parent picks a group for one app from its row menu.</summary>
internal sealed class GroupChosenEventArgs : EventArgs
{
    public GroupChosenEventArgs(SeenApp app, Group group, string? groupId = null)
    {
        GroupId = groupId;
        App = app;
        Group = group;
    }

    public SeenApp App { get; }
    public Group Group { get; }
    /// <summary>For Group.Scheduled: the app group chosen.</summary>
    public string? GroupId { get; }
}

/// <summary>How the list explains new apps: not at all, with a suggestion, or for the others with where their name has got to.</summary>
internal enum NewKind { None, Suggested, Others }

/// <summary>
/// The apps list (design spec v1): 48px rows with a tick box, the app's own icon, its name with the .exe underneath,
/// a coloured status pill and a menu to move it to another group. Updates in place, keeping ticks and scroll position.
/// </summary>
internal sealed class AppList : UserControl
{
    private static readonly int PlainRow = Px(48);
    /// <summary>With two lines for what the program does.</summary>
    private static readonly int TallRow = Px(64);
    internal static readonly int CheckSize = Px(18);
    // Wide enough for the longest one in this language.
    private readonly int PillWidth = new[] { "Suggested: Always allowed", $"Suggested: {Words.Tr("Utilities")}" }
        .Max(text => Math.Max(Px(170), TextRenderer.MeasureText(text, Theme.Hint, Size.Empty, TextFormatFlags.NoPadding).Width + Px(24)));
    private static readonly int MenuWidth = Px(40);

    private int RowHeight => Explain == NewKind.Suggested ? TallRow : PlainRow;

    private readonly VScrollBar _scroll = new() { Dock = DockStyle.Right, SmallChange = PlainRow, LargeChange = PlainRow * 5 };
    private readonly ToolTip _tip = new() { InitialDelay = 600, ReshowDelay = 200 };
    private readonly ContextMenuStrip _menu = new() { Font = Theme.Body, ShowImageMargin = true };
    private readonly HashSet<string> _checked = new(StringComparer.OrdinalIgnoreCase);
    private List<SeenApp> _apps = new();
    private List<AppGroup> _groups = new();
    private HashSet<string> _fixed = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _sameName = new(StringComparer.CurrentCultureIgnoreCase);
    private int _hover = -1;
    private int _tipRow = -1;
    private SeenApp? _menuApp;

    public AppList()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Theme.CardBg;
        Font = Theme.Body;
        Controls.Add(_scroll);
        MenuRenderer.Apply(_menu);
        _scroll.ValueChanged += (_, _) => Invalidate();

        _dontSend.Click += (_, _) => { if (_menuApp is { } app && ItemFor(app) is { } item) SendChanged?.Invoke(this, item); };
        _notRight.Click += (_, _) => { if (_menuApp is { } app && ItemFor(app) is { } item) NotRight?.Invoke(this, item); };
        _uninstall.Click += (_, _) => { if (_menuApp is { } app) UninstallChosen?.Invoke(this, app); };
        SetGroups(new List<AppGroup>());
    }

    /// <summary>The list holds websites, not apps: the wording changes and a site can be taken off the list.</summary>
    public bool Websites { get; init; }

    /// <summary>The list holds the websites inside one ready-made group: no tick boxes, and a website can go back to the group's setting.</summary>
    public bool InsideGroup { get; init; }

    /// <summary>For websites: the parent wants to see what is in a ready-made group.</summary>
    public event EventHandler<SeenApp>? LookInside;

    /// <summary>For websites: the parent chose to take one off the list.</summary>
    public event EventHandler<SeenApp>? RemoveChosen;

    /// <summary>What each row says about a new app.</summary>
    public NewKind Explain { get; set; }
    /// <summary>What FocusGuard knows about each program, by path. Null before it has looked.</summary>
    public IReadOnlyDictionary<string, FoundItem>? Found { get; set; }
    /// <summary>Whether names are sent, and from when.</summary>
    public (bool? On, DateTimeOffset? From, bool Soon) NamesSent { get; set; }
    public bool BlockingOn { get; set; }

    /// <summary>The parent says what FocusGuard thinks of a program isn't right.</summary>
    public event EventHandler<FoundItem>? NotRight;
    /// <summary>The parent took a program's name off the list to send, or put it back.</summary>
    public event EventHandler<FoundItem>? SendChanged;

    /// <summary>Whether an app can be uninstalled from its menu.</summary>
    public Func<SeenApp, bool> CanUninstall { get; set; } = _ => false;
    public event EventHandler<SeenApp>? UninstallChosen;

    private FoundItem? ItemFor(SeenApp app) => Found is { } found && found.TryGetValue(app.Path, out var item) ? item : null;
    private NameStatus StageOf(FoundItem item) => UnknownPrograms.StageOf(item, NamesSent.On, NamesSent.From, NamesSent.Soon);
    private string NameOf(SeenApp app) => Explain != NewKind.None && ItemFor(app) is { Name.Length: > 0 } item ? item.Name : app.DisplayName;

    /// <summary>On no list, with nothing keeping it open: FocusGuard closes it when it is opened.</summary>
    public static bool IsClosedForNow(SeenApp app, bool blockingOn) => blockingOn && app is { RuleId: null, Unchecked: false } && app.Group != Group.Always;

    /// <summary>Rebuilds the per-app menu: Always allowed, one entry per app group (its times), then Blocked.</summary>
    public void SetGroups(List<AppGroup> groups)
    {
        _groups = groups;
        var key = string.Join("|", groups.Select(g => g.Id + ":" + g.Label));
        if (_menu.Tag as string == key && _menu.Items.Count > 0) return;
        _menu.Tag = key;
        _menu.Items.Clear();
        AddMenuItem("Always allowed", Group.Always, Theme.Ok, null);
        if (groups.Count == 0) AddMenuItem("At set times", Group.Scheduled, Theme.Warn, null);
        foreach (var g in groups) AddMenuItem(g.Label, Group.Scheduled, g.AlwaysAllowed ? Theme.Ok : Theme.Warn, g.Id);
        AddMenuItem("Blocked", Group.Blocked, Theme.Stop, null);
        if (!Websites)
        {
            _afterChoices = new ToolStripSeparator();
            _dontSend.Text = "Don’t send this name";
            _menu.Items.AddRange(new ToolStripItem[] { _afterChoices, _dontSend, _notRight, _uninstall });
            return;
        }
        _look = new ToolStripMenuItem(LookText);
        _look.Click += (_, _) => { if (_menuApp is { } app) LookInside?.Invoke(this, app); };
        _menu.Items.Add(_look);
        var remove = new ToolStripMenuItem(InsideGroup ? "Use the group’s setting" : "Remove from the list");
        remove.Click += (_, _) => { if (_menuApp is { } app) RemoveChosen?.Invoke(this, app); };
        _menu.Items.Add(remove);
    }

    private const string LookText = "See what’s in it";
    private ToolStripMenuItem _look = new();
    private ToolStripSeparator _afterChoices = new();
    private readonly ToolStripMenuItem _dontSend = new();
    private readonly ToolStripMenuItem _notRight = new("Not right?");
    private readonly ToolStripMenuItem _uninstall = new("Uninstall…");

    public event EventHandler? CheckedChanged;
    public event EventHandler<GroupChosenEventArgs>? GroupChosen;

    public IReadOnlyList<SeenApp> CheckedApps => _apps.Where(a => _checked.Contains(a.Path)).ToList();

    /// <summary>Put apps that aren't sorted yet at the top (the All view), then the rest A to Z.</summary>
    public bool NewFirst { get; set; }
    /// <summary>Said when a search or filter leaves no rows.</summary>
    public string? EmptyText { get; set; }

    /// <summary>Shows these apps, A to Z. Ticks on apps still in the list are kept, so the list can refresh while the parent works.</summary>
    /// <param name="fixedApps">The ones with nothing to choose, because they are never closed.</param>
    public void SetApps(List<SeenApp> apps, IEnumerable<string>? fixedApps = null)
    {
        _fixed = new(fixedApps ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        // A fixed A to Z order, so rows don't move about as apps are opened and the list refreshes.
        _apps = apps.OrderBy(Rank).ThenBy(NameOf, StringComparer.CurrentCultureIgnoreCase).ThenBy(a => a.Path, StringComparer.OrdinalIgnoreCase).ToList();
        _sameName = Explain == NewKind.None ? new() : apps.GroupBy(NameOf, StringComparer.CurrentCultureIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        _checked.IntersectWith(apps.Select(a => a.Path));
        UpdateScroll();
        Invalidate();
        CheckedChanged?.Invoke(this, EventArgs.Empty); // "Select all" shows how many rows there are, so it always needs to know.

        int Rank(SeenApp a) => SiteListGroups.FromId(a.Path) is not null || !CanChoose(a) ? 0 : NewFirst && a.IsUnsorted ? 1 : 2;
    }

    private bool CanChoose(SeenApp app) => !_fixed.Contains(app.Path);
    private bool CanTick(SeenApp app) => !InsideGroup && CanChoose(app);

    /// <summary>The apps on show, in order, without the ones there is nothing to choose for.</summary>
    public IReadOnlyList<SeenApp> Shown => _apps.Where(CanChoose).ToList();

    /// <summary>Ticked, unticked or partly ticked, counting only the apps the list is showing.</summary>
    public CheckState AllState
    {
        get
        {
            var n = _apps.Count(a => _checked.Contains(a.Path));
            return n == 0 ? CheckState.Unchecked : n == ShownCount ? CheckState.Checked : CheckState.Indeterminate;
        }
    }

    public int ShownCount => _apps.Count(CanChoose);

    /// <summary>Ticks (or unticks) every app the list is showing, so the current filter and search decide what "all" means.</summary>
    public void SetAllChecked(bool on)
    {
        foreach (var a in Shown) { if (on) _checked.Add(a.Path); else _checked.Remove(a.Path); }
        Invalidate();
        CheckedChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearChecks()
    {
        if (_checked.Count == 0) return;
        _checked.Clear();
        Invalidate();
        CheckedChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AddMenuItem(string text, Group group, Color dot, string? groupId)
    {
        var item = new ToolStripMenuItem(text, Dot(dot)) { Tag = (group, groupId), ImageScaling = ToolStripItemImageScaling.None };
        item.Click += (_, _) =>
        {
            if (_menuApp is { } app) GroupChosen?.Invoke(this, new GroupChosenEventArgs(app, group, groupId));
        };
        _menu.Items.Add(item);
    }

    /// <summary>A small round status dot for the menu, in the pill's colour.</summary>
    private static Bitmap Dot(Color colour)
    {
        var bmp = new Bitmap(Px(16), Px(16));
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var b = new SolidBrush(colour);
        g.FillEllipse(b, Px(3), Px(3), Px(10), Px(10));
        return bmp;
    }

    private int ContentWidth => Width - (_scroll.Visible ? _scroll.Width : 0);

    private void UpdateScroll()
    {
        var total = _apps.Count * RowHeight;
        var visible = Math.Max(1, Height);
        _scroll.Visible = total > visible;
        _scroll.Maximum = Math.Max(0, total - 1);
        _scroll.LargeChange = Math.Max(1, visible);
        if (_scroll.Value > Math.Max(0, total - visible)) _scroll.Value = Math.Max(0, total - visible);
        if (!_scroll.Visible) _scroll.Value = 0;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateScroll();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!_scroll.Visible) return;
        var max = Math.Max(0, _scroll.Maximum - _scroll.LargeChange + 1);
        _scroll.Value = Math.Clamp(_scroll.Value - Math.Sign(e.Delta) * RowHeight * 3, 0, max);
    }

    private int RowAt(int y)
    {
        var i = (y + _scroll.Value) / RowHeight;
        return i >= 0 && i < _apps.Count ? i : -1;
    }

    private Rectangle RowBounds(int i) => new(0, i * RowHeight - _scroll.Value, ContentWidth, RowHeight);
    private static Rectangle CheckBounds(Rectangle row) => new(row.X + Px(16), row.Y + (row.Height - CheckSize) / 2, CheckSize, CheckSize);
    private Rectangle MenuBounds(Rectangle row) => new(row.Right - MenuWidth - Px(8), row.Y + (row.Height - Px(32)) / 2, MenuWidth, Px(32));
    private Rectangle PillBounds(Rectangle row) => new(row.Right - MenuWidth - Px(16) - PillWidth, row.Y, PillWidth, RowHeight);
    private int IconLeft => Px(InsideGroup ? 16 : 48);
    private Rectangle TextBounds(Rectangle row) => new(row.X + IconLeft + Px(44), row.Y, PillBounds(row).X - row.X - IconLeft - Px(52), row.Height);

    /// <summary>"See what's in it", straight after the small line of a ready-made group. Empty for any other row.</summary>
    private Rectangle LookBounds(Rectangle row, SeenApp app)
    {
        if (SiteListGroups.FromId(app.Path) is null) return Rectangle.Empty;
        int Wide(string text) => TextRenderer.MeasureText(text, Theme.Hint, Size.Empty, TextFormatFlags.NoPrefix).Width;
        var text = TextBounds(row);
        var width = Wide(LookText);
        return new(text.X + Math.Max(0, Math.Min(Wide(SubFor(app)), text.Width - width)), row.Y + Px(27), width, row.Height - Px(32));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var row = RowAt(e.Y);
        if (row != _hover)
        {
            _hover = row;
            Invalidate();
        }
        Cursor = row >= 0 && CanChoose(_apps[row]) && ((CanTick(_apps[row]) && CheckBounds(RowBounds(row)).Contains(e.Location)) || LookBounds(RowBounds(row), _apps[row]).Contains(e.Location) || MenuBounds(RowBounds(row)).Contains(e.Location))
            ? Cursors.Hand : Cursors.Default;
        if (row != _tipRow)
        {
            _tipRow = row;
            _tip.SetToolTip(this, row >= 0 ? TipFor(_apps[row]) : "");
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = _tipRow = -1;
        _tip.SetToolTip(this, "");
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        Focus();
        var i = RowAt(e.Y);
        if (i < 0) return;
        var app = _apps[i];
        var row = RowBounds(i);
        if (!CanChoose(app)) return;
        if (e.Button == MouseButtons.Left && LookBounds(row, app).Contains(e.Location))
        {
            LookInside?.Invoke(this, app);
            return;
        }
        if (InsideGroup || e.Button == MouseButtons.Right || MenuBounds(row).Contains(e.Location) || PillBounds(row).Contains(e.Location))
        {
            PrepareMenu(app);
            var at = e.Button == MouseButtons.Right ? e.Location : new Point(MenuBounds(row).Right - _menu.Width, row.Bottom - Px(4));
            _menu.Show(this, at);
            return;
        }
        if (!_checked.Add(app.Path)) _checked.Remove(app.Path);
        Invalidate(row);
        CheckedChanged?.Invoke(this, EventArgs.Empty);
    }

    private void PrepareMenu(SeenApp app)
    {
        _menuApp = app;
        if (Websites)
        {
            _menu.Items[^1].Enabled = WebsitesPage.CanRemove(app);
            _look.Visible = SiteListGroups.FromId(app.Path) is not null;
        }
        else
        {
            var item = ItemFor(app);
            _dontSend.Visible = item is { Send: not null } && StageOf(item).Stage is NameStage.Due or NameStage.Off or NameStage.LeftOut;
            _dontSend.Text = item is { LeftOut: true } ? "Send this name" : "Don’t send this name";
            _notRight.Visible = item is not null;
            _uninstall.Visible = CanUninstall(app);
            _afterChoices.Visible = item is not null || _uninstall.Visible;
        }
        foreach (var mi in _menu.Items.OfType<ToolStripMenuItem>())
            mi.Font = mi.Tag is ValueTuple<Group, string?> t && t.Item1 == app.Group && !app.IsUnsorted && (t.Item1 != Group.Scheduled || t.Item2 == app.GroupId)
                ? Theme.BodyBold : Theme.Body;
    }

    /// <summary>The menu of an app that another list on the page shows.</summary>
    public void ShowMenu(SeenApp app, Control by, Point rightEnd)
    {
        PrepareMenu(app);
        _menu.Show(by, rightEnd, ToolStripDropDownDirection.BelowLeft);
    }

    /// <summary>
    /// The small line under the name. An app that won't start with the PC says only that, so the line stays short enough
    /// to read; the tip has the rest.
    /// </summary>
    private string SubFor(SeenApp app)
    {
        var item = ItemFor(app);
        if (!CanChoose(app)) return item?.What ?? app.ExeName;
        if (Explain != NewKind.None)
        {
            var about = item is null ? "FocusCollie hasn’t looked at this one yet" : Explain == NewKind.Suggested ? item.What :
                PcMaker.Short(item) ?? Format.Short(item, StageOf(item)); // The tip has where its name has got to.
            return _sameName.Contains(NameOf(app)) ? $"{app.ExeName} · {about}" : about; // Two of one name: the file tells them apart.
        }
        if (app.StartupStopped) return $"{app.ExeName} · won't start with the PC";
        var sub = app.Starts > 0 || !app.Installed ? app.ExeName : $"{app.ExeName} · not opened yet";
        if (app.AutoSorted) sub += $" · put in {app.GroupName ?? "its group"} automatically";
        // What a parent chose on the Homework page, where it isn't what the coloured label says.
        if (app is { Group: Group.Blocked, InHomework: true }) sub += " · works in homework mode";
        if (app is { Group: Group.Always, InHomework: false, RuleId: not null }) sub += " · closed in homework mode";
        if (app.Unchecked) sub += " · left open until you sort it";
        return sub;
    }

    private string TipFor(SeenApp app)
    {
        var lines = new List<string> { Websites ? app.ExeName : app.Path };
        if (!Websites && app.RuleName is { } rule) lines.Add($"Rule: {rule}");
        if (app.Unchecked) lines.Add("It was running when FocusCollie checked, so it stays open until it’s sorted.");
        if (!Websites && ItemFor(app) is { } item)
        {
            if (PcMaker.Line(item, IsClosedForNow(app, BlockingOn)) is { } from) lines.Insert(0, from);
            if (item.What.Length > 0) lines.Insert(0, item.What);
            if (!item.Decided && UnknownPrograms.Clues(item.Send) is { } clues) lines.Insert(Math.Min(1, lines.Count), clues);
            if (item.Company is { } company) lines.Add($"Signed by {company}");
            if (!item.Decided && StageOf(item) is { Stage: not NameStage.None } name) lines.Add(Format.Of(name, item.Company is not null) + (name.CanWait ? " You don’t have to choose now." : ""));
            if (item is { WouldClose: true, Decided: false }) lines.Add(IsClosedForNow(app, BlockingOn) ? "It’s unsorted, so it is closed when it’s opened." : "Blocking would close this one.");
        }
        if (!CanChoose(app)) return string.Join(Environment.NewLine, lines);
        if (InsideGroup) return string.Join(Environment.NewLine, lines);
        if (app.Starts > 0)
        {
            lines.Add($"Opened {app.Starts} time{(app.Starts == 1 ? "" : "s")}");
            lines.Add($"Last used {Format.When(app.LastSeen)}");
        }
        else
        {
            lines.Add(Websites ? "Not opened in the last 30 days" : "Installed, not opened yet");
        }
        if (app.StartupStopped)
        {
            if (app.AutoSorted) lines.Add($"Put in {app.GroupName ?? "its group"} automatically");
            lines.Add("Won't start with the PC. You can change this under Rules for apps.");
        }
        if (SiteListGroups.FromId(app.Path) is not null)
            return "Checked on this PC against a list that is updated every day.\nA website you add yourself always goes by your own choice.";
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Where an app is now or, with a dashed edge, where FocusGuard suggests to put it.</summary>
    private (Color Fore, Color Back, string Text, bool Dashed) PillFor(SeenApp app)
    {
        if (!CanChoose(app)) return (Theme.Ok, Theme.OkBg, "Always open", false);
        if (Explain == NewKind.Suggested)
            return ProgramGuide.Suggested(ItemFor(app), _groups) switch
            {
                (Group.Always, _) => (Theme.Ok, Theme.CardBg, "Suggested: Always allowed", true),
                (Group.Blocked, _) => (Theme.Stop, Theme.CardBg, "Suggested: Blocked", true),
                (_, var id) when _groups.FirstOrDefault(g => g.Id == id) is { } g => (g.AlwaysAllowed ? Theme.Ok : Theme.Warn, Theme.CardBg, $"Suggested: {g.Name}{(g.AlwaysAllowed ? "" : " times")}", true),
                _ => (Theme.Neutral, Theme.NeutralBg, "Your choice", false),
            };
        if (!Websites && app.IsUnsorted)
            return IsClosedForNow(app, BlockingOn) ? (Theme.Stop, Theme.StopBg, "Closed for now", false) : (Theme.Neutral, Theme.NeutralBg, "Open for now", false);
        var (fore, back, text) = Theme.Pill(app);
        return (fore, back, text, false);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (_apps.Count == 0)
        {
            TextRenderer.DrawText(g, EmptyText ?? (Websites ? "No websites match." : "No apps match."), Theme.Body, new Rectangle(0, 0, ContentWidth, Px(80)), Theme.TextSecondary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }

        var first = Math.Max(0, _scroll.Value / RowHeight);
        var last = Math.Min(_apps.Count - 1, (_scroll.Value + Height) / RowHeight);
        using var linePen = new Pen(Theme.Border);
        for (var i = first; i <= last; i++)
        {
            var app = _apps[i];
            var row = RowBounds(i);
            var isChecked = _checked.Contains(app.Path);
            if (isChecked || i == _hover)
                using (var hb = new SolidBrush(isChecked ? Color.FromArgb(236, 247, 245) : Theme.WindowBg))
                    g.FillRectangle(hb, row);
            if (i < _apps.Count - 1) g.DrawLine(linePen, row.X + Px(16), row.Bottom - 1, row.Right - Px(16), row.Bottom - 1);

            if (CanTick(app)) DrawCheck(g, CheckBounds(row), isChecked ? CheckState.Checked : CheckState.Unchecked);

            var icon = AppIcons.Soon(app.Path, NameOf(app), this);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(icon, row.X + IconLeft, row.Y + (RowHeight - Px(32)) / 2, Px(32), Px(32));

            var (textX, textW) = (TextBounds(row).X, TextBounds(row).Width);
            var name = NameOf(app);
            var isGame = app.GroupId == "games";
            if (SiteListGroups.FromId(app.Path) is not null) isGame = false;
            var tagW = isGame ? Theme.PillWidth("Game", Theme.Hint) + Px(6) : 0;
            var nameW = Math.Min(textW - tagW, TextRenderer.MeasureText(g, name, Theme.BodyBold, Size.Empty, TextFormatFlags.NoPrefix).Width + 2);
            TextRenderer.DrawText(g, name, Theme.BodyBold, new Rectangle(textX, row.Y + Px(5), Math.Max(Px(20), nameW), Px(22)), Theme.Text,
                TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (isGame)
                Theme.DrawPill(g, new Rectangle(textX + nameW + Px(6), row.Y + Px(9), tagW - Px(6), Px(18)), Theme.TextSecondary, Theme.NeutralBg, "Game", Theme.Hint);
            var look = LookBounds(row, app);
            if (look.Width > 0) TextRenderer.DrawText(g, LookText, Theme.Hint, look, Theme.Accent, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, SubFor(app), Theme.Hint, new Rectangle(textX, row.Y + Px(27), look.Width > 0 ? look.X - textX : textW, row.Height - Px(32)), Theme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | (Explain == NewKind.Suggested ? TextFormatFlags.WordBreak : 0));

            var (fore, back, text, dashed) = PillFor(app);
            Theme.DrawPill(g, Rectangle.Inflate(PillBounds(row), 0, -Px(10)), fore, back, text, Theme.Hint, dashed);
            if (!CanChoose(app)) continue;

            var menu = MenuBounds(row);
            if (i == _hover)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using var path = Theme.Rounded(menu, Px(6));
                using var pen = new Pen(Theme.Border);
                using var white = new SolidBrush(Color.White);
                g.FillPath(white, path);
                g.DrawPath(pen, path);
            }
            using var chevron = Theme.Icon(9f);
            TextRenderer.DrawText(g, Theme.Glyph.ChevronDown, chevron, menu, Theme.TextSecondary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    internal static void DrawCheck(Graphics g, Rectangle r, CheckState state)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Theme.Rounded(r, Px(4));
        if (state == CheckState.Indeterminate)
        {
            using var fill = new SolidBrush(Theme.Accent);
            g.FillPath(fill, path);
            using var dash = new Pen(Color.White, 2f * Zoom);
            g.DrawLine(dash, r.X + Px(5), r.Y + r.Height / 2f, r.Right - Px(5), r.Y + r.Height / 2f);
        }
        else if (state == CheckState.Checked)
        {
            using var fill = new SolidBrush(Theme.Accent);
            g.FillPath(fill, path);
            using var font = Theme.Icon(9f);
            TextRenderer.DrawText(g, Theme.Glyph.Check, font, r, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
        else
        {
            using var white = new SolidBrush(Color.White);
            using var pen = new Pen(Color.FromArgb(148, 163, 163), 1.5f * Zoom);
            g.FillPath(white, path);
            g.DrawPath(pen, path);
        }
    }
}

/// <summary>The "Select all" row above the apps list, lined up with the rows' tick boxes.</summary>
internal sealed class SelectAllHeader : DrawnControl
{
    private readonly AppList _list;

    public SelectAllHeader(AppList list)
    {
        _list = list;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Height = Px(40);
        BackColor = Theme.CardBg;
        Cursor = Cursors.Hand;
        AccessibleName = "Select all";
        AccessibleRole = AccessibleRole.CheckButton;
        list.CheckedChanged += (_, _) => Invalidate();
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        if (_list.ShownCount == 0) return;
        _list.SetAllChecked(_list.AllState != CheckState.Checked);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        var box = new Rectangle(Px(16), (Height - AppList.CheckSize) / 2, AppList.CheckSize, AppList.CheckSize);
        AppList.DrawCheck(g, box, _list.ShownCount == 0 ? CheckState.Unchecked : _list.AllState);
        var text = _list.ShownCount == 0 ? "Select all" : $"Select all ({_list.ShownCount})";
        TextRenderer.DrawText(g, text, Theme.BodyBold, new Rectangle(Px(48), 0, Width - Px(56), Height), Theme.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        using var pen = new Pen(Theme.Border);
        g.DrawLine(pen, 0, Height - 1, Width, Height - 1);
    }
}
