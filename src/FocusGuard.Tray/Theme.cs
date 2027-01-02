using System.Collections.Concurrent;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>The approved FocusGuard look (design spec v1): teal accent, white cards, coloured pills that always carry a word.</summary>
internal static class Theme
{
    public static readonly Color Accent = ColorTranslator.FromHtml("#0F766E");
    public static readonly Color AccentDark = ColorTranslator.FromHtml("#0B5E58");
    public static readonly Color AccentLight = ColorTranslator.FromHtml("#CCEDE9");
    public static readonly Color WindowBg = ColorTranslator.FromHtml("#F3F6F6");
    public static readonly Color NavBg = ColorTranslator.FromHtml("#EAF0EF");
    public static readonly Color CardBg = Color.White;
    public static readonly Color Border = ColorTranslator.FromHtml("#DDE4E3");
    public static readonly Color Text = ColorTranslator.FromHtml("#1F2A2A");
    public static readonly Color TextSecondary = ColorTranslator.FromHtml("#4B5B5B");
    public static readonly Color Ok = ColorTranslator.FromHtml("#15803D");
    public static readonly Color OkBg = ColorTranslator.FromHtml("#DCFCE7");
    public static readonly Color Warn = ColorTranslator.FromHtml("#B45309");
    public static readonly Color WarnBg = ColorTranslator.FromHtml("#FEF3C7");
    public static readonly Color Stop = ColorTranslator.FromHtml("#BE123C");
    public static readonly Color StopBg = ColorTranslator.FromHtml("#FFE4E6");
    public static readonly Color Neutral = ColorTranslator.FromHtml("#475569");
    /// <summary>Homework times on the week charts.</summary>
    public static readonly Color Homework = ColorTranslator.FromHtml("#6366F1");
    public static readonly Color HomeworkLight = ColorTranslator.FromHtml("#C7D2FE");
    public static readonly Color NeutralBg = ColorTranslator.FromHtml("#E2E8F0");

    private static readonly string UiFamily = Installed("Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";
    private static readonly string UiDisplay = Installed("Segoe UI Variable Display") ? "Segoe UI Variable Display" : "Segoe UI Semibold";
    public static readonly string IconFamily = Installed("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

    public static Font Body { get; } = new(UiFamily, 10.5f);
    public static Font BodyBold { get; } = new(UiFamily, 10.5f, FontStyle.Bold);
    public static Font Hint { get; } = new(UiFamily, 9f);
    public static Font HintBold { get; } = new(UiFamily, 9f, FontStyle.Bold);
    public static Font CardTitle { get; } = new(UiDisplay, 12f, FontStyle.Bold);
    public static Font PageTitle { get; } = new(UiDisplay, 18f, FontStyle.Bold);
    public static Font DialogTitle { get; } = new(UiDisplay, 13.5f, FontStyle.Bold);
    public static Font Nav { get; } = new(UiFamily, 11f);
    public static Font Icon(float size) => new(IconFamily, size);

    private static Icon? _appIcon;
    private static Image? _mark;

    /// <summary>The FocusCollie logo for windows and the icon by the clock. Falls back to Windows' shield if it can't be read.</summary>
    public static Icon AppIcon => _appIcon ??= Load(s => { using var decoded = new Icon(s); return (Icon)decoded.Clone(); }) ?? SystemIcons.Shield;

    /// <summary>The logo as a picture, drawn in the teal header and title bars.</summary>
    public static Image? Mark => _mark ??= Load(s => { using var decoded = new Bitmap(s); return (Image)new Bitmap(decoded); });

    private static T? Load<T>(Func<System.IO.Stream, T> make) where T : class
    {
        try
        {
            var name = typeof(T) == typeof(Icon) ? "collie.ico" : "collie-mark.png";
            using var stream = typeof(Theme).Assembly.GetManifestResourceStream(name);
            if (stream is null) return null;
            using var copy = new System.IO.MemoryStream();
            stream.CopyTo(copy);
            copy.Position = 0;
            return make(copy);
        }
        catch { return null; }
    }

    /// <summary>Draws the logo in a square, or the shield glyph if the picture is missing.</summary>
    public static void DrawMark(Graphics g, Rectangle box, float glyphSize, string glyph)
    {
        if (Mark is { } mark)
        {
            var old = g.InterpolationMode;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(mark, box);
            g.InterpolationMode = old;
            return;
        }
        using var font = new Font(IconFamily, glyphSize);
        TextRenderer.DrawText(g, glyph, font, box, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    /// <summary>Segoe MDL2 (Windows 10) and Fluent (Windows 11) icon glyphs. Those that aren't in both are chosen by the font.</summary>
    public static class Glyph
    {
        public const string Home = "\uE80F";
        public const string Globe = "\uE774";
        public const string Apps = "\uE71D";
        public const string Inbox = "\uE715";
        public const string Settings = "\uE713";
        public const string Shield = "\uEA18";
        public const string Book = "\uE82D";
        public const string Clock = "\uE823";
        public const string Key = "\uE8D7";
        public const string Party = "\uE899";
        public const string Lock = "\uE72E";
        public const string Hourglass = "\uE916";
        public const string Blocked = "\uE711"; // Cancel (an X): in both Segoe MDL2 Assets (Windows 10) and Segoe Fluent Icons
        public const string Info = "\uE946";
        public const string Search = "\uE721";
        public const string ChevronDown = "\uE70D";
        public const string ChevronRight = "\uE76C";
        public const string Check = "\uE73E";
        public const string Unlock = "\uE785";
        public const string History = "\uE81C";
        public const string Phone = "\uE8EA";
        public const string Person = "\uE77B";
        public const string Calendar = "\uE787";
        public const string Star = "\uE734";
    }

    private static bool Installed(string family)
    {
        using var fonts = new InstalledFontCollection();
        return fonts.Families.Any(f => string.Equals(f.Name, family, StringComparison.OrdinalIgnoreCase));
    }

    public static (Color Fore, Color Back, string Text) Pill(SeenApp app) => (app.Group, app.RuleId is null) switch
    {
        _ when app.Unchecked => (Neutral, NeutralBg, "Open for now"),
        (_, true) when app.Group == Group.Always => (Ok, OkBg, "Allowed (no list)"),
        (_, true) => (Neutral, NeutralBg, "Unsorted"),
        (Group.Always, _) => (Ok, OkBg, "Always allowed"),
        (Group.Scheduled, _) when app.GroupAlways => (Ok, OkBg, app.GroupName ?? "Always allowed"),
        (Group.Scheduled, _) => (Warn, WarnBg, app.GroupName is { Length: > 0 } g ? $"{g} times" : "At set times"),
        _ => (Stop, StopBg, "Blocked"),
    };

    public static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var path = new GraphicsPath();
        var d = radius * 2;
        if (radius <= 0) { path.AddRectangle(r); return path; }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>A coloured rounded pill with a dot and a word, e.g. "● Blocked".</summary>
    /// <summary>How wide a pill with a dot is drawn.</summary>
    public static int PillWidth(string text, Font font) => TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPadding).Width + Px(30);

    public static void DrawPill(Graphics g, Rectangle bounds, Color fore, Color back, string text, Font font, bool dashed = false)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var size = TextRenderer.MeasureText(g, text, font, Size.Empty, TextFormatFlags.NoPadding);
        var left = Px(dashed ? 10 : 22); // A dashed one has no dot.
        var w = size.Width + left + Px(dashed ? 10 : 8);
        if (dashed) w = Math.Min(w, bounds.Width); // Its group can have any name. The list has its menu beside it.
        var h = Math.Min(bounds.Height, size.Height + Px(10));
        var r = new Rectangle(bounds.X, bounds.Y + (bounds.Height - h) / 2, w, h);
        if (r.Right > bounds.Right + 2) TextRenderer.CutOff?.Invoke(text);
        using (var path = Rounded(r, h / 2))
        using (var b = new SolidBrush(back))
        using (var edge = new Pen(fore) { DashStyle = DashStyle.Dash })
        {
            g.FillPath(b, path);
            if (dashed) g.DrawPath(edge, path);
        }
        if (!dashed)
            using (var dot = new SolidBrush(fore))
                g.FillEllipse(dot, r.X + Px(10), r.Y + h / 2 - Px(4), Px(8), Px(8));
        TextRenderer.DrawText(g, text, font, new Rectangle(r.X + left, r.Y, w - left - (dashed ? Px(6) : 0), h), fore,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }

    public static Label Label(string text, Font? font = null, Color? color = null) => new()
    {
        Text = text, AutoSize = true, Font = font ?? Body, ForeColor = color ?? Text, BackColor = Color.Transparent,
        // Card headings get a little room below them, so they don't sit on the first line of text.
        Margin = ReferenceEquals(font, CardTitle) ? PxPad(3, 0, 3, 6) : PxPad(3, 0, 3, 0),
    };
}

/// <summary>A page of cards, one under the other.</summary>
internal class PageRows : TableLayoutPanel
{
    private bool _upAndDown;

    /// <summary>Lets the page scroll up and down, never sideways: its cards are always as wide as the room beside the scroll bar.</summary>
    public void ScrollUpAndDown()
    {
        _upAndDown = true;
        HorizontalScroll.Maximum = 0; // Without this, the room the scroll bar takes makes Windows add a sideways one too.
        HorizontalScroll.Enabled = false;
        HorizontalScroll.Visible = false;
        AutoScroll = true;
    }

    /// <summary>Where the cards go. Left to itself, Windows keeps the width from before the window was made narrower.</summary>
    public override Rectangle DisplayRectangle
    {
        get
        {
            var all = base.DisplayRectangle;
            return _upAndDown ? new Rectangle(Padding.Left, all.Y, Math.Max(0, ClientSize.Width - Padding.Horizontal), all.Height) : all;
        }
    }
}

/// <summary>A white card with a thin border and rounded corners.</summary>
internal class Card : Panel
{
    public Color Fill { get; set; } = Theme.CardBg;
    public Color Outline { get; set; } = Theme.Border;

    public Card()
    {
        DoubleBuffered = true;
        BackColor = Theme.WindowBg;
        Padding = PxPad(16);
        SetStyle(ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = Theme.Rounded(r, Px(8));
        using var fill = new SolidBrush(Fill);
        using var pen = new Pen(Outline);
        e.Graphics.FillPath(fill, path);
        e.Graphics.DrawPath(pen, path);
    }
}

/// <summary>Flat button in the FocusGuard style: primary (teal), secondary (white with border) or danger (rose text).</summary>
/// <summary>The row of buttons at the bottom of a pop-up. In a language with long words they can take two lines.</summary>
internal sealed class ButtonRow : FlowLayoutPanel
{
    public ButtonRow(int side)
    {
        (FlowDirection, Dock, BackColor) = (FlowDirection.RightToLeft, DockStyle.Bottom, Theme.WindowBg);
        Padding = PxPad(side, 12, side, 4); // Each button has 8 below it.
        Height = Px(58);
    }

    public void Add(FlatButton button)
    {
        button.Margin = PxPad(8, 0, 0, 8);
        Controls.Add(button);
    }

    /// <summary>As tall as its buttons need in a window this wide.</summary>
    public void FitTo(int width)
    {
        var (room, used, lines) = (width - Padding.Horizontal, 0, 1);
        foreach (Control button in Controls)
        {
            var wide = button.Width + button.Margin.Horizontal;
            if (used > 0 && used + wide > room) (used, lines) = (0, lines + 1);
            used += wide;
        }
        Height = Padding.Vertical + lines * Px(42);
    }
}

internal sealed class FlatButton : Button
{
    public enum Kind { Primary, Secondary, Danger }

    public FlatButton(string text, Kind kind = Kind.Secondary, string? glyph = null)
    {
        Text = glyph is null ? text : text;
        Glyph = glyph;
        Style = kind;
        FlatStyle = FlatStyle.Flat;
        Font = Theme.Body;
        Height = Px(34);
        Cursor = Cursors.Hand;
        AutoSize = false;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        Width = WidthFor(text);
        ApplyStyle();
    }

    private int WidthFor(string text) => Math.Max(Px(84), TextRenderer.MeasureText(text, Font).Width + Px(Glyph is null ? 32 : 56));

    public string? Glyph { get; }
    public Kind Style { get; private set; }

    private string? _idleText;

    /// <summary>Shows at once that a click was noticed: greys the button and says what is happening. Null puts it back.</summary>
    public void SetBusy(string? what)
    {
        if (what is not null) _idleText ??= Text;
        Text = what ?? _idleText ?? Text;
        if (what is null) _idleText = null;
        else Width = Math.Max(Width, TextRenderer.MeasureText(what, Font).Width + Px(32));
        Enabled = what is null;
        Update(); // Draw it now, before the work starts.
    }

    /// <summary>Changes what the button says and makes it as wide as that needs.</summary>
    public void SetText(string text)
    {
        if (_idleText is not null) { _idleText = text; return; } // Busy: it is shown afterwards.
        if (Text == text) return;
        Text = text;
        Width = WidthFor(text);
    }

    public void SetKind(Kind kind)
    {
        if (Style == kind) return;
        Style = kind;
        ApplyStyle();
    }

    private void ApplyStyle()
    {
        FlatAppearance.BorderSize = Style == Kind.Primary ? 0 : 1;
        FlatAppearance.BorderColor = Theme.Border;
        BackColor = Style == Kind.Primary ? Theme.Accent : Color.White;
        ForeColor = Style switch { Kind.Primary => Color.White, Kind.Danger => Theme.Stop, _ => Theme.Text };
        FlatAppearance.MouseOverBackColor = Style == Kind.Primary ? Theme.AccentDark : Theme.WindowBg;
        FlatAppearance.MouseDownBackColor = Style == Kind.Primary ? Theme.AccentDark : Theme.AccentLight;
    }

    private bool _hover, _down;
    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }

    // Drawn here rather than by Windows, whose flat buttons put the text a pixel or two off centre,
    // more so at display scaling above 100%.
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var back = !Enabled ? Theme.WindowBg
            : _down ? FlatAppearance.MouseDownBackColor
            : _hover ? FlatAppearance.MouseOverBackColor
            : BackColor;
        // Rounded like the text boxes (FieldFrame), on whatever the button sits on.
        g.Clear(Parent?.BackColor is { A: 255 } under ? under : Theme.CardBg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = Theme.Rounded(new Rectangle(1, 1, Width - 3, Height - 3), Px(6)))
        using (var fill = new SolidBrush(back))
        {
            g.FillPath(fill, path);
            if (Style != Kind.Primary || !Enabled)
                using (var pen = new Pen(Theme.Border)) g.DrawPath(pen, path);
        }
        g.SmoothingMode = SmoothingMode.Default;
        var fore = Enabled ? ForeColor : Theme.TextSecondary;
        const TextFormatFlags centre = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        if (Glyph is null)
        {
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, fore, centre);
        }
        else
        {
            var gap = Px(22);
            var textSize = TextRenderer.MeasureText(g, Text, Font, Size.Empty, TextFormatFlags.NoPadding);
            var x = (Width - gap - textSize.Width) / 2;
            using var icon = Theme.Icon(11f);
            TextRenderer.DrawText(g, Glyph, icon, new Rectangle(x, 0, gap, Height), fore, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(x + gap, 0, textSize.Width + 2, Height), fore, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        }
        if (Focused && ShowFocusCues)
        {
            var r = ClientRectangle; r.Inflate(-3, -3);
            ControlPaint.DrawFocusRectangle(g, r, fore, back);
        }
    }
}

/// <summary>An on/off switch drawn in the accent colour.</summary>
internal sealed class ToggleSwitch : DrawnControl
{
    private bool _checked;

    public ToggleSwitch()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        Size = PxSize(52, 28);
        Cursor = Cursors.Hand;
        BackColor = Color.Transparent;
        TabStop = true;
    }

    public bool Checked
    {
        get => _checked;
        set { if (_checked == value) return; _checked = value; Invalidate(); }
    }

    /// <summary>Raised when the user clicks; the owner decides whether the change happens.</summary>
    public event EventHandler? Toggled;

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        Toggled?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Space or Keys.Enter) Toggled?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new Rectangle(1, 1, Width - 3, Height - 3);
        using (var path = Theme.Rounded(r, r.Height / 2))
        using (var fill = new SolidBrush(_checked ? Theme.Accent : Color.FromArgb(203, 213, 213)))
            g.FillPath(fill, path);
        var knob = r.Height - Px(6);
        var x = _checked ? r.Right - knob - Px(3) : r.X + Px(3);
        using var white = new SolidBrush(Color.White);
        g.FillEllipse(white, x, r.Y + Px(3), knob, knob);
        if (Focused) ControlPaint.DrawFocusRectangle(g, ClientRectangle);
    }
}

/// <summary>A row of joined buttons where one is selected, e.g. 15m | 30m | 1h.</summary>
internal sealed class Segmented : DrawnControl
{
    private readonly List<(string Label, object Value)> _items = new();
    private int _selected;

    public Segmented()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Height = Px(34);
        Font = Theme.Body;
        Cursor = Cursors.Hand;
    }

    public event EventHandler? SelectionChanged;
    /// <summary>Raised on every click, before the selection changes. Return true to keep the selection as it is.</summary>
    public Func<int, bool>? ItemClicking;

    public void SetItems(IEnumerable<(string Label, object Value)> items, int selected)
    {
        _items.Clear();
        _items.AddRange(items);
        _selected = Math.Clamp(selected, 0, Math.Max(0, _items.Count - 1));
        Invalidate();
    }

    /// <summary>Selects an item without raising SelectionChanged.</summary>
    public void Select(int index)
    {
        _selected = Math.Clamp(index, 0, Math.Max(0, _items.Count - 1));
        Invalidate();
    }

    /// <summary>Wider parts for longer words, instead of all the same. Without it, only when the longest wouldn't fit.</summary>
    public bool FitWords { get; init; }

    /// <summary>Smaller letters when long words leave no room between the choices.</summary>
    private bool Tight => NeededWidth - Px(6) * _items.Count > Width;
    private Font Letters(bool bold) => Tight ? (bold ? Theme.HintBold : Theme.Hint) : bold ? Theme.BodyBold : Font;

    /// <summary>Where one of the choices is drawn.</summary>
    private Rectangle Cell(int index)
    {
        var words = _items.Select(i => TextRenderer.MeasureText(i.Label, Letters(true), Size.Empty, TextFormatFlags.NoPadding).Width).ToList();
        var w = (float)Width / _items.Count;
        if (!FitWords && words.Max() <= w) return new Rectangle((int)(index * w), 0, (int)w, Height - 1);
        var spare = (Width - words.Sum()) / (float)_items.Count;
        var left = words.Take(index).Sum() + index * spare;
        return new Rectangle((int)left, 0, (int)(words[index] + spare), Height - 1);
    }

    /// <summary>Shows people's names, cutting long ones when they don't all fit.</summary>
    public void SetNames(List<(string Name, object Value)> names, int selected, int room)
    {
        for (var most = names.Select(n => n.Name.Length).Append(3).Max(); most > 2; most--)
        {
            SetItems(names.Select(n => (n.Name.Length <= most ? n.Name : n.Name[..(most - 1)].TrimEnd() + "…", n.Value)), Math.Max(0, selected));
            Width = Math.Max(Px(80) * names.Count, NeededWidth + Px(12) * names.Count);
            if (Width <= room) return;
        }
        Width = Math.Min(Width, room);
    }

    /// <summary>The narrowest this can be with room round every word.</summary>
    public int NeededWidth => _items.Sum(i => TextRenderer.MeasureText(i.Label, Theme.BodyBold, Size.Empty, TextFormatFlags.NoPadding).Width + Px(12));

    public object? SelectedValue => _items.Count == 0 ? null : _items[_selected].Value;
    public int SelectedIndex => _selected;
    public int Count => _items.Count;
    public string SelectedLabel => _items.Count == 0 ? "" : _items[_selected].Label;

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (_items.Count == 0) return;
        var i = Enumerable.Range(0, _items.Count).FirstOrDefault(n => e.X < Cell(n).Right, _items.Count - 1);
        if (ItemClicking?.Invoke(i) == true) return;
        if (i == _selected) return;
        _selected = i;
        Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.CardBg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (_items.Count == 0) return;
        var outer = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = Theme.Rounded(outer, Px(6)))
        using (var white = new SolidBrush(Color.White))
        using (var pen = new Pen(Theme.Border))
        {
            g.FillPath(white, path);
            g.DrawPath(pen, path);
        }
        for (var i = 0; i < _items.Count; i++)
        {
            var cell = Cell(i);
            if (i == _selected)
            {
                using var sel = new SolidBrush(Theme.Accent);
                using var path = Theme.Rounded(Rectangle.Inflate(cell, -Px(2), -Px(2)), Px(5));
                g.FillPath(sel, path);
            }
            else if (i > 0 && i != _selected + 1)
            {
                using var pen = new Pen(Theme.Border);
                g.DrawLine(pen, cell.X, Px(6), cell.X, Height - Px(7));
            }
            TextRenderer.DrawText(g, _items[i].Label, Letters(i == _selected), cell,
                i == _selected ? Color.White : Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }
}

/// <summary>A round tinted circle with an icon glyph, used in the status card and pop-ups.</summary>
internal sealed class GlyphBadge : DrawnControl
{
    /// <param name="size">At 100% display scaling.</param>
    public GlyphBadge(int size = 48)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        Size = PxSize(size, size);
        BackColor = Color.Transparent;
    }

    public string Glyph { get; set; } = Theme.Glyph.Shield;
    public Color Tint { get; set; } = Theme.Accent;
    public Color Circle { get; set; } = Theme.AccentLight;

    /// <summary>Draws the FocusCollie logo on a teal circle instead of the glyph, when the logo can be read.</summary>
    public bool Logo { get; set; }

    public void Set(string glyph, Color tint, Color circle)
    {
        if (Glyph == glyph && Tint == tint && Circle == circle) return;
        Glyph = glyph;
        Tint = tint;
        Circle = circle;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (Logo && Theme.Mark is not null)
        {
            using (var teal = new SolidBrush(Theme.Accent)) g.FillEllipse(teal, 0, 0, Width - 1, Height - 1);
            var inset = Width / 5;
            Theme.DrawMark(g, new Rectangle(inset, inset, Width - 2 * inset, Height - 2 * inset), Width / Zoom * 0.36f, Glyph);
            return;
        }
        using (var b = new SolidBrush(Circle)) g.FillEllipse(b, 0, 0, Width - 1, Height - 1);
        using var font = Theme.Icon(Width / Zoom * 0.36f);
        TextRenderer.DrawText(g, Glyph, font, ClientRectangle, Tint, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}

/// <summary>App icons from each program's own .exe, cached; a lettered tile when the file can't be read (e.g. Store apps).</summary>
internal static class AppIcons
{
    private static readonly Dictionary<string, Image> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Color[] Tiles =
    {
        ColorTranslator.FromHtml("#0F766E"), ColorTranslator.FromHtml("#2563EB"), ColorTranslator.FromHtml("#7C3AED"),
        ColorTranslator.FromHtml("#DB2777"), ColorTranslator.FromHtml("#EA580C"), ColorTranslator.FromHtml("#4D7C0F"),
    };

    // Everything on show that draws icons: each may be showing the tile of an icon that another one asked for first.
    private static readonly HashSet<Control> Showing = new();

    // The newest first: those are the rows on show now, not the ones already scrolled past.
    private static readonly ConcurrentStack<(string Key, string Path, int Size, SynchronizationContext Ui)> Waiting = new();
    private static readonly SemaphoreSlim Readers = new(3);

    /// <summary>
    /// For controls that ask while they draw: a lettered tile at once, and the icon as soon as it has been read. Opening a
    /// program's file can take long (a virus check, a drive that has gone to sleep or isn't there), and the page mustn't wait for it.
    /// </summary>
    public static Image Soon(string path, string name, Control owner, int width = 32)
    {
        var size = Px(width);
        if (Showing.Add(owner)) owner.Disposed += (_, _) => Showing.Remove(owner);
        var key = path + "|" + size;
        if (Cache.TryGetValue(key, out var cached)) return cached;
        if (SynchronizationContext.Current is not { } ui) return Cache[key] = Read(path, size) ?? Lettered(name, size);
        // The tile is kept until the icon takes its place. A program without one keeps the tile.
        var tile = Cache[key] = Lettered(name, size);
        Waiting.Push((key, path, size, ui));
        _ = Task.Run(ReadNextAsync);
        return tile;
    }

    private static async Task ReadNextAsync()
    {
        await Readers.WaitAsync();
        try
        {
            if (!Waiting.TryPop(out var next) || Read(next.Path, next.Size) is not { } icon) return;
            // The cache belongs to the thread that draws.
            next.Ui.Post(_ =>
            {
                Cache[next.Key] = icon;
                foreach (var control in Showing) control.Invalidate();
            }, null);
        }
        finally
        {
            Readers.Release();
        }
    }

    /// <summary>The program's own icon, or null when its file has none or can't be read.</summary>
    private static Image? Read(string path, int size)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon is null) return null;
            using var full = icon.ToBitmap();
            return new Bitmap(full, size, size);
        }
        catch
        {
            return null; // Not readable by this user.
        }
    }

    private static Image Lettered(string name, int size)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        var color = Tiles[Math.Abs(StringComparer.OrdinalIgnoreCase.GetHashCode(name)) % Tiles.Length];
        using (var path = Theme.Rounded(new Rectangle(0, 0, size - 1, size - 1), size / 5))
        using (var b = new SolidBrush(color))
            g.FillPath(b, path);
        var letter = string.IsNullOrWhiteSpace(name) ? "?" : name.Trim()[..1].ToUpperInvariant();
        using var font = new Font(Theme.BodyBold.FontFamily, size * 0.42f, FontStyle.Bold, GraphicsUnit.Pixel);
        TextRenderer.DrawText(g, letter, font, new Rectangle(0, 0, size, size), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        return bmp;
    }
}

/// <summary>A rounded search box with a magnifier icon and a teal border while typing.</summary>
internal sealed class SearchBox : DrawnControl
{
    public readonly TextBox Box = new() { BorderStyle = BorderStyle.None, Font = Theme.Body, PlaceholderText = "Search apps", BackColor = Color.White };

    public SearchBox()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        TabStop = false; // The Tab key goes to the text box itself.
        Height = Px(36);
        Width = Px(260);
        Cursor = Cursors.IBeam;
        Controls.Add(Box);
        Box.GotFocus += (_, _) => Invalidate();
        Box.LostFocus += (_, _) => Invalidate();
        Click += (_, _) => Box.Focus();
        Layout += (_, _) => Box.SetBounds(Px(36), (Height - Box.PreferredHeight) / 2, Width - Px(48), Box.PreferredHeight);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.WindowBg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var focused = Box.Focused;
        using (var path = Theme.Rounded(new Rectangle(1, 1, Width - 3, Height - 3), (Height - 3) / 2))
        using (var fill = new SolidBrush(Color.White))
        using (var pen = new Pen(focused ? Theme.Accent : Theme.Border, focused ? 2 : 1))
        {
            g.FillPath(fill, path);
            g.DrawPath(pen, path);
        }
        using var icon = Theme.Icon(10f);
        TextRenderer.DrawText(g, Theme.Glyph.Search, icon, new Rectangle(Px(10), 0, Px(22), Height), Theme.TextSecondary, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
    }
}

/// <summary>
/// A text box in the app's style: white, with a soft rounded border like the cards and buttons, turning teal while typing,
/// and some room round the text. The TextBox inside is the one the page already uses; only where it is added changes.
/// </summary>
internal sealed class FieldFrame : DrawnControl
{
    public readonly TextBox Box;

    /// <param name="width">Like the height, at 100% display scaling.</param>
    public FieldFrame(TextBox box, int width, int height = 36)
    {
        Box = box;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        TabStop = false; // The Tab key goes to the text box itself, not to the frame first.
        box.BorderStyle = BorderStyle.None;
        box.BackColor = Color.White;
        Size = new Size(Px(width), Math.Max(Px(height), box.PreferredHeight + Px(12)));
        Margin = box.Margin;
        box.Margin = Padding.Empty;
        Cursor = Cursors.IBeam;
        Controls.Add(box);
        box.GotFocus += (_, _) => Invalidate();
        box.LostFocus += (_, _) => Invalidate();
        Click += (_, _) => box.Focus();
        Layout += (_, _) => box.SetBounds(Px(10), (Height - box.PreferredHeight) / 2, Width - Px(20), box.PreferredHeight);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.WindowBg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var focused = Box.Focused;
        using var path = Theme.Rounded(new Rectangle(1, 1, Width - 3, Height - 3), Px(6));
        using var fill = new SolidBrush(Color.White);
        using var pen = new Pen(focused ? Theme.Accent : Theme.Border, focused ? 2 : 1);
        g.FillPath(fill, path);
        g.DrawPath(pen, path);
    }
}

/// <summary>An empty page: a soft teal circle with an icon, a short heading and a line of help, centred in the space.</summary>
internal static class EmptyState
{
    public static void Draw(Graphics g, Rectangle area, string glyph, string title, string text)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var circle = Px(64);
        var textW = Math.Min(area.Width - Px(32), Px(360));
        var titleH = TextRenderer.MeasureText(g, title, Theme.CardTitle, new Size(textW, 0), TextFormatFlags.WordBreak).Height;
        var bodyH = TextRenderer.MeasureText(g, text, Theme.Body, new Size(textW, 0), TextFormatFlags.WordBreak).Height;
        var total = circle + Px(16) + titleH + Px(6) + bodyH;
        var y = area.Top + Math.Max(Px(16), (area.Height - total) / 2 - Px(20));
        var cx = area.Left + area.Width / 2;
        using (var b = new SolidBrush(Theme.AccentLight)) g.FillEllipse(b, cx - circle / 2, y, circle, circle);
        using (var icon = Theme.Icon(22f))
            TextRenderer.DrawText(g, glyph, icon, new Rectangle(cx - circle / 2, y, circle, circle), Theme.Accent,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        y += circle + Px(16);
        var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(g, title, Theme.CardTitle, new Rectangle(cx - textW / 2, y, textW, titleH), Theme.Text, flags);
        y += titleH + Px(6);
        TextRenderer.DrawText(g, text, Theme.Body, new Rectangle(cx - textW / 2, y, textW, bodyH), Theme.TextSecondary, flags);
    }
}

/// <summary>A control that fills its parent with an <see cref="EmptyState"/>.</summary>
internal sealed class EmptyStatePanel : DrawnControl
{
    private readonly string _glyph, _title, _text;

    public EmptyStatePanel(string glyph, string title, string text)
    {
        (_glyph, _title, _text) = (glyph, title, text);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Margin = Padding.Empty;
        AccessibleName = title + ". " + text;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Theme.CardBg);
        EmptyState.Draw(e.Graphics, ClientRectangle, _glyph, _title, _text);
    }
}
