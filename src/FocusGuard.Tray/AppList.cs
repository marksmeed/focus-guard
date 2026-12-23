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

/// <summary>
/// The apps list (design spec v1): 48px rows with a tick box, the app's own icon, its name with the .exe underneath,
/// a coloured status pill and a menu to move it to another group. Updates in place, keeping ticks and scroll position.
/// </summary>
internal sealed class AppList : UserControl
{
    private const int RowHeight = 48;
    private const int CheckSize = 18;
    private const int PillWidth = 170;
    private const int MenuWidth = 40;

    private readonly VScrollBar _scroll = new() { Dock = DockStyle.Right, SmallChange = RowHeight, LargeChange = RowHeight * 5 };
    private readonly ToolTip _tip = new() { InitialDelay = 600, ReshowDelay = 200 };
    private readonly ContextMenuStrip _menu = new() { Font = Theme.Body, ShowImageMargin = true };
    private readonly HashSet<string> _checked = new(StringComparer.OrdinalIgnoreCase);
    private List<SeenApp> _apps = new();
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

        SetGroups(new List<AppGroup>());
    }

    /// <summary>The list holds websites, not apps: the wording changes and a site can be taken off the list.</summary>
    public bool Websites { get; init; }

    /// <summary>For websites: the parent chose to take one off the list.</summary>
    public event EventHandler<SeenApp>? RemoveChosen;

    /// <summary>Rebuilds the per-app menu: Always allowed, one entry per app group (its times), then Blocked.</summary>
    public void SetGroups(List<AppGroup> groups)
    {
        var key = string.Join("|", groups.Select(g => g.Id + ":" + g.Label));
        if (_menu.Tag as string == key && _menu.Items.Count > 0) return;
        _menu.Tag = key;
        _menu.Items.Clear();
        AddMenuItem("Always allowed", Group.Always, Theme.Ok, null);
        if (groups.Count == 0) AddMenuItem("At set times", Group.Scheduled, Theme.Warn, null);
        foreach (var g in groups) AddMenuItem(g.Label, Group.Scheduled, g.AlwaysAllowed ? Theme.Ok : Theme.Warn, g.Id);
        AddMenuItem("Blocked", Group.Blocked, Theme.Stop, null);
        if (!Websites) return;
        var remove = new ToolStripMenuItem("Remove from the list");
        remove.Click += (_, _) => { if (_menuApp is { } app) RemoveChosen?.Invoke(this, app); };
        _menu.Items.Add(remove);
    }

    public event EventHandler? CheckedChanged;
    public event EventHandler<GroupChosenEventArgs>? GroupChosen;

    public IReadOnlyList<SeenApp> CheckedApps => _apps.Where(a => _checked.Contains(a.Path)).ToList();

    /// <summary>Shows these apps, A to Z. Ticks on apps still in the list are kept, so the list can refresh while the parent works.</summary>
    /// <summary>Put apps that aren't sorted yet at the top (the All view), then the rest A to Z.</summary>
    public bool NewFirst { get; set; }
    /// <summary>Said when a search or filter leaves no rows.</summary>
    public string? EmptyText { get; set; }

    public void SetApps(List<SeenApp> apps)
    {
        // A fixed A to Z order, so rows don't move about as apps are opened and the list refreshes.
        _apps = apps.OrderBy(a => SiteListGroups.FromId(a.Path) is not null ? 0 : NewFirst && a.IsUnsorted ? 1 : 2).ThenBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase).ThenBy(a => a.Path, StringComparer.OrdinalIgnoreCase).ToList();
        _checked.IntersectWith(apps.Select(a => a.Path));
        UpdateScroll();
        Invalidate();
        CheckedChanged?.Invoke(this, EventArgs.Empty); // "Select all" shows how many rows there are, so it always needs to know.
    }

    /// <summary>Ticked, unticked or partly ticked, counting only the apps the list is showing.</summary>
    public CheckState AllState
    {
        get
        {
            var n = _apps.Count(a => _checked.Contains(a.Path));
            return n == 0 ? CheckState.Unchecked : n == _apps.Count ? CheckState.Checked : CheckState.Indeterminate;
        }
    }

    public int ShownCount => _apps.Count;

    /// <summary>Ticks (or unticks) every app the list is showing, so the current filter and search decide what "all" means.</summary>
    public void SetAllChecked(bool on)
    {
        foreach (var a in _apps) { if (on) _checked.Add(a.Path); else _checked.Remove(a.Path); }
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
        var bmp = new Bitmap(16, 16);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var b = new SolidBrush(colour);
        g.FillEllipse(b, 3, 3, 10, 10);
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
    private static Rectangle CheckBounds(Rectangle row) => new(row.X + 16, row.Y + (RowHeight - CheckSize) / 2, CheckSize, CheckSize);
    private Rectangle MenuBounds(Rectangle row) => new(row.Right - MenuWidth - 8, row.Y + 8, MenuWidth, RowHeight - 16);
    private Rectangle PillBounds(Rectangle row) => new(row.Right - MenuWidth - 16 - PillWidth, row.Y, PillWidth, RowHeight);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var row = RowAt(e.Y);
        if (row != _hover)
        {
            _hover = row;
            Invalidate();
        }
        Cursor = row >= 0 && (CheckBounds(RowBounds(row)).Contains(e.Location) || MenuBounds(RowBounds(row)).Contains(e.Location))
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
        if (e.Button == MouseButtons.Right || MenuBounds(row).Contains(e.Location) || PillBounds(row).Contains(e.Location))
        {
            _menuApp = app;
            if (Websites) _menu.Items[^1].Enabled = WebsitesPage.CanRemove(app);
            foreach (ToolStripMenuItem mi in _menu.Items)
                mi.Font = mi.Tag is ValueTuple<Group, string?> t && t.Item1 == app.Group && !app.IsUnsorted && (t.Item1 != Group.Scheduled || t.Item2 == app.GroupId)
                    ? Theme.BodyBold : Theme.Body;
            var at = e.Button == MouseButtons.Right ? e.Location : new Point(MenuBounds(row).Right - _menu.Width, row.Bottom - 4);
            _menu.Show(this, at);
            return;
        }
        if (!_checked.Add(app.Path)) _checked.Remove(app.Path);
        Invalidate(row);
        CheckedChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The small line under the name. An app that won't start with the PC says only that, so the line stays short enough
    /// to read; the tip has the rest.
    /// </summary>
    private static string SubFor(SeenApp app)
    {
        if (app.StartupStopped) return $"{app.ExeName} · won't start with the PC";
        var sub = app.Starts > 0 || !app.Installed ? app.ExeName : $"{app.ExeName} · not opened yet";
        if (app.AutoSorted) sub += $" · put in {app.GroupName ?? "its group"} automatically";
        // What a parent chose on the Homework page, where it isn't what the coloured label says.
        if (app is { Group: Group.Blocked, InHomework: true }) sub += " · works in homework mode";
        if (app is { Group: Group.Always, InHomework: false, RuleId: not null }) sub += " · closed in homework mode";
        if (app.Name is { Stage: NameStage.Waiting }) sub += " · name sent, waiting for an answer";
        else if (app.Name is { Stage: NameStage.Due, Due: { } due } && due > DateTimeOffset.Now) sub += $" · name to be sent after {Format.When(due)}";
        else if (app.Name is { Stage: NameStage.Due }) sub += " · name waiting to be sent";
        else if (app.Unchecked) sub += " · left open until you sort it";
        return sub;
    }

    private string TipFor(SeenApp app)
    {
        var lines = new List<string> { Websites ? app.ExeName : app.Path };
        if (!Websites && app.RuleName is { } rule) lines.Add($"Rule: {rule}");
        if (app.Unchecked) lines.Add("It was running when FocusGuard checked, so it stays open until it’s sorted.");
        if (app.Name is { CanWait: true } name) lines.Add($"{Format.Of(name, signed: true)} You don’t have to choose now.");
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
            lines.Add("Won't start with the PC. You can change this in Settings.");
        }
        if (SiteListGroups.FromId(app.Path) is not null)
            return "Checked on this PC against a list that is updated every day.\nA website you add yourself always goes by your own choice.";
        return string.Join(Environment.NewLine, lines);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (_apps.Count == 0)
        {
            TextRenderer.DrawText(g, EmptyText ?? (Websites ? "No websites match." : "No apps match."), Theme.Body, new Rectangle(0, 0, ContentWidth, 80), Theme.TextSecondary,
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
            if (i < _apps.Count - 1) g.DrawLine(linePen, row.X + 16, row.Bottom - 1, row.Right - 16, row.Bottom - 1);

            DrawCheck(g, CheckBounds(row), isChecked ? CheckState.Checked : CheckState.Unchecked);

            var icon = AppIcons.For(app.Path, app.DisplayName, 32);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(icon, row.X + 48, row.Y + 8, 32, 32);

            var textX = row.X + 92;
            var textW = PillBounds(row).X - textX - 8;
            var isGame = app.GroupId == "games";
            if (SiteListGroups.FromId(app.Path) is not null) isGame = false;
            var tagW = isGame ? 48 : 0;
            var nameW = Math.Min(textW - tagW, TextRenderer.MeasureText(g, app.DisplayName, Theme.BodyBold, Size.Empty, TextFormatFlags.NoPrefix).Width + 2);
            TextRenderer.DrawText(g, app.DisplayName, Theme.BodyBold, new Rectangle(textX, row.Y + 5, Math.Max(20, nameW), 22), Theme.Text,
                TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (isGame)
                Theme.DrawPill(g, new Rectangle(textX + nameW + 6, row.Y + 9, 42, 18), Theme.TextSecondary, Theme.NeutralBg, "Game", Theme.Hint);
            TextRenderer.DrawText(g, SubFor(app), Theme.Hint, new Rectangle(textX, row.Y + 27, textW, 16), Theme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            var (fore, back, text) = Theme.Pill(app);
            Theme.DrawPill(g, Rectangle.Inflate(PillBounds(row), 0, -10), fore, back, text, Theme.Hint);

            var menu = MenuBounds(row);
            if (i == _hover)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using var path = Theme.Rounded(menu, 6);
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
        using var path = Theme.Rounded(r, 4);
        if (state == CheckState.Indeterminate)
        {
            using var fill = new SolidBrush(Theme.Accent);
            g.FillPath(fill, path);
            using var dash = new Pen(Color.White, 2f);
            g.DrawLine(dash, r.X + 5, r.Y + r.Height / 2f, r.Right - 5, r.Y + r.Height / 2f);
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
            using var pen = new Pen(Color.FromArgb(148, 163, 163), 1.5f);
            g.FillPath(white, path);
            g.DrawPath(pen, path);
        }
    }
}

/// <summary>The "Select all" row above the apps list, lined up with the rows' tick boxes.</summary>
internal sealed class SelectAllHeader : Control
{
    private readonly AppList _list;

    public SelectAllHeader(AppList list)
    {
        _list = list;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Height = 40;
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
        var box = new Rectangle(16, (Height - 18) / 2, 18, 18);
        AppList.DrawCheck(g, box, _list.ShownCount == 0 ? CheckState.Unchecked : _list.AllState);
        var text = _list.ShownCount == 0 ? "Select all" : $"Select all ({_list.ShownCount})";
        TextRenderer.DrawText(g, text, Theme.BodyBold, new Rectangle(48, 0, Width - 56, Height), Theme.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        using var pen = new Pen(Theme.Border);
        g.DrawLine(pen, 0, Height - 1, Width, Height - 1);
    }
}
