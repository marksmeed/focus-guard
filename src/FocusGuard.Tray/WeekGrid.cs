using System.Drawing.Drawing2D;
using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>
/// A week of half-hour cells (Monday to Sunday down the side, midnight to midnight across). Teal cells are allowed
/// times. Click or drag to paint; dragging from an allowed cell clears instead.
/// </summary>
internal sealed class WeekGrid : DrawnControl
{
    public const int Slots = 48;
    private static readonly DayOfWeek[] Days =
        { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday };
    private static readonly int LabelWidth = Px(44);
    private static readonly int HeaderHeight = Px(22);

    private readonly bool[,] _cells = new bool[7, Slots];
    private bool? _paint;
    private (int Day, int Slot) _hover = (-1, -1);

    public WeekGrid()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.CardBg;
        Font = Theme.Hint;
        Height = HeaderHeight + 7 * Px(30);
        Cursor = Cursors.Hand;
    }

    public event EventHandler? Changed;

    /// <summary>The colour of the painted times. The Homework page uses its own.</summary>
    public Color PaintColour { get; init; } = Theme.Accent;

    private bool _dimmed;

    /// <summary>Paints the times pale, for a page whose switch is off, so they don't look as if they're in use.</summary>
    public bool Dimmed
    {
        get => _dimmed;
        set { if (_dimmed == value) return; _dimmed = value; Invalidate(); }
    }

    private Color Painted => _dimmed ? Color.FromArgb((PaintColour.R + 2 * 255) / 3, (PaintColour.G + 2 * 255) / 3, (PaintColour.B + 2 * 255) / 3) : PaintColour;

    private readonly bool[,] _homework = new bool[7, Slots];
    private bool _hasHomework;
    private bool _worksInHomework;

    /// <summary>
    /// Marks when homework mode runs by itself, in a second colour with a key underneath, so a parent sees when it takes
    /// over from the painted times. Null for none.
    /// </summary>
    /// <param name="works">What the chart is for works in homework mode.</param>
    public void ShowHomework(List<ScheduleWindow>? windows, bool works)
    {
        var before = (bool[,])_homework.Clone();
        Mark(_homework, windows ?? new());
        var has = windows is { Count: > 0 };
        if (has == _hasHomework && works == _worksInHomework && before.Cast<bool>().SequenceEqual(_homework.Cast<bool>())) return;
        (_hasHomework, _worksInHomework) = (has, works);
        Invalidate();
    }

    private int KeyHeight => _hasHomework ? LogicalToDeviceUnits(24) : 0;

    /// <summary>Shows a schedule. Overnight times spill into the next morning.</summary>
    public void SetWindows(IEnumerable<ScheduleWindow> windows)
    {
        Mark(_cells, windows);
        Invalidate();
    }

    private static void Mark(bool[,] cells, IEnumerable<ScheduleWindow> windows)
    {
        Array.Clear(cells);
        foreach (var w in windows)
        {
            var start = SlotOf(w.Start);
            var end = w.End <= w.Start ? Slots + SlotOf(w.End) : SlotOf(w.End);
            foreach (var day in w.Days)
            {
                var d = Array.IndexOf(Days, day);
                for (var s = start; s < end; s++) cells[(d + s / Slots) % 7, s % Slots] = true;
            }
        }
    }

    /// <summary>The painted times as windows; days with the same times are grouped into one window.</summary>
    public List<ScheduleWindow> GetWindows()
    {
        var runs = new List<(DayOfWeek Day, int Start, int End)>();
        for (var d = 0; d < 7; d++)
        {
            for (var s = 0; s < Slots; s++)
            {
                if (!_cells[d, s]) continue;
                var e = s;
                while (e < Slots && _cells[d, e]) e++;
                runs.Add((Days[d], s, e));
                s = e;
            }
        }
        return runs.GroupBy(r => (r.Start, r.End))
            .OrderBy(g => Array.IndexOf(Days, g.First().Day)).ThenBy(g => g.Key.Start)
            .Select(g => new ScheduleWindow { Days = g.Select(r => r.Day).ToList(), Start = TimeOf(g.Key.Start), End = TimeOf(g.Key.End % Slots) })
            .ToList();
    }

    public void Fill(IEnumerable<DayOfWeek> days, TimeOnly start, TimeOnly end)
    {
        foreach (var day in days)
        {
            var d = Array.IndexOf(Days, day);
            for (var s = SlotOf(start); s < (end == TimeOnly.MinValue ? Slots : SlotOf(end)); s++) _cells[d, s] = true;
        }
        Invalidate();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Every hour of the week is painted.</summary>
    public bool IsFull => _cells.Cast<bool>().All(c => c);

    /// <summary>Every hour of every day.</summary>
    public static readonly ScheduleWindow AllWeek = new() { Days = Days.ToList(), Start = TimeOnly.MinValue, End = TimeOnly.MinValue };

    public void ClearAll()
    {
        Array.Clear(_cells);
        Invalidate();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static int SlotOf(TimeOnly t) => t.Hour * 2 + (t.Minute >= 30 ? 1 : 0);
    private static TimeOnly TimeOf(int slot) => new(slot / 2, slot % 2 * 30);

    private float CellWidth => (Width - LabelWidth - 1) / (float)Slots;
    private float RowHeight => (Height - HeaderHeight - KeyHeight - 1) / 7f;

    private (int Day, int Slot) CellAt(Point p)
    {
        if (p.X < LabelWidth || p.Y < HeaderHeight) return (-1, -1);
        var s = (int)((p.X - LabelWidth) / CellWidth);
        var d = (int)((p.Y - HeaderHeight) / RowHeight);
        return d is >= 0 and < 7 && s is >= 0 and < Slots ? (d, s) : (-1, -1);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        var (d, s) = CellAt(e.Location);
        if (d < 0) return;
        _paint = !_cells[d, s];
        Set(d, s);
        // Say so straight away, so a refresh of the panel during the drag doesn't reload the grid over it.
        Changed?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var cell = CellAt(e.Location);
        if (cell != _hover) { _hover = cell; Invalidate(); }
        if (_paint is not null && cell.Day >= 0) Set(cell.Day, cell.Slot);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_paint is null) return;
        _paint = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = (-1, -1);
        Invalidate();
    }

    private void Set(int d, int s)
    {
        if (_cells[d, s] == _paint) return;
        _cells[d, s] = _paint!.Value;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.None;
        var cw = CellWidth;
        var rh = RowHeight;

        for (var h = 0; h <= 24; h += 3)
        {
            var x = LabelWidth + h * 2 * cw;
            var label = h == 24 ? "" : $"{h:00}:00";
            TextRenderer.DrawText(g, label, Theme.Hint, new Point((int)x - Px(2), Px(2)), Theme.TextSecondary);
        }

        using var on = new SolidBrush(Painted);
        using var homework = new SolidBrush(HomeworkColour);
        using var off = new SolidBrush(Color.FromArgb(241, 245, 245));
        using var hover = new SolidBrush(Theme.AccentLight);
        using var thin = new Pen(Color.White);
        using var hourPen = new Pen(Theme.Border);
        for (var d = 0; d < 7; d++)
        {
            var y = HeaderHeight + d * rh;
            TextRenderer.DrawText(g, Days[d].ToString()[..3], Theme.Body, new Rectangle(0, (int)y, LabelWidth - Px(4), (int)rh), Theme.Text,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            for (var s = 0; s < Slots; s++)
            {
                var r = new RectangleF(LabelWidth + s * cw, y, cw, rh);
                g.FillRectangle(_cells[d, s] ? on : (d, s) == _hover ? hover : off, r);
                // Homework mode decides during its times. A strip of the painted colour stays, so the times under it can still be seen and changed.
                if (_hasHomework && _homework[d, s]) g.FillRectangle(homework, r.X, r.Y, r.Width, _cells[d, s] || (d, s) == _hover ? r.Height * 0.65f : r.Height);
                g.DrawRectangle(thin, r.X, r.Y, r.Width, r.Height);
            }
        }
        for (var h = 0; h <= 24; h += 3)
        {
            var x = LabelWidth + h * 2 * cw;
            g.DrawLine(hourPen, x, HeaderHeight, x, HeaderHeight + 7 * rh);
        }
        if (_hasHomework) DrawKey(g, (int)(HeaderHeight + 7 * rh));
    }

    private Color HomeworkColour => _worksInHomework ? Theme.Homework : Theme.HomeworkLight;

    private void DrawKey(Graphics g, int top)
    {
        var x = LabelWidth;
        var box = LogicalToDeviceUnits(12);
        var y = top + LogicalToDeviceUnits(8);
        foreach (var (colour, text) in new[] { (Painted, "Allowed"), (HomeworkColour, _worksInHomework ? "Homework mode: this group works" : "Homework mode: this group is closed") })
        {
            using var fill = new SolidBrush(colour);
            g.FillRectangle(fill, x, y, box, box);
            var size = TextRenderer.MeasureText(g, text, Theme.Hint);
            TextRenderer.DrawText(g, text, Theme.Hint, new Point(x + box + Px(3), y + (box - size.Height) / 2), Theme.TextSecondary);
            x += box + size.Width + LogicalToDeviceUnits(18);
        }
    }
}
