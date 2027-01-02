using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace FocusGuard.Setup;

/// <summary>The approved FocusGuard look (design spec v1), for the Setup wizard. Matches the tray app's Theme.</summary>
internal static class Ui
{
    public static readonly Color Accent = ColorTranslator.FromHtml("#0F766E");
    public static readonly Color AccentDark = ColorTranslator.FromHtml("#0B5E58");
    public static readonly Color AccentLight = ColorTranslator.FromHtml("#CCEDE9");
    public static readonly Color WindowBg = ColorTranslator.FromHtml("#F3F6F6");
    public static readonly Color Border = ColorTranslator.FromHtml("#DDE4E3");
    public static readonly Color Text = ColorTranslator.FromHtml("#1F2A2A");
    public static readonly Color TextSecondary = ColorTranslator.FromHtml("#4B5B5B");
    public static readonly Color Ok = ColorTranslator.FromHtml("#15803D");
    public static readonly Color Stop = ColorTranslator.FromHtml("#BE123C");
    public static readonly Color StopBg = ColorTranslator.FromHtml("#FFE4E6");

    private static readonly string Family = Installed("Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";
    private static readonly string Display = Installed("Segoe UI Variable Display") ? "Segoe UI Variable Display" : "Segoe UI Semibold";
    public static readonly string IconFamily = Installed("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

    public static readonly Font Body = new(Family, 10.5f);
    public static readonly Font BodyBold = new(Family, 10.5f, FontStyle.Bold);
    public static readonly Font Hint = new(Family, 9f);
    public static readonly Font Title = new(Display, 17f, FontStyle.Bold);
    public static Font Icon(float size) => new(IconFamily, size);

    private static Icon? _appIcon;
    private static Image? _mark;

    /// <summary>The FocusCollie logo for windows and the icon by the clock. Falls back to Windows' shield if it can't be read.</summary>
    public static Icon AppIcon => _appIcon ??= Load(s => { using var decoded = new Icon(s); return (Icon)decoded.Clone(); }) ?? SystemIcons.Shield;

    /// <summary>The logo as a picture, drawn in the teal header and title bars.</summary>
    public static Image? Mark => _mark ??= Load(s => { using var decoded = new Bitmap(s); return (Image)new Bitmap(decoded); });

    private static T? Load<T>(System.Func<System.IO.Stream, T> make) where T : class
    {
        try
        {
            var name = typeof(T) == typeof(Icon) ? "collie.ico" : "collie-mark.png";
            using var stream = typeof(Ui).Assembly.GetManifestResourceStream(name);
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

    public const string GlyphShield = "\uEA18";
    public const string GlyphCheck = "\uE73E";
    public const string GlyphError = "\uE783";

    private static bool Installed(string family)
    {
        using var fonts = new InstalledFontCollection();
        return fonts.Families.Any(f => string.Equals(f.Name, family, StringComparison.OrdinalIgnoreCase));
    }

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

    /// <param name="width">The widest it gets, at 100% scaling.</param>
    public static Label Para(string text, int width, Font? font = null, Color? color = null, int bottom = 8) => new()
    {
        Text = text, AutoSize = true, MaximumSize = PxSize(width, 0), Font = font ?? Body, ForeColor = color ?? Text,
        Margin = PxPad(0, 0, 0, bottom), BackColor = Color.Transparent,
    };
}

/// <summary>Flat button: primary (teal) or secondary (white with a border).</summary>
internal sealed class FlatButton : Button
{
    private bool _primary;

    public FlatButton(string text, bool primary)
    {
        FlatStyle = FlatStyle.Flat;
        Font = Ui.Body;
        Height = Px(34);
        Cursor = Cursors.Hand;
        Margin = PxPad(8, 0, 0, 0);
        Text = text;
        Primary = primary;
    }

    public bool Primary
    {
        get => _primary;
        set { _primary = value; ApplyColours(); }
    }

    public override string Text
    {
        get => base.Text;
        set
        {
            base.Text = value;
            Width = Math.Max(Px(96), TextRenderer.MeasureText(value ?? "", Ui.Body).Width + Px(36));
        }
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        ApplyColours();
    }

    private void ApplyColours()
    {
        var on = _primary && Enabled;
        FlatAppearance.BorderSize = on ? 0 : 1;
        FlatAppearance.BorderColor = Ui.Border;
        BackColor = on ? Ui.Accent : _primary ? Ui.Border : Color.White;
        ForeColor = on ? Color.White : Ui.Text;
        FlatAppearance.MouseOverBackColor = on ? Ui.AccentDark : Ui.WindowBg;
        FlatAppearance.MouseDownBackColor = on ? Ui.AccentDark : Ui.AccentLight;
    }
}

/// <summary>A PIN box with a teal focus border. A PIN is always hidden, because a child may be watching.</summary>
internal sealed class PinBox : Panel
{
    public readonly TextBox Box = new()
    {
        UseSystemPasswordChar = true, MaxLength = 12, Font = new Font(Ui.Body.FontFamily, 13f), BorderStyle = BorderStyle.None,
        Width = Px(190), Location = PxPoint(10, 9),
    };

    /// <param name="width">At 100% scaling.</param>
    public PinBox(bool digitsOnly = true, int width = 250)
    {
        Size = PxSize(width, 40);
        BackColor = Color.White;
        Margin = PxPad(0, 4, 0, 10);
        Box.Width = Px(width - 20);
        Controls.Add(Box);
        if (digitsOnly)
        {
            Box.KeyPress += (_, e) => { if (!char.IsControl(e.KeyChar) && (e.KeyChar < '0' || e.KeyChar > '9')) e.Handled = true; };
        }
        else
        {
            Box.UseSystemPasswordChar = false;
            Box.MaxLength = 254;
            Box.Font = Ui.Body;
            Box.Location = PxPoint(10, 11);
        }
        Box.GotFocus += (_, _) => Invalidate();
        Box.LostFocus += (_, _) => Invalidate();
        Click += (_, _) => Box.Focus();
    }

    public override string Text { get => Box.Text; set => Box.Text = value ?? ""; }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Box.Focused ? Ui.Accent : Ui.Border, Box.Focused ? 2 : 1);
        e.Graphics.DrawRectangle(pen, Box.Focused ? 1 : 0, Box.Focused ? 1 : 0, Width - (Box.Focused ? 2 : 1), Height - (Box.Focused ? 2 : 1));
    }
}

/// <summary>A selectable card: round initial avatar (or glyph), a name and a line under it.</summary>
internal sealed class ChoiceCard : DrawnControl
{
    private bool _selected;
    private bool _hover;

    public ChoiceCard(string title, string detail, string? glyph = null)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Title = title;
        Detail = detail;
        Text = title; // Not drawn from here: it is what screen readers read out.
        AccessibleName = title;
        AccessibleDescription = detail;
        AccessibleRole = AccessibleRole.RadioButton;
        Glyph = glyph;
        Size = PxSize(212, 64);
        Margin = PxPad(0, 0, 10, 10);
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    public string Title { get; }
    public string Detail { get; }
    public string? Glyph { get; }
    public object? Tag2 { get; set; }
    /// <summary>The account's own picture, drawn in the circle instead of its first letter.</summary>
    public Image? Picture { get; set; }

    public bool Selected
    {
        get => _selected;
        set { _selected = value; Invalidate(); }
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Space) OnClick(EventArgs.Empty);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Color.White);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new Rectangle(1, 1, Width - 3, Height - 3);
        using (var path = Ui.Rounded(r, Px(8)))
        using (var fill = new SolidBrush(_selected ? Color.FromArgb(236, 247, 245) : _hover ? Ui.WindowBg : Color.White))
        using (var pen = new Pen(_selected || Focused ? Ui.Accent : Ui.Border, _selected ? 2 : 1))
        {
            g.FillPath(fill, path);
            g.DrawPath(pen, path);
        }
        var avatar = new Rectangle(Px(12), (Height - Px(38)) / 2, Px(38), Px(38));
        using (var b = new SolidBrush(_selected ? Ui.Accent : Ui.AccentLight)) g.FillEllipse(b, avatar);
        var fore = _selected ? Color.White : Ui.Accent;
        if (Picture is not null)
        {
            using var clip = new GraphicsPath();
            clip.AddEllipse(avatar);
            var state = g.Save();
            g.SetClip(clip);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(Picture, avatar);
            g.Restore(state);
            if (_selected) using (var ring = new Pen(Ui.Accent, 2)) g.DrawEllipse(ring, avatar);
        }
        else if (Glyph is not null)
        {
            using var icon = Ui.Icon(14f);
            TextRenderer.DrawText(g, Glyph, icon, avatar, fore, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
        else
        {
            var letter = string.IsNullOrEmpty(Title) ? "?" : Title.Substring(0, 1).ToUpperInvariant();
            TextRenderer.DrawText(g, letter, Ui.BodyBold, avatar, fore, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
        var textW = Width - Px(70);
        TextRenderer.DrawText(g, Title, Ui.BodyBold, new Rectangle(Px(60), Height / 2 - Px(21), textW, Px(22)), Ui.Text,
            TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, Detail, Ui.Hint, new Rectangle(Px(60), Height / 2 + 1, textW, Px(18)), Ui.TextSecondary,
            TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
}

/// <summary>The teal left panel: white shield, product name and the list of steps (done = tick, current = filled pill, upcoming = ring).</summary>
internal sealed class StepPanel : DrawnControl
{
    private List<string> _steps = new();
    private int _current;

    public StepPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Ui.Accent;
        Width = Px(220);
    }

    public string Version { get; set; } = "";

    public void SetSteps(IEnumerable<string> steps, int current)
    {
        _steps = steps.ToList();
        _current = current;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Ui.Accent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Ui.DrawMark(g, new Rectangle(Px(26), Px(30), Px(40), Px(40)), 26f, Ui.GlyphShield);
        using (var name = new Font(Ui.Title.FontFamily, 15f, FontStyle.Bold))
            TextRenderer.DrawText(g, "FocusCollie", name, PxPoint(72, 36), Color.White);
        TextRenderer.DrawText(g, "Setup", Ui.Hint, PxPoint(74, 62), Ui.AccentLight);

        var y = Px(120);
        var pitch = Px(_steps.Count > 9 ? 34 : _steps.Count > 8 ? 36 : 40); // The version below it needs its room.
        for (var i = 0; i < _steps.Count; i++)
        {
            var row = new Rectangle(Px(16), y, Width - Px(32), Px(34));
            var dot = new Rectangle(row.X + Px(10), row.Y + Px(9), Px(16), Px(16));
            if (i == _current)
            {
                using var pill = Ui.Rounded(row, Px(17));
                using var b = new SolidBrush(Color.FromArgb(40, 255, 255, 255));
                g.FillPath(b, pill);
                using var white = new SolidBrush(Color.White);
                g.FillEllipse(white, dot);
            }
            else if (i < _current)
            {
                using var white = new SolidBrush(Color.White);
                g.FillEllipse(white, dot);
                using var tick = Ui.Icon(8f);
                TextRenderer.DrawText(g, Ui.GlyphCheck, tick, dot, Ui.Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            else
            {
                using var ring = new Pen(Ui.AccentLight, 1.5f);
                g.DrawEllipse(ring, dot);
            }
            var usual = i == _current ? Ui.BodyBold : Ui.Body;
            var room = row.Width - Px(40);
            using var smaller = new Font(usual.FontFamily, usual.SizeInPoints * 0.88f, usual.Style);
            var font = TextRenderer.MeasureText(_steps[i], usual, Size.Empty, TextFormatFlags.NoPadding).Width > room - Px(4) ? smaller : usual;
            TextRenderer.DrawText(g, _steps[i], font, new Rectangle(row.X + Px(36), row.Y, room, row.Height),
                i > _current ? Ui.AccentLight : Color.White, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            y += pitch;
        }
        TextRenderer.DrawText(g, "Version " + Version, Ui.Hint, new Rectangle(Px(24), Height - Px(36), Width - Px(40), Px(20)), Ui.AccentLight, TextFormatFlags.Left);
    }
}

/// <summary>One line of the Installing checklist: ring while waiting, teal dot while running, green tick when done, rose cross on failure.</summary>
internal sealed class CheckRow : DrawnControl
{
    public enum State { Waiting, Running, Done, Failed }
    private State _state;

    public CheckRow(string text)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        Text = text;
        Size = PxSize(420, 30);
        Margin = PxPad(0, 0, 0, 2);
    }

    public State Status
    {
        get => _state;
        set { _state = value; Invalidate(); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Color.White);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var dot = new Rectangle(Px(2), Px(6), Px(18), Px(18));
        switch (_state)
        {
            case State.Done:
                using (var b = new SolidBrush(Ui.Ok)) g.FillEllipse(b, dot);
                using (var tick = Ui.Icon(8f)) TextRenderer.DrawText(g, Ui.GlyphCheck, tick, dot, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                break;
            case State.Running:
                using (var ring = new Pen(Ui.Accent, 2f)) g.DrawEllipse(ring, dot);
                using (var b = new SolidBrush(Ui.Accent)) g.FillEllipse(b, Rectangle.Inflate(dot, -Px(5), -Px(5)));
                break;
            case State.Failed:
                using (var b = new SolidBrush(Ui.Stop)) g.FillEllipse(b, dot);
                TextRenderer.DrawText(g, "×", Ui.BodyBold, dot, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                break;
            default:
                using (var ring = new Pen(Ui.Border, 1.5f)) g.DrawEllipse(ring, dot);
                break;
        }
        TextRenderer.DrawText(g, Text, _state == State.Running ? Ui.BodyBold : Ui.Body, new Rectangle(Px(30), 0, Width - Px(30), Height),
            _state == State.Waiting ? Ui.TextSecondary : Ui.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
    }
}

/// <summary>A QR code with the white border scanners need, drawn on whole pixels so it stays sharp.</summary>
internal sealed class QrBox : DrawnControl
{
    private const int Border = 4;
    private string[]? _rows;
    private bool _waiting;

    public QrBox()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Color.White;
        AccessibleRole = AccessibleRole.Graphic;
        AccessibleName = "Code to scan with the phone";
    }

    /// <param name="rows">Rows of 0 and 1, or null while there is no code.</param>
    public void Show(string[]? rows, bool waiting = false)
    {
        (_rows, _waiting) = (rows, waiting);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Color.White);
        using (var pen = new Pen(Ui.Border)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        if (_rows is not { Length: > 0 } rows)
        {
            if (_waiting) TextRenderer.DrawText(g, "One moment…", Ui.Hint, ClientRectangle, Ui.TextSecondary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        var size = Math.Max(1, Math.Min(Width, Height) / (rows.Length + 2 * Border));
        var left = (Width - size * rows.Length) / 2;
        var top = (Height - size * rows.Length) / 2;
        for (var y = 0; y < rows.Length; y++)
            for (var x = 0; x < rows[y].Length; x++)
                if (rows[y][x] == '1') g.FillRectangle(Brushes.Black, left + x * size, top + y * size, size, size);
    }
}

/// <summary>One thing FocusGuard is doing now: a picture, a bold line and a smaller one that wraps.</summary>
internal sealed class InfoRow : DrawnControl
{
    private static readonly int Left0 = Px(50);
    private readonly string _glyph, _detail;

    /// <param name="width">At 100% scaling.</param>
    public InfoRow(string glyph, string title, string detail, int width)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        (_glyph, _detail) = (glyph, detail);
        Text = title;
        AccessibleName = title;
        AccessibleDescription = detail;
        AccessibleRole = AccessibleRole.StaticText;
        Margin = PxPad(0, 0, 0, 8);
        Size = new Size(Px(width), Px(10) + Ui.BodyBold.Height + DetailHeight(Px(width)) + Px(10));
    }

    private const TextFormatFlags Wrapped = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
    private int DetailHeight(int width) => TextRenderer.MeasureText(_detail, Ui.Hint, new Size(width - Left0 - Px(12), 0), Wrapped).Height;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Color.White);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = Ui.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), Px(8)))
        using (var fill = new SolidBrush(Ui.WindowBg))
            g.FillPath(fill, path);
        using var icon = Ui.Icon(13f);
        TextRenderer.DrawText(g, _glyph, icon, new Rectangle(Px(10), 0, Px(32), Height), Ui.Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(g, Text, Ui.BodyBold, new Rectangle(Left0, Px(9), Width - Left0 - Px(12), Ui.BodyBold.Height + 2), Ui.Text, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, _detail, Ui.Hint, new Rectangle(Left0, Px(10) + Ui.BodyBold.Height, Width - Left0 - Px(12), Height - Ui.BodyBold.Height - Px(12)), Ui.TextSecondary, Wrapped);
    }
}
