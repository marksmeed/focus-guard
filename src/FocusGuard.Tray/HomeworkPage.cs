using System.Drawing.Drawing2D;
using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>
/// The Parent panel's Homework page: when homework mode runs by itself, everything that works while it is on, and a
/// list to add more from. The times are saved with a button, the lists straight away.
/// </summary>
internal sealed class HomeworkPage : UserControl
{
    private enum View { Times, Works, Add, List }

    /// <summary>Sends a change to the service with the PIN and shows the message. Returns false if it was refused.</summary>
    private readonly Func<IpcRequest, string, Task<bool>> _send;

    private readonly List<ParentForm.FilterPill> _pills = new();
    private readonly SearchBox _search = new() { Width = Px(260) };
    private readonly Card _timesCard = new() { Dock = DockStyle.Fill, Padding = PxPad(16, 12, 16, 12), Margin = Padding.Empty };
    private readonly Card _listCard = new() { Dock = DockStyle.Fill, Padding = new Padding(1), Margin = Padding.Empty };
    private readonly HomeworkList _list = new() { Dock = DockStyle.Fill };
    private readonly Label _note = new() { Dock = DockStyle.Bottom, Font = Theme.Body, ForeColor = Theme.TextSecondary, BackColor = Theme.CardBg, Padding = PxPad(16, 8, 16, 8) };

    private readonly ToggleSwitch _on = new() { Margin = PxPad(0, 3, 10, 0) };
    private readonly WeekGrid _grid = new() { Dock = DockStyle.Fill, PaintColour = Theme.Homework };
    private readonly Label _summary = new() { AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, Margin = PxPad(3, 0, 3, 4) };
    private readonly Label _hint = new() { AutoSize = true, Font = Theme.Body, ForeColor = Theme.TextSecondary };
    private readonly FlatButton _save = new("Save changes", FlatButton.Kind.Primary);

    private readonly HomeworkListPage _childList;
    private View _view = View.Times;
    private StatusInfo? _last;
    private bool _dirty;
    public bool HasUnsaved => _dirty;

    private readonly FlatButton _start = new("Start now…") { Anchor = AnchorStyles.Right | AnchorStyles.Top };

    /// <param name="start">Asks for how long, below the button, and starts homework mode.</param>
    /// <param name="end">Ends it.</param>
    /// <param name="list">The part about the child's homework list.</param>
    public HomeworkPage(Func<IpcRequest, string, Task<bool>> send, Action<Control> start, Func<Task> end, HomeworkListPage list)
    {
        _childList = list;
        _start.Click += async (_, _) => { if (_last?.Mode == "HomeworkMode") await end(); else start(_start); };
        _send = send;
        BackColor = Theme.WindowBg;
        Font = Theme.Body;

        var head = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, BackColor = Theme.WindowBg, Margin = Padding.Empty };
        head.Controls.Add(new Label { Text = "Homework", Font = Theme.PageTitle, ForeColor = Theme.Text, AutoSize = true, Margin = PxPad(0, 0, 0, 2) });
        head.Controls.Add(Theme.Label("Choose when homework mode runs, and what works while it's on. Your child can have a homework list too.", Theme.Body, Theme.TextSecondary));

        var pills = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Theme.WindowBg, Margin = Padding.Empty, Padding = PxPad(0, 6, 0, 0) };
        foreach (var (view, text) in new[] { (View.Times, "Times"), (View.Works, "What works"), (View.Add, "Add more"), (View.List, "Homework list") })
        {
            var pill = new ParentForm.FilterPill(text) { Selected = view == _view };
            pill.Click += (_, _) => Show(view);
            _pills.Add(pill);
            pills.Controls.Add(pill);
        }
        pills.SizeChanged += (_, _) => Tray.ParentForm.FilterPill.Fit(_pills, pills.Width);
        _search.Location = PxPoint(16, 10);
        _search.Box.TextChanged += (_, _) => Fill();
        var searchRow = new Panel { Dock = DockStyle.Top, Height = _search.Height + Px(20), BackColor = Theme.CardBg };
        searchRow.Controls.Add(_search);

        BuildTimes();
        _listCard.Controls.Add(_list);
        _listCard.Controls.Add(searchRow);
        _listCard.Controls.Add(_note);
        // As tall as its text at any width.
        _listCard.Layout += (_, _) =>
        {
            var height = _note.GetPreferredSize(new Size(_listCard.ClientSize.Width - 2, 0)).Height;
            if (_note.Height != height) _note.Height = height;
        };
        _list.Chosen += async (_, item) => await SetAsync(item);

        var body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.WindowBg, Margin = Padding.Empty };
        body.Controls.Add(_timesCard);
        body.Controls.Add(_listCard);
        body.Controls.Add(_childList);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, BackColor = Theme.WindowBg };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(46)));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var top = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, BackColor = Theme.WindowBg, Margin = Padding.Empty };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.Controls.Add(head, 0, 0);
        top.Controls.Add(_start, 1, 0);
        layout.Controls.Add(top, 0, 0);
        layout.Controls.Add(pills, 0, 1);
        layout.Controls.Add(body, 0, 2);
        Controls.Add(layout);

        ShowTimes(HomeworkTimes.Starter);
        Show(View.Times);
    }

    private void BuildTimes()
    {
        var onRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = Px(38), WrapContents = false, BackColor = Theme.CardBg };
        var onText = new Label { Text = "Start homework mode by itself at these times", AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, Margin = PxPad(0, 8, 0, 0) };
        _on.AccessibleName = onText.Text;
        _on.Toggled += (_, _) => { _on.Checked = !_on.Checked; Change(); };
        onRow.Controls.AddRange(new Control[] { _on, onText });

        var presets = new FlowLayoutPanel { Dock = DockStyle.Top, Height = Px(40), FlowDirection = FlowDirection.RightToLeft, WrapContents = false, BackColor = Theme.CardBg };
        var afterSchool = new FlatButton("After school");
        var clear = new FlatButton("Clear");
        afterSchool.Click += (_, _) => { foreach (var w in HomeworkTimes.Starter.Schedule) _grid.Fill(w.Days, w.Start, w.End); };
        clear.Click += (_, _) => _grid.ClearAll();
        new ToolTip().SetToolTip(afterSchool, "Adds Monday to Friday, 16:00 to 18:00");
        presets.Controls.AddRange(new Control[] { clear, afterSchool });

        var info = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = Px(64), FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.CardBg, Padding = PxPad(0, 6, 0, 0) };
        info.Controls.AddRange(new Control[] { _summary, _hint });
        info.Layout += (_, _) =>
        {
            var room = new Size(Math.Max(Px(200), info.ClientSize.Width - Px(8)), 0);
            _summary.MaximumSize = _hint.MaximumSize = room;
            var height = info.Padding.Vertical + new[] { _summary, _hint }.Sum(l => l.GetPreferredSize(room).Height + l.Margin.Vertical) + LogicalToDeviceUnits(6);
            if (info.Height == height) return;
            info.Height = height;
            // A page shown while its parent's layout is held (ParentForm.ShowPage) misses this change, so the grid above
            // would keep its old height and run under these lines. Lay the card out again once that is over.
            if (info.IsHandleCreated) info.BeginInvoke(() => info.Parent?.PerformLayout());
        };

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = Px(44), FlowDirection = FlowDirection.RightToLeft, BackColor = Theme.CardBg, Padding = PxPad(0, 6, 0, 0) };
        buttons.Controls.Add(_save);
        _save.Click += async (_, _) => await SaveAsync();

        var gridHolder = new Panel { Dock = DockStyle.Fill, BackColor = Theme.CardBg, Padding = PxPad(0, 10, 0, 0) };
        gridHolder.Controls.Add(_grid);
        _grid.Changed += (_, _) => Change();
        _timesCard.Controls.AddRange(new Control[] { gridHolder, info, buttons, presets, onRow });
    }

    private void Show(View view)
    {
        _view = view;
        for (var i = 0; i < _pills.Count; i++) _pills[i].Selected = i == (int)view;
        _timesCard.Visible = view == View.Times;
        _listCard.Visible = view is View.Works or View.Add;
        _childList.Visible = view == View.List;
        _list.Adding = view == View.Add;
        _search.Box.PlaceholderText = view == View.Add ? "Search, or type a website" : "Search";
        if (_search.Box.Text.Length > 0) _search.Box.Clear(); // Fills the list too.
        else Fill();
        _list.ToTop();
    }

    public void ShowStatus(StatusInfo status)
    {
        _last = status;
        _childList.ShowStatus(status);
        _start.SetText(status.Mode == "HomeworkMode" ? "End now" : "Start now…");
        _start.Enabled = status.Enabled;
        if (_dirty) ShowSummary();
        else ShowTimes(status.Homework ?? HomeworkTimes.Starter);
        Fill();
    }

    // ---------- Times ----------

    private void ShowTimes(HomeworkTimes times)
    {
        _on.Checked = times.On;
        _grid.SetWindows(times.Schedule);
        ShowSummary();
    }

    private void Change()
    {
        _dirty = true;
        ShowSummary();
    }

    private void ShowSummary()
    {
        var windows = _grid.GetWindows();
        var times = string.Join(" · ", windows.Select(Format.Times));
        _grid.Dimmed = !_on.Checked;
        _save.SetText(_dirty ? "Save changes" : "Saved");
        _save.Enabled = _dirty;
        _summary.Text = windows.Count == 0 ? "No homework times yet. Paint some on the chart."
            : _on.Checked ? $"Homework mode runs: {times}" : $"Off, so homework mode only runs when you start it. Times chosen: {times}";
        _hint.Text = _on.Checked && _last is { Enabled: false } ? "This starts once blocking is turned on, on the Now page."
            : "You can still start or end homework mode yourself on the Now page or your phone. Ending it early lasts until that homework time is over.";
    }

    private async Task SaveAsync()
    {
        var times = new HomeworkTimes { On = _on.Checked, Schedule = _grid.GetWindows() };
        if (!await _send(new IpcRequest { Command = IpcCommands.SetHomeworkTimes, HomeworkTimes = times },
                times.On ? "Homework times saved. Homework mode starts and ends by itself." : "Homework times saved. They are off, so homework mode only runs when you start it.") || IsDisposed) return;
        _dirty = false;
        ShowTimes(_last?.Homework ?? times);
    }

    // ---------- What works ----------

    private void Fill()
    {
        if (_last is not { } status) return;
        var all = HomeworkItem.From(status);
        _pills[(int)View.Works].Text = $"What works ({all.Count(i => i.Works)})";
        if (_view is View.Times or View.List) return;

        var term = _search.Box.Text.Trim();
        var shown = all.Where(i => (i.Kind == HomeworkKind.Group ? _view == View.Works : i.Works == (_view == View.Works)) && (term.Length == 0 || i.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase)
            || (i.Kind == HomeworkKind.Site && i.Id.Contains(term, StringComparison.OrdinalIgnoreCase)))).ToList();
        // A website that isn't listed yet can be added by typing it.
        if (_view == View.Add && term.Contains('.') && SiteNames.ToAdd(term) is { } site && !all.Any(i => i.Kind == HomeworkKind.Site && i.Id == site))
            shown.Insert(0, new HomeworkItem(HomeworkKind.Site, site, site, false, "Not on your list yet"));
        _list.EmptyText = term.Length > 0 ? _view == View.Add ? "Nothing matches. To add a website, type its address, such as example.com." : "Nothing matches."
            : _view == View.Add ? "Every app and website on your lists already works in homework mode." : "Nothing works in homework mode yet. Choose Add more.";
        _list.SetItems(shown);

        var open = new List<string>();
        if (status.DefaultGroup == Group.Always) open.Add("apps");
        if (status.WebsitesOn && status.SiteDefaultGroup == Group.Always) open.Add("websites");
        _note.Text = _view == View.Add ? "Adding something here lets it work in homework mode. When it works at other times stays the same."
            : (open.Count > 0 ? $"New {string.Join(" and ", open)} that aren't on any list work too, because you allow those. Everything else closes."
                : "Everything else closes while homework mode is on.")
              + (status.Learning is null ? "" : " While FocusCollie is learning, programs it knows this PC needs stay open too.")
              + (status.WebsitesOn ? "" : " Website rules are off, so every website opens.");
        _listCard.PerformLayout();
    }

    private async Task SetAsync(HomeworkItem item)
    {
        var allow = !item.Works;
        var what = item.Kind == HomeworkKind.Group ? $"Everything in {item.Name}" : item.Name;
        if (await _send(item.Set(allow), allow ? $"{what} works in homework mode." : $"{what} closes in homework mode.") && allow && !IsDisposed && _search.Box.Text.Length > 0)
            _search.Box.Clear();
    }
}

/// <summary>Rows with a name, what kind of thing it is, and a button to add it to homework mode or take it out. Groups have a tick instead, and stay on the list without it.</summary>
internal sealed class HomeworkList : DrawnControl
{
    private readonly VScrollBar _scroll = new() { Dock = DockStyle.Right };
    private List<HomeworkItem> _items = new();
    private int _hover = -1;
    private int _current = -1;

    public HomeworkList()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Theme.CardBg;
        TabStop = true;
        Controls.Add(_scroll);
        _scroll.ValueChanged += (_, _) => Invalidate();
    }

    /// <summary>The rows are things to add, not things to take out.</summary>
    public bool Adding { get; set; }
    public string EmptyText { get; set; } = "";

    /// <summary>The button on this row was pressed.</summary>
    public event EventHandler<HomeworkItem>? Chosen;

    public void SetItems(IEnumerable<HomeworkItem> items)
    {
        // Groups first, then apps, then websites, each A to Z, so rows stay where they are as the panel refreshes.
        _items = items.OrderBy(i => Place(i.Kind)).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(i => i.Id, StringComparer.OrdinalIgnoreCase).ToList();
        _current = Math.Min(_current, _items.Count - 1);
        UpdateScroll();
        Invalidate();
    }

    public void ToTop()
    {
        _current = -1;
        _scroll.Value = 0;
    }

    private static int Place(HomeworkKind kind) => kind switch { HomeworkKind.Group => 0, HomeworkKind.App or HomeworkKind.Rule => 1, HomeworkKind.SiteList => 2, _ => 3 };

    private static (string Glyph, string Text) KindOf(HomeworkItem i) => i.Kind switch
    {
        HomeworkKind.Group => (Theme.Glyph.Calendar, "Group"),
        HomeworkKind.SiteList => (Theme.Glyph.Globe, "Ready-made website group"),
        HomeworkKind.Site => (Theme.Glyph.Globe, "Website"),
        _ => (Theme.Glyph.Apps, "App"),
    };

    private int RowHeight => LogicalToDeviceUnits(48);

    private void UpdateScroll()
    {
        var total = _items.Count * RowHeight;
        var visible = Math.Max(1, Height);
        _scroll.Visible = total > visible;
        _scroll.Maximum = Math.Max(0, total - 1);
        _scroll.SmallChange = RowHeight;
        _scroll.LargeChange = visible;
        _scroll.Value = Math.Clamp(_scroll.Value, 0, Math.Max(0, total - visible));
    }

    private void ScrollTo(int value) => _scroll.Value = Math.Clamp(value, 0, Math.Max(0, _items.Count * RowHeight - Height));

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateScroll();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        ScrollTo(_scroll.Value - Math.Sign(e.Delta) * RowHeight * 3);
    }

    private int RowAt(int y) => (y + _scroll.Value) / RowHeight is var i && i < _items.Count ? i : -1;
    private Rectangle RowBounds(int i) => new(0, i * RowHeight - _scroll.Value, Width - (_scroll.Visible ? _scroll.Width : 0), RowHeight);

    private Rectangle ButtonBounds(Rectangle row)
    {
        var (w, h) = (LogicalToDeviceUnits(88), LogicalToDeviceUnits(30));
        return new Rectangle(row.Right - w - LogicalToDeviceUnits(16), row.Y + (row.Height - h) / 2, w, h);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var i = RowAt(e.Y);
        if (i != _hover) { _hover = i; Invalidate(); }
        Cursor = i >= 0 && ButtonBounds(RowBounds(i)).Contains(e.Location) ? Cursors.Hand : Cursors.Default;
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = -1;
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        Focus();
        var i = RowAt(e.Y);
        if (i < 0 || e.Button != MouseButtons.Left) return;
        _current = i;
        Invalidate();
        if (ButtonBounds(RowBounds(i)).Contains(e.Location)) Chosen?.Invoke(this, _items[i]);
    }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Up or Keys.Down || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_items.Count == 0) return;
        if (e.KeyCode is Keys.Up or Keys.Down)
        {
            _current = Math.Clamp(_current + (e.KeyCode == Keys.Down ? 1 : -1), 0, _items.Count - 1);
            var top = _current * RowHeight;
            if (top < _scroll.Value) ScrollTo(top);
            else if (top + RowHeight > _scroll.Value + Height) ScrollTo(top + RowHeight - Height);
            Invalidate();
        }
        else if (e.KeyCode is Keys.Space or Keys.Enter && _current >= 0) Chosen?.Invoke(this, _items[_current]);
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (_items.Count == 0)
        {
            TextRenderer.DrawText(g, EmptyText, Theme.Body, new Rectangle(0, 0, Width, LogicalToDeviceUnits(96)), Theme.TextSecondary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            return;
        }
        int U(int n) => LogicalToDeviceUnits(n);
        using var line = new Pen(Theme.Border);
        using var icon = Theme.Icon(13f);
        for (var i = _scroll.Value / RowHeight; i < _items.Count && RowBounds(i).Top < Height; i++)
        {
            var (item, row) = (_items[i], RowBounds(i));
            if (i == _hover || (Focused && i == _current))
                using (var back = new SolidBrush(Theme.WindowBg)) g.FillRectangle(back, row);
            if (i < _items.Count - 1) g.DrawLine(line, row.X + U(16), row.Bottom - 1, row.Right - U(16), row.Bottom - 1);

            var (glyph, kind) = KindOf(item);
            TextRenderer.DrawText(g, glyph, icon, new Rectangle(row.X + U(16), row.Y, U(28), row.Height), Theme.Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            var button = ButtonBounds(row);
            var x = row.X + U(56);
            var flags = TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            TextRenderer.DrawText(g, item.Name, Theme.BodyBold, new Rectangle(x, row.Y + U(4), button.X - x - U(8), U(22)), Theme.Text, flags | TextFormatFlags.Bottom);
            TextRenderer.DrawText(g, $"{kind} · {item.Usual}", Theme.Hint, new Rectangle(x, row.Y + U(26), button.X - x - U(8), U(18)), Theme.TextSecondary, flags | TextFormatFlags.Top);

            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (item.Kind == HomeworkKind.Group)
            {
                var side = U(22);
                using var box = Theme.Rounded(new Rectangle(button.X + (button.Width - side) / 2, button.Y + (button.Height - side) / 2, side, side), U(4));
                using var inside = new SolidBrush(item.Works ? Theme.Accent : Color.White);
                using var boxEdge = new Pen(item.Works ? Theme.Accent : Theme.TextSecondary);
                g.FillPath(inside, box);
                g.DrawPath(boxEdge, box);
                g.SmoothingMode = SmoothingMode.None;
                if (item.Works) TextRenderer.DrawText(g, Theme.Glyph.Check, icon, button, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                continue;
            }
            using var shape = Theme.Rounded(button, U(6));
            using var fill = new SolidBrush(Adding ? Theme.Accent : Color.White);
            using var edge = new Pen(Adding ? Theme.Accent : Focused && i == _current ? Theme.TextSecondary : Theme.Border);
            g.FillPath(fill, shape);
            g.DrawPath(edge, shape);
            g.SmoothingMode = SmoothingMode.None;
            TextRenderer.DrawText(g, Adding ? "Add" : "Remove", Theme.Body, button, Adding ? Color.White : Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }
}
