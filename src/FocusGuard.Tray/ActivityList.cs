using System.Drawing.Drawing2D;
using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>
/// The Activity page's list: one row per event (closed app, request, approval), grouped under day headings, newest first.
/// Owner-drawn like the apps list so it scrolls smoothly with hundreds of rows.
/// </summary>
internal sealed class ActivityList : UserControl
{
    private const int RowHeight = 52;
    private const int DayHeight = 34;

    private readonly VScrollBar _scroll = new() { Dock = DockStyle.Right, SmallChange = RowHeight };
    private List<(DateTime? Day, ActivityEntry? Entry)> _rows = new();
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
    public const string NoActivity = "When an app is closed, or your child asks for more time, it shows here. FocusGuard keeps 30 days.";

    public void SetEntries(List<ActivityEntry> entries, string emptyTitle = "Nothing here yet", string emptyText = NoActivity)
    {
        if (emptyText != _emptyText)
        {
            // The page has been switched between what happened and the websites visited.
            (_emptyTitle, _emptyText, _key) = (emptyTitle, emptyText, "?");
            _scroll.Value = 0;
        }
        var key = entries.Count == 0 ? "" : $"{entries.Count}:{entries[0].At:O}:{entries[0].Detail}";
        if (key == _key) return; // Unchanged: keep the scroll position.
        _key = key;
        var rows = new List<(DateTime?, ActivityEntry?)>();
        DateTime? day = null;
        foreach (var e in entries.OrderByDescending(e => e.At))
        {
            var d = e.At.LocalDateTime.Date;
            if (day != d) { rows.Add((d, null)); day = d; }
            rows.Add((null, e));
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
        ActivityType.Phone => (Theme.Glyph.Phone, Theme.Accent, Theme.AccentLight, "Phone"),
        ActivityType.Setting => (Theme.Glyph.Settings, Theme.Neutral, Theme.NeutralBg, "Setting"),
        ActivityType.Visited => (Theme.Glyph.Globe, Theme.Accent, Theme.AccentLight, ""),
        ActivityType.Searched => (Theme.Glyph.Search, Theme.Neutral, Theme.NeutralBg, ""),
        ActivityType.LimitReached => (Theme.Glyph.Clock, Theme.Warn, Theme.WarnBg, "Daily limit reached"),
        _ => (Theme.Glyph.Blocked, Theme.Neutral, Theme.NeutralBg, "Declined"),
    };

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (_rows.Count == 0)
        {
            EmptyState.Draw(g, new Rectangle(0, 0, ContentWidth, Math.Max(Height, 240)), Theme.Glyph.Clock, _emptyTitle, _emptyText);
            return;
        }

        using var line = new Pen(Theme.Border);
        using var iconFont = Theme.Icon(12f);
        var y = -_scroll.Value;
        for (var i = 0; i < _rows.Count && y < ClientSize.Height; i++)
        {
            var h = RowH(i);
            if (y + h <= 0) { y += h; continue; }
            var (day, entry) = _rows[i];
            if (day is { } d)
            {
                using (var bg = new SolidBrush(Theme.WindowBg)) g.FillRectangle(bg, 0, y, ContentWidth, h);
                TextRenderer.DrawText(g, DayText(d), Theme.BodyBold, new Rectangle(16, y, ContentWidth - 32, h), Theme.TextSecondary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            }
            else if (entry is not null)
            {
                var look = Look(entry.Kind);
                var circle = new Rectangle(16, y + (h - 32) / 2, 32, 32);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var bg = new SolidBrush(look.Back)) g.FillEllipse(bg, circle);
                TextRenderer.DrawText(g, look.Glyph, iconFont, circle, look.Fore, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

                var time = entry.At.LocalDateTime.ToString("HH:mm");
                var timeW = 60;
                var textX = 60;
                var textW = ContentWidth - textX - timeW - 16;
                TextRenderer.DrawText(g, look.Verb.Length == 0 ? entry.ItemName : $"{look.Verb}: {entry.ItemName}", Theme.BodyBold, new Rectangle(textX, y + 6, textW, 22), Theme.Text,
                    TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                if (!string.IsNullOrEmpty(entry.Detail))
                    TextRenderer.DrawText(g, entry.Detail, Theme.Hint, new Rectangle(textX, y + 28, textW, 18), Theme.TextSecondary,
                        TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, time, Theme.Body, new Rectangle(ContentWidth - timeW - 16, y, timeW, h), Theme.TextSecondary,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                var next = i + 1 < _rows.Count ? _rows[i + 1] : default;
                if (next.Entry is not null) g.DrawLine(line, textX, y + h - 1, ContentWidth - 16, y + h - 1);
            }
            y += h;
        }
    }
}
