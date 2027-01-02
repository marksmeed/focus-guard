using System.Drawing.Drawing2D;
using System.Drawing.Text;
using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>
/// The white card with the children's lessons on the cover, one day at a time with arrows to the others. Two children are
/// beside each other. With more there is no room for that, so they get arrows too.
/// </summary>
internal sealed class SkyLessons : Panel
{
    /// <summary>At this size the drawing is 1280 by 720.</summary>
    public const int Wide = 624;
    private const int Edge = 28, Gap = 30, Top0 = 62, Names = 36, Foot = 34, Row = 40, LeastRow = 24;

    private readonly PcCover _cover;
    private readonly SkyArrow _before, _after, _childBefore, _childAfter;
    private LockScreenLessons? _lessons;
    private DateOnly? _date;
    private int _child;
    private float _scale = 1, _least = 13;
    private int _row;

    public SkyLessons(PcCover cover)
    {
        _cover = cover;
        BackColor = Color.White;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        AccessibleRole = AccessibleRole.Grouping;
        _before = new SkyArrow(left: true) { AccessibleName = "The school day before" };
        _after = new SkyArrow(left: false) { AccessibleName = "The next school day" };
        _childBefore = new SkyArrow(left: true) { AccessibleName = "The child before" };
        _childAfter = new SkyArrow(left: false) { AccessibleName = "The next child" };
        _before.Click += (_, _) => Go(-1);
        _after.Click += (_, _) => Go(1);
        _childBefore.Click += (_, _) => GoChild(-1);
        _childAfter.Click += (_, _) => GoChild(1);
        Controls.AddRange(new Control[] { _before, _after, _childBefore, _childAfter });
    }

    public bool Any => _lessons is not null;

    /// <summary>Which day is showing. It stays the same day when newer lessons come in.</summary>
    private int Index => _lessons is null ? 0 : _date is { } date && _lessons.Days.FindIndex(d => d.Date == date) is >= 0 and var at ? at : _lessons.Start;
    private LockScreenDay Day => _lessons!.Days[Index];
    private bool OneByOne => Day.Children.Count > 2;
    private List<LockScreenChild> Showing => OneByOne ? new() { Day.Children[Math.Clamp(_child, 0, Day.Children.Count - 1)] } : Day.Children;
    private bool HasNames => Day.Children.Any(c => c.Name.Length > 0);

    /// <returns>True when it has come or gone, so that the cover has to be laid out again.</returns>
    public bool Set(LockScreenLessons? lessons)
    {
        var any = Any;
        _lessons = lessons;
        if (Any) Say();
        return any != Any;
    }

    private void Go(int by)
    {
        if (!Any) return;
        _date = _lessons!.Days[Math.Clamp(Index + by, 0, _lessons.Days.Count - 1)].Date;
        Say();
    }

    private void GoChild(int by)
    {
        if (!Any) return;
        _child = Math.Clamp(_child + by, 0, Day.Children.Count - 1);
        Say();
    }

    private void Say()
    {
        _before.Can = Index > 0;
        _after.Can = Index < _lessons!.Days.Count - 1;
        _before.Visible = _after.Visible = _lessons.Days.Count > 1;
        _childBefore.Can = _child > 0;
        _childAfter.Can = _child < Day.Children.Count - 1;
        _childBefore.Visible = _childAfter.Visible = OneByOne;
        AccessibleName = $"Lessons. {Day.Title}. " + string.Join(". ", Showing.Select(c => $"{c.Name} {c.Text ?? string.Join(", ", c.Lessons.Select(l => $"{l.At} {l.Subject} {l.Room}".TrimEnd()))}".Trim()));
        Invalidate(true);
    }

    private int Px(float size) => (int)Math.Round(size * _scale);

    /// <summary>As tall as the longest day needs, so it keeps its size while looking through them.</summary>
    /// <param name="least">The smallest text, in pixels.</param>
    /// <param name="tallest">How tall it can be.</param>
    public void Fit(float scale, float least, int tallest)
    {
        if (!Any) return;
        (_scale, _least) = (scale, least);
        var rows = Math.Max(3, _lessons!.Days.Max(d => d.Children.Max(c => c.Lessons.Count)));
        var other = Px(Top0) + (HasNames ? Px(Names) : 0) + Math.Max(Px(Foot), (int)(least * 2));
        _row = Math.Max(Math.Max(Px(LeastRow), (int)(least * 1.45f)), Math.Min(Px(Row), (tallest - other) / rows));
        Size = new Size(Px(Wide), Math.Min(tallest, other + rows * _row));
        var arrow = Math.Max(Px(34), 24);
        _before.Size = _after.Size = new Size(arrow, arrow);
        var y = (Px(Top0) - arrow) / 2 + Px(4);
        _after.Location = new Point(Width - Px(Edge) - arrow, y);
        _before.Location = new Point(_after.Left - Px(270) - arrow, y);
        var small = Math.Min(arrow, Math.Max(Px(Names) - 2, 22));
        _childBefore.Size = _childAfter.Size = new Size(small, small);
        _childAfter.Location = new Point(Width - Px(Edge) - small, Px(Top0));
        _childBefore.Location = new Point(_childAfter.Left - Px(8) - small, Px(Top0));
    }

    private Font Make(float size, bool bold) => new(SkyText.Plain, Math.Max(_least, size * _scale), bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        _cover.DrawSky(e.Graphics, Bounds, Point.Empty);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Theme.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), Px(16));
        e.Graphics.FillPath(Brushes.White, path);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (!Any) return;
        var g = e.Graphics;
        const TextFormatFlags line = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter;
        using var head = Make(20, true);
        using var title = Make(17, true);
        using var plain = Make(16, false);
        using var bold = Make(16, true);
        using var hint = Make(14, false);
        using var pen = new Pen(Theme.NavBg);
        var (edge, wide) = (Px(Edge), Width - 2 * Px(Edge));
        var y = Px(4);
        TextRenderer.DrawText(g, "Lessons", head, new Rectangle(edge, y, Px(200), Px(Top0)), Theme.Text, line);
        var day = _before.Visible ? Rectangle.FromLTRB(_before.Right, y, _after.Left, y + Px(Top0)) : new Rectangle(edge + Px(150), y, wide - Px(150), Px(Top0));
        TextRenderer.DrawText(g, Day.Title, title, day, Theme.Text, line | (_before.Visible ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Right));
        y = Px(Top0);
        var showing = Showing;
        var gap = Px(Gap);
        var column = (wide - gap * (showing.Count - 1)) / showing.Count;
        for (var c = 0; c < showing.Count; c++)
        {
            var (child, x, top) = (showing[c], edge + c * (column + gap), y);
            if (HasNames)
            {
                var name = OneByOne ? $"{child.Name} ({Math.Clamp(_child, 0, Day.Children.Count - 1) + 1} of {Day.Children.Count})" : child.Name;
                TextRenderer.DrawText(g, name, title, new Rectangle(x, top, OneByOne ? _childBefore.Left - x : column, Px(Names)), Theme.Accent, line);
                top += Px(Names);
            }
            g.DrawLine(pen, x, top, x + column, top);
            if (child.Text is { } text) TextRenderer.DrawText(g, text, plain, new Rectangle(x, top, column, _row), Theme.TextSecondary, line);
            var time = TextRenderer.MeasureText(g, "00:00", bold, Size.Empty, TextFormatFlags.NoPadding).Width + Px(14);
            for (var i = 0; i < child.Lessons.Count; i++, top += _row)
            {
                var lesson = child.Lessons[i];
                if (i > 0) g.DrawLine(pen, x, top, x + column, top);
                var font = lesson.Over ? plain : bold;
                var room = Math.Min(column / 3, TextRenderer.MeasureText(g, lesson.Room, hint, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width + 2);
                TextRenderer.DrawText(g, lesson.At, font, new Rectangle(x, top, time, _row), lesson.Over ? Theme.TextSecondary : Theme.Accent, line);
                TextRenderer.DrawText(g, Words.Theirs(lesson.Subject), font, new Rectangle(x + time, top, column - time - room - Px(6), _row), lesson.Over ? Theme.TextSecondary : Theme.Text, line);
                TextRenderer.DrawText(g, lesson.Room, hint, new Rectangle(x + column - room, top, room, _row), Theme.TextSecondary, line | TextFormatFlags.Right);
            }
        }
        var foot = Math.Max(Px(Foot), (int)(_least * 2));
        TextRenderer.DrawText(g, _lessons!.From, hint, new Rectangle(edge, Height - foot, wide, foot - Px(4)), Theme.TextSecondary, line);
    }
}

/// <summary>A round arrow on the white card. At the end it stays where it is, only paler, so nothing moves under the mouse.</summary>
internal sealed class SkyArrow : Button
{
    private readonly bool _left;
    private bool _hover, _can = true;

    public SkyArrow(bool left)
    {
        _left = left;
        BackColor = Color.White;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
    }

    /// <summary>There is something that way. Not Enabled, which would throw the keyboard off it at the last day.</summary>
    public bool Can
    {
        get => _can;
        set { _can = value; Cursor = value ? Cursors.Hand : Cursors.Default; Invalidate(); }
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Color.White);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var ring = new RectangleF(1, 1, Width - 3, Height - 3);
        using (var fill = new SolidBrush(_hover && _can ? Theme.AccentLight : Color.White)) g.FillEllipse(fill, ring);
        using (var edge = new Pen(_can ? Theme.Accent : Theme.NavBg)) g.DrawEllipse(edge, ring);
        var (x, y, s) = (Width / 2f, Height / 2f, Height / 6f);
        using (var pen = new Pen(_can ? Theme.Accent : Theme.Border, Math.Max(1.6f, Height / 16f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
        {
            var tip = _left ? -s / 2 : s / 2;
            g.DrawLines(pen, new[] { new PointF(x - tip, y - s), new PointF(x + tip, y), new PointF(x - tip, y + s) });
        }
        if (Focused && ShowFocusCues)
            using (var dots = new Pen(Theme.AccentDark) { DashStyle = DashStyle.Dot })
                g.DrawEllipse(dots, 4, 4, Width - 9, Height - 9);
    }
}
