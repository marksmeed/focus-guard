using System.Drawing.Drawing2D;
using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>
/// The Activity page's list: one row per event (closed app, request, approval), grouped under day headings, newest first.
/// Owner-drawn like the apps list so it scrolls smoothly with hundreds of rows.
/// </summary>
internal enum ActivityFilter { All, ToCheck, Closed, SitesClosed, Requests, Settings, Changed, SignIns }

internal sealed class ActivityList : UserControl
{
    private List<ActivityEntry> _entries = new();
    private ActivityFilter _filter;

    /// <summary>Which kinds of entry to show.</summary>
    public ActivityFilter Filter
    {
        get => _filter;
        set { if (_filter == value) return; _filter = value; _scroll.Value = 0; Rebuild(); }
    }

    public static bool Matches(ActivityFilter filter, ActivityEntry entry) => filter switch
    {
        ActivityFilter.ToCheck => entry.Kind is ActivityType.Alert or ActivityType.Protected,
        ActivityFilter.Closed => entry.Kind is (ActivityType.Blocked or ActivityType.LimitReached) && !entry.IsClosedSite,
        ActivityFilter.SitesClosed => entry.IsClosedSite || entry.Kind is ActivityType.LimitReached, // A group's limit covers both.
        ActivityFilter.Requests => entry.Kind is ActivityType.Asked or ActivityType.Allowed or ActivityType.Declined,
        ActivityFilter.Settings => entry.Kind is ActivityType.Setting or ActivityType.Phone,
        ActivityFilter.Changed => OwnChanges.IsOne(entry),
        ActivityFilter.SignIns => SignInTracker.IsOne(entry.Kind),
        _ => true,
    };

    /// <summary>The parent pressed Undo on this entry.</summary>
    public event EventHandler<ActivityEntry>? UndoClicked;

    /// <summary>The parent pressed an entry that has a setting behind it. The point is where, for a menu.</summary>
    public event EventHandler<(ActivityEntry Entry, Point At)>? EntryClicked;

    /// <summary>Says whether an entry has a setting to open. Those get an arrow, and can be pressed.</summary>
    public Func<ActivityEntry, bool> CanOpen { get; set; } = _ => false;

    private static readonly int UndoWidth = Px(64);
    /// <summary>Kept free on every row, so the times stay in line.</summary>
    private static readonly int ArrowWidth = Px(20);
    private static readonly int RowHeight = Px(52);
    private static readonly int DayHeight = Px(34);

    private readonly VScrollBar _scroll = new() { Dock = DockStyle.Right, SmallChange = RowHeight };
    private List<(DateTime? Day, ActivityEntry? Entry, int Count)> _rows = new();
    private string _key = "";

    public ActivityList()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.CardBg;
        Font = Theme.Body;
        Controls.Add(_scroll);
        _scroll.ValueChanged += (_, _) => Invalidate();
    }

    /// <summary>What to say while there is nothing to show.</summary>
    private string _emptyTitle = "Nothing here yet", _emptyText = NoActivity;
    public const string NoActivity = "When an app is closed, or your child asks for more time, it shows here. FocusCollie keeps 30 days.";

    public void SetEntries(List<ActivityEntry> entries, string emptyTitle = "Nothing here yet", string emptyText = NoActivity)
    {
        if (emptyText != _emptyText)
        {
            // The page has been switched between what happened and the websites visited.
            (_emptyTitle, _emptyText, _key) = (emptyTitle, emptyText, "?");
            _scroll.Value = 0;
        }
        var key = entries.Count == 0 ? "" : $"{entries.Count}:{entries[0].At:O}:{entries[0].Detail}:{string.Join(",", entries.Where(e => e.CanUndo).Select(e => e.RuleId))}";
        if (key == _key) return; // Unchanged: keep the scroll position.
        _key = key;
        _entries = entries;
        Rebuild();
    }

    /// <summary>
    /// Builds the rows for the chosen filter. The same thing happening again and again in a row (the same app closed, the
    /// same warning) is one row with a count, showing the latest time.
    /// </summary>
    private void Rebuild()
    {
        var rows = new List<(DateTime?, ActivityEntry?, int)>();
        DateTime? day = null;
        foreach (var e in _entries.Where(e => Matches(_filter, e)).OrderByDescending(e => e.At))
        {
            var d = e.At.LocalDateTime.Date;
            if (day != d) { rows.Add((d, null, 0)); day = d; }
            // Each visit keeps its own time.
            else if (e.Kind is not (ActivityType.Visited or ActivityType.Searched) && rows[^1] is (null, { } last, var count) && last.Kind == e.Kind && last.ItemName == e.ItemName && last.Detail == e.Detail)
            {
                rows[^1] = (null, last, count + 1);
                continue;
            }
            rows.Add((null, e, 1));
        }
        _rows = rows;
        UpdateScroll();
        Invalidate();
    }

    private int RowH(int i) => _rows[i].Day is not null ? DayHeight : RowHeight;
    private int TotalHeight => _rows.Sum(r => r.Day is not null ? DayHeight : RowHeight);
    private int ContentWidth => Width - (_scroll.Visible ? _scroll.Width : 0);

    private void UpdateScroll()
    {
        var total = TotalHeight;
        var visible = Math.Max(1, ClientSize.Height);
        _scroll.Visible = total > visible;
        _scroll.Maximum = Math.Max(0, total - 1);
        _scroll.LargeChange = visible;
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
        _scroll.Value = Math.Clamp(_scroll.Value - e.Delta / 120 * RowHeight, 0, max);
    }

    /// <summary>The entry at this height, and where its row starts.</summary>
    private (ActivityEntry Entry, int Top)? EntryAt(int mouseY)
    {
        var y = -_scroll.Value;
        for (var i = 0; i < _rows.Count; y += RowH(i), i++)
            if (mouseY >= y && mouseY < y + RowH(i)) return _rows[i].Entry is { } entry ? (entry, y) : null;
        return null;
    }

    /// <summary>"Undo", or for a website that FocusGuard put in a group, what the parent says about it.</summary>
    private static string UndoText(ActivityEntry entry) => entry.NotThis ?? "Undo";

    private static int UndoWidthOf(ActivityEntry entry) => Math.Max(UndoWidth, TextRenderer.MeasureText(UndoText(entry), Theme.Body).Width + Px(entry.NotThis is null ? 12 : 20));

    private Rectangle UndoArea(ActivityEntry entry, int top) => new(ContentWidth - Px(76) - ArrowWidth - UndoWidthOf(entry), top + (RowHeight - Px(28)) / 2, UndoWidthOf(entry), Px(28));

    private ActivityEntry? UndoAt(Point at) => EntryAt(at.Y) is { Entry.CanUndo: true } row && UndoArea(row.Entry, row.Top).Contains(at) ? row.Entry : null;

    private readonly ToolTip _tip = new();
    private string _tipText = "";

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tip.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var over = EntryAt(e.Y) is { } row && e.X < ContentWidth && CanOpen(row.Entry) ? row.Entry : null;
        if (!ReferenceEquals(over, _over)) { _over = over; Invalidate(); }
        Cursor = over is null && UndoAt(e.Location) is null ? Cursors.Default : Cursors.Hand;
        // What was too long for its line can be read by pointing at it.
        var text = EntryAt(e.Y) is { Entry: { Detail: { Length: > 0 } detail } entry } &&
            TextRenderer.MeasureText(detail, Theme.Hint).Width > TextWidth(entry) ? detail : "";
        if (text == _tipText) return;
        _tipText = text;
        _tip.SetToolTip(this, text);
    }

    /// <summary>The entry the mouse is over, when it can be pressed.</summary>
    private ActivityEntry? _over;

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_over is null) return;
        _over = null;
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        if (UndoAt(e.Location) is { } undo) UndoClicked?.Invoke(this, undo);
        else if (e.X < ContentWidth && EntryAt(e.Y) is { } row && CanOpen(row.Entry)) EntryClicked?.Invoke(this, (row.Entry, e.Location));
    }

    /// <summary>The room for an entry's words, between its picture and its time.</summary>
    private int TextWidth(ActivityEntry entry) => ContentWidth - Px(60 + 60 + 16) - ArrowWidth - (entry.CanUndo ? UndoWidthOf(entry) + Px(8) : 0);

    private static string DayText(DateTime d) =>
        d == DateTime.Today ? "Today" : d == DateTime.Today.AddDays(-1) ? "Yesterday" : d.ToString("dddd d MMMM");

    private static (string Glyph, Color Fore, Color Back, string Verb) Look(ActivityType t) => t switch
    {
        ActivityType.Blocked => (Theme.Glyph.Blocked, Theme.Stop, Theme.StopBg, "Closed"),
        ActivityType.Asked => (Theme.Glyph.Hourglass, Theme.Warn, Theme.WarnBg, "Asked for more time"),
        ActivityType.Allowed => (Theme.Glyph.Unlock, Theme.Ok, Theme.OkBg, "Allowed"),
        ActivityType.Protected => (Theme.Glyph.Shield, Theme.Stop, Theme.StopBg, "Settings protected"),
        ActivityType.Alert => (Theme.Glyph.Shield, Theme.Stop, Theme.StopBg, "Check this"),
        ActivityType.Sorted => (Theme.Glyph.Calendar, Theme.Accent, Theme.AccentLight, "Sorted"),
        ActivityType.Changed => (Theme.Glyph.Settings, Theme.Accent, Theme.AccentLight, ""),
        ActivityType.Phone => (Theme.Glyph.Phone, Theme.Accent, Theme.AccentLight, "Phone"),
        ActivityType.Setting => (Theme.Glyph.Settings, Theme.Neutral, Theme.NeutralBg, "Setting"),
        ActivityType.Visited => (Theme.Glyph.Globe, Theme.Accent, Theme.AccentLight, ""),
        ActivityType.Searched => (Theme.Glyph.Search, Theme.Neutral, Theme.NeutralBg, ""),
        ActivityType.LimitReached => (Theme.Glyph.Clock, Theme.Warn, Theme.WarnBg, "Daily limit reached"),
        ActivityType.Locked => (Theme.Glyph.Lock, Theme.Warn, Theme.WarnBg, "Locked"),
        ActivityType.SignedIn => (Theme.Glyph.Person, Theme.Accent, Theme.AccentLight, "Signed in"),
        ActivityType.SignedOut => (Theme.Glyph.Person, Theme.Neutral, Theme.NeutralBg, "Signed out"),
        ActivityType.ScreenLocked => (Theme.Glyph.Lock, Theme.Neutral, Theme.NeutralBg, "Screen locked"),
        ActivityType.ScreenUnlocked => (Theme.Glyph.Unlock, Theme.Accent, Theme.AccentLight, "Screen unlocked"),
        _ => (Theme.Glyph.Blocked, Theme.Neutral, Theme.NeutralBg, "Declined"),
    };

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (_rows.Count == 0)
        {
            if (_filter == ActivityFilter.All || _entries.Count == 0)
                EmptyState.Draw(g, new Rectangle(0, 0, ContentWidth, Math.Max(Height, Px(240))), Theme.Glyph.Clock, _emptyTitle, _emptyText);
            else
                EmptyState.Draw(g, new Rectangle(0, 0, ContentWidth, Math.Max(Height, Px(240))), Theme.Glyph.Check, "Nothing of this kind",
                    "Nothing in the last 30 days. Choose All to see everything.");
            return;
        }

        using var line = new Pen(Theme.Border);
        using var iconFont = Theme.Icon(12f);
        using var arrowFont = Theme.Icon(8f);
        var y = -_scroll.Value;
        for (var i = 0; i < _rows.Count && y < ClientSize.Height; i++)
        {
            var h = RowH(i);
            if (y + h <= 0) { y += h; continue; }
            var (day, entry, times) = _rows[i];
            if (day is { } d)
            {
                using (var bg = new SolidBrush(Theme.WindowBg)) g.FillRectangle(bg, 0, y, ContentWidth, h);
                TextRenderer.DrawText(g, DayText(d), Theme.BodyBold, new Rectangle(Px(16), y, ContentWidth - Px(32), h), Theme.TextSecondary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            }
            else if (entry is not null)
            {
                var look = Look(entry.Kind);
                if (ReferenceEquals(entry, _over))
                    using (var bg = new SolidBrush(Theme.WindowBg)) g.FillRectangle(bg, 0, y, ContentWidth, h - 1);
                var circle = new Rectangle(Px(16), y + (h - Px(32)) / 2, Px(32), Px(32));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var bg = new SolidBrush(look.Back)) g.FillEllipse(bg, circle);
                TextRenderer.DrawText(g, look.Glyph, iconFont, circle, look.Fore, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

                var time = entry.At.LocalDateTime.ToString("HH:mm");
                var timeW = Px(60);
                var textX = Px(60);
                var textW = TextWidth(entry);
                var theirs = entry.Kind is ActivityType.Visited or ActivityType.Searched; // What a page is called or was looked for.
                var what = theirs ? Words.Theirs(entry.ItemName) : look.Verb.Length == 0 ? entry.ItemName : $"{look.Verb}: {entry.ItemName}";
                TextRenderer.DrawText(g, times > 1 ? $"{what} ({times} times)" : what, Theme.BodyBold, new Rectangle(textX, y + Px(6), textW, Px(22)), Theme.Text,
                    TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                if (!string.IsNullOrEmpty(entry.Detail))
                    TextRenderer.DrawText(g, entry.Detail, Theme.Hint, new Rectangle(textX, y + Px(28), textW, Px(18)), Theme.TextSecondary,
                        TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, time, Theme.Body, new Rectangle(ContentWidth - timeW - Px(16) - ArrowWidth, y, timeW, h), Theme.TextSecondary,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                if (CanOpen(entry))
                    TextRenderer.DrawText(g, Theme.Glyph.ChevronRight, arrowFont, new Rectangle(ContentWidth - Px(16) - ArrowWidth, y, ArrowWidth, h), Theme.TextSecondary,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                if (entry.CanUndo)
                {
                    var undo = UndoArea(entry, y);
                    using (var border = new Pen(Theme.Border)) g.DrawRectangle(border, undo);
                    TextRenderer.DrawText(g, UndoText(entry), Theme.Body, undo, Theme.Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
                var next = i + 1 < _rows.Count ? _rows[i + 1] : default;
                if (next.Entry is not null) g.DrawLine(line, textX, y + h - 1, ContentWidth - Px(16), y + h - 1);
            }
            y += h;
        }
    }
}
