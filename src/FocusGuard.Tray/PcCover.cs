using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>
/// Covers every screen for someone who signed in outside the account hours, or while a parent has it locked, until it locks again: a clock, a morning or
/// night sky, and when the account can be used. A parent can type the PIN here. The service does the locking, so closing
/// this window gains nothing.
/// </summary>
internal sealed class PcCover : Form
{
    private enum View { Clock, Ask, Allow }

    /// <summary>Text on a small screen stays at least this many pixels high.</summary>
    private const float Smallest = 13f;
    private const int CardWide = 480;
    private const int Side = 32;
    internal const int Inside = CardWide - 2 * Side;

    private readonly Countdown _countdown;
    private readonly DateTimeOffset? _opensAt;
    private readonly bool _byParent, _pinOff;
    private readonly string _who;
    private readonly Func<DateTimeOffset> _now;
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 500 };

    private readonly SkyText _date, _clock, _hello, _opens, _note, _lock;
    private readonly SkyButton _askForMore, _parent;
    private readonly SkyCard _card;
    private readonly Label _title = Theme.Label("", Theme.PageTitle);
    private readonly Label _detail = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private readonly Segmented _minutes = new() { Width = Inside, Height = 40, Margin = new Padding(0, 6, 0, 16) };
    private readonly Label _minutesLabel = Theme.Label("For how long", Theme.BodyBold);
    private readonly Label _pinLabel = Theme.Label("Parent PIN", Theme.BodyBold);
    private readonly FlowLayoutPanel _pinRow = new() { AutoSize = true, WrapContents = false, BackColor = Color.White, Margin = new Padding(0, 6, 0, 8) };
    private readonly PinBox _pin = new PinBox { Margin = Padding.Empty }.SayWhenNotReady();
    private readonly FlatButton _allow = new("Allow", FlatButton.Kind.Primary) { Width = Inside - 292 - 12, Height = 40, Margin = new Padding(12, 0, 0, 0) };
    private readonly FlatButton _ask = new("Ask a parent", FlatButton.Kind.Primary) { Height = 40, Margin = new Padding(0, 0, 0, 8) };
    private readonly Label _result = new() { AutoSize = true, MaximumSize = new Size(Inside, 0), Font = Theme.Body, Margin = new Padding(0, 0, 0, 8), Visible = false };
    /// <summary>In place of the PIN box while the PIN is turned off here.</summary>
    private readonly LinkLabel _cannot = new()
    {
        Text = "I can't use my phone", AutoSize = true, Font = Theme.Body, LinkColor = Theme.Accent, ActiveLinkColor = Theme.AccentDark, Margin = new Padding(0, 0, 0, 8),
    };
    private readonly LinkLabel _back = new()
    {
        Text = "Back", AutoSize = true, Font = Theme.BodyBold, LinkColor = Theme.Accent, ActiveLinkColor = Theme.AccentDark, Margin = new Padding(0, 8, 0, 0),
    };

    private PcCoverWords _words;
    private Bitmap? _sky;
    private (string Screens, bool Night, bool Card)? _drawn;
    private string _screens = Screens();
    private readonly float _zoom;
    private View _view;
    private bool _done;

    /// <param name="who">Who to greet. Null for whoever is signed in.</param>
    /// <param name="now">Another clock, for pictures of the screen.</param>
    /// <param name="zoom">Windows' display scaling, for pictures. Null for what it really is.</param>
    public PcCover(PcTimeLeft time, string? who = null, Func<DateTimeOffset>? now = null, float? zoom = null)
    {
        _countdown = new Countdown(time.SecondsLeft);
        _opensAt = time.OpensAt;
        _byParent = time.ByParent;
        _pinOff = time.PinOff;
        _who = who ?? SignedInName.Get();
        _zoom = zoom ?? DeviceDpi / 96f;
        _now = now ?? (() => DateTimeOffset.Now);
        _words = PcCoverWords.For(_now(), _opensAt, _who, _byParent);
        Text = "FocusGuard account hours";
        AutoScaleMode = AutoScaleMode.None; // It is laid out from the size of the screen instead.
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        KeyPreview = true;
        BackColor = Theme.AccentDark;
        Font = Theme.Body;
        StartPosition = FormStartPosition.Manual;
        Bounds = Area;

        _date = new SkyText(this);
        _clock = new SkyText(this);
        _hello = new SkyText(this);
        _opens = new SkyText(this);
        _note = new SkyText(this);
        _lock = new SkyText(this);
        _askForMore = new SkyButton(this, "Ask for more time", Color.White, Theme.AccentDark);
        _parent = new SkyButton(this, "Parent is here", Theme.AccentDark, Color.White);
        _askForMore.Click += (_, _) => Go(View.Ask);
        _parent.Click += (_, _) => Go(View.Allow);

        _minutes.SetItems(PcTimeRequests.Choices, 0);
        _minutes.AccessibleName = "For how long";
        _title.MaximumSize = _detail.MaximumSize = new Size(Inside, 0);
        _detail.Margin = new Padding(0, 4, 0, 18);
        _pinRow.Controls.AddRange(new Control[] { _pin, _allow });
        _card = new SkyCard(this) { Padding = new Padding(Side, 28, Side, 24), Visible = false };
        // Each in its own row: Windows can change the order of controls that are hidden and shown again.
        var rows = new Control[] { _title, _detail, _minutesLabel, _minutes, _pinLabel, _pinRow, _cannot, _ask, _result, _back };
        for (var i = 0; i < rows.Length; i++) _card.Controls.Add(rows[i], 0, i);
        foreach (Control c in _card.Controls) c.Margin = new Padding(0, c.Margin.Top, 0, c.Margin.Bottom);
        // Windows' scaling makes its fonts bigger, so everything else in it has to grow as much.
        if (_zoom != 1) _card.Scale(new SizeF(_zoom, _zoom));
        _card.SizeChanged += (_, _) => PlaceCard();
        Controls.AddRange(new Control[] { _date, _clock, _hello, _opens, _note, _askForMore, _parent, _card, _lock });

        _allow.Click += async (_, _) => await AllowAsync();
        _ask.Click += async (_, _) => await AskAsync();
        _cannot.LinkClicked += async (_, _) => await ForgotPinAsync();
        _back.LinkClicked += (_, _) => Go(View.Clock);
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape && _view != View.Clock) Go(View.Clock); };
        FormClosing += (_, e) => { if (!_done && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; };
        if (_byParent)
        {
            _askForMore.Visible = false;
            _allow.Text = "Unlock";
        }
        Say();
        Arrange();
        _tick.Tick += (_, _) => Tick();
        _tick.Start();
        SizeChanged += (_, _) => Arrange();
        Shown += (_, _) => Activate();
        FormClosed += (_, _) => { _tick.Dispose(); _sky?.Dispose(); };
    }

    private static string Screens() => string.Join(" ", Screen.AllScreens.Select(s => $"{s.Bounds}{s.Primary}"));

    private static Rectangle Area => SystemInformation.VirtualScreen;

    /// <summary>False when the reason for the lock has changed, or whether the PIN works, so another cover is needed.</summary>
    public bool IsAbout(PcTimeLeft time) => time.ByParent == _byParent && time.PinOff == _pinOff;

    public void SetLeft(int seconds) => _countdown.Set(seconds);

    public void Finish()
    {
        _done = true;
        foreach (var open in OwnedForms) open.Close();
        Close();
    }

    // ---------- What it says ----------

    private void Tick()
    {
        if (Bounds != Area) Bounds = Area;
        if (_screens != Screens())
        {
            // Also when another screen of the same size becomes the main one.
            _screens = Screens();
            Arrange();
            Invalidate(true);
        }
        if (ActiveForm != this && !OwnedForms.Any(f => f.Visible)) BringToFront(); // A game or the taskbar may have come up in front.
        Say();
    }

    private void Say()
    {
        _words = PcCoverWords.For(_now(), _opensAt, _who, _byParent);
        var night = _words.Night;
        var ink = ColorTranslator.FromHtml(night ? "#F3FBF9" : "#0B3B38");
        var soft = ColorTranslator.FromHtml(night ? "#C4E2DC" : "#1F5450");
        _date.Set(_words.Date, soft);
        _clock.Set(_words.Clock, ink);
        _hello.Set(_words.Greeting, ink);
        _opens.Set(_words.Opens, ink, _words.OpensAt);
        _note.Set(_words.Note, soft);
        var left = _countdown.Seconds;
        _lock.Set(left == 0 ? "Locking now" : $"The screen locks in {PcTimeRequests.Left(left)}. Everything you had open stays open.", Color.White);
        if (_drawn is { } drawn && drawn != Wanted) Invalidate(true);
    }

    private void Go(View view)
    {
        if (view == _view) return;
        _view = view;
        SuspendLayout();
        var front = view == View.Clock;
        foreach (var c in new Control[] { _date, _hello, _opens, _note, _parent }) c.Visible = front;
        _askForMore.Visible = front && !_byParent; // More time doesn't end a parent's own lock.
        _title.Text = view == View.Allow && _byParent ? $"Unlock the account for {_who}?" : view == View.Allow ? $"Let {_who} use the account now?" : "How much more time?";
        _detail.Text = view == View.Allow && _pinOff ? "The parent PIN is turned off on this PC. Use the FocusGuard app on your phone instead."
            : view == View.Allow && _byParent ? "It stays locked until a parent unlocks it, here or on their phone."
            : view == View.Ask ? "A parent can say yes on their phone, or here with the PIN."
            : _words.OpensAt.Length > 0 ? $"Otherwise it can be used from {_words.OpensAt}." : "Otherwise it stays locked.";
        _pinLabel.Visible = _pinRow.Visible = view == View.Allow && !_pinOff;
        _cannot.Visible = view == View.Allow && _pinOff;
        _minutesLabel.Visible = _minutes.Visible = view == View.Ask || view == View.Allow && !_pinOff && !_byParent;
        _ask.Visible = view == View.Ask;
        _result.Visible = false;
        _pin.Text = "";
        AcceptButton = view switch { View.Allow when !_pinOff => _allow, View.Ask => _ask, _ => null };
        _card.Visible = !front;
        ResumeLayout();
        Arrange();
        Invalidate(true);
        if (view == View.Allow && !_pinOff) _pin.Box.Focus();
        else if (view == View.Allow) _back.Focus();
        else if (view == View.Ask) _ask.Focus();
        else (_byParent ? _parent : _askForMore).Focus();
    }

    // ---------- Where it goes ----------

    /// <summary>The main screen, from the corner of this window. The drawing is 1280 by 720 and grows or shrinks to it.</summary>
    private Rectangle Main
    {
        get
        {
            var main = Screen.PrimaryScreen?.Bounds ?? Bounds;
            return new Rectangle(main.X - Bounds.X, main.Y - Bounds.Y, main.Width, main.Height);
        }
    }

    private void Arrange()
    {
        if (_card is null) return; // Not built yet.
        var main = Main;
        var scale = Math.Min(main.Width / 1280f, main.Height / 720f);
        int Px(float size) => (int)Math.Round(size * scale);
        SuspendLayout();
        void Line(SkyText text, float top, float tall, float size, string family, bool strong)
        {
            var pixels = Math.Max(Smallest * _zoom, size * scale);
            text.SetFont(family, pixels, strong);
            text.Bounds = new Rectangle(main.X + Px(24), main.Y + Px(top), main.Width - 2 * Px(24), Math.Max(Px(tall), (int)(Smallest * _zoom * 1.4f)));
        }
        Line(_date, 66, 30, 22, SkyText.Plain, true);
        Line(_hello, 300, 44, 34, SkyText.Plain, true);
        Line(_opens, 350, 32, 22, SkyText.Plain, false);
        Line(_note, 384, 28, 18, SkyText.Plain, false);
        Line(_lock, 0, 24, 15, SkyText.Plain, false);
        _lock.Top = main.Bottom - Px(34) - _lock.Height;
        if (_view == View.Clock)
        {
            Line(_clock, 100, 186, 176, SkyText.Light, false);
            _clock.Centred = true;
        }
        else
        {
            _clock.SetFont(SkyText.Light, 64 * scale, false);
            _clock.Centred = false;
            _clock.Bounds = new Rectangle(main.X + Px(48), main.Y + Px(26), Px(180), Px(76));
        }
        var tall = Px(48);
        foreach (var button in new[] { _askForMore, _parent }) button.SetSize(Math.Max(Smallest * _zoom, 17 * scale), Px(26), tall);
        var gap = Px(14);
        var ask = _byParent ? 0 : _askForMore.Width + gap;
        var x = main.X + (main.Width - ask - _parent.Width) / 2;
        var y = _lock.Top - Px(16) - tall;
        _askForMore.Location = new Point(x, y);
        _parent.Location = new Point(x + ask, y);
        PlaceCard();
        ResumeLayout();
    }

    /// <summary>In the middle of what is above the line at the bottom.</summary>
    private void PlaceCard()
    {
        var main = Main;
        _card.Location = new Point(main.X + (main.Width - _card.Width) / 2, main.Y + Math.Max(8, (_lock.Top - main.Y - _card.Height) / 2));
    }

    // ---------- The sky ----------

    private (string, bool, bool) Wanted => ($"{ClientSize} {_screens}", _words.Night, _view != View.Clock);

    /// <summary>Draws the sky under a part of this window. The text and buttons use it too, so they have no edges.</summary>
    public void DrawSky(Graphics g, Rectangle part, Point to)
    {
        if (part.Width <= 0 || part.Height <= 0) return;
        if (_drawn != Wanted)
        {
            _drawn = Wanted;
            _sky?.Dispose();
            _sky = null;
            try { _sky = DrawnSky(); }
            catch (Exception ex) when (ex is ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException) { } // Too little memory: a plain colour.
        }
        if (_sky is null)
        {
            using var plain = new SolidBrush(Sky.Plain(_words.Night));
            g.FillRectangle(plain, new Rectangle(to, part.Size));
            // The line at the bottom is white, so it needs something dark behind it.
            using var ground = new SolidBrush(Theme.AccentDark);
            var low = Rectangle.Intersect(part, Rectangle.FromLTRB(0, _lock.Top - 8, ClientSize.Width, ClientSize.Height));
            if (!low.IsEmpty) g.FillRectangle(ground, low.X - part.X + to.X, low.Y - part.Y + to.Y, low.Width, low.Height);
            return;
        }
        g.DrawImage(_sky, new Rectangle(to, part.Size), part, GraphicsUnit.Pixel);
    }

    private Bitmap DrawnSky()
    {
        var sky = new Bitmap(Math.Max(1, ClientSize.Width), Math.Max(1, ClientSize.Height), PixelFormat.Format32bppRgb);
        try
        {
            using var on = Graphics.FromImage(sky);
            foreach (var s in Screen.AllScreens) Sky.Draw(on, new Rectangle(s.Bounds.X - Bounds.X, s.Bounds.Y - Bounds.Y, s.Bounds.Width, s.Bounds.Height), _words.Night, cornerClear: _view != View.Clock);
            return sky;
        }
        catch
        {
            sky.Dispose();
            throw;
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e) => DrawSky(e.Graphics, e.ClipRectangle, e.ClipRectangle.Location);

    // ---------- Asking and allowing ----------

    private int Minutes => _minutes.SelectedValue is int m ? m : 30;

    private void Result(bool ok, string text)
    {
        _result.ForeColor = ok ? Theme.Ok : Theme.Stop;
        _result.Text = text;
        _result.Visible = true;
    }

    private async Task AskAsync()
    {
        _ask.Enabled = false;
        var response = await PcTimeRequests.AskAsync(Minutes);
        if (IsDisposed) return;
        _ask.Enabled = !response.Ok;
        Result(response.Ok, response.Ok ? $"\u2713 Asked for {PcTimeRequests.Length(Minutes)}. Sign in again once a parent allows it." : response.Error ?? "The request didn't go through.");
    }

    /// <summary>For a parent without their phone: a new PIN set this way works here again, and unlocks the account.</summary>
    private async Task ForgotPinAsync()
    {
        string pin;
        using (var reset = new ForgotPinDialog())
        {
            if (reset.ShowDialog(this) != DialogResult.OK || IsDisposed) return;
            pin = reset.NewPin;
        }
        await AllowAsync(pin);
    }

    private async Task AllowAsync(string? pin = null)
    {
        _allow.Enabled = false;
        pin ??= _pin.Text;
        var response = _byParent ? await PcTimeRequests.UnlockAsync(pin) : await PcTimeRequests.AllowAsync(Minutes, pin);
        if (IsDisposed) return;
        _allow.Enabled = true;
        if (response.Ok)
        {
            Finish();
            if (_byParent) Toast.Pop("The account is unlocked", "It can be used at its usual times.");
            else Toast.Pop("The account can be used", $"For {PcTimeRequests.Length(Minutes)}.");
            return;
        }
        _pin.Text = "";
        _pin.Box.Focus();
        Result(false, response.Error ?? "That didn't work. Try again.");
    }
}

/// <summary>The sky and hills behind the cover's clock.</summary>
internal static class Sky
{
    public static Color Plain(bool night) => C(night ? "#0B2B33" : "#CFEDE6");

    private static Color C(string html) => ColorTranslator.FromHtml(html);

    /// <param name="cornerClear">Leaves out the cloud on the left, where the small clock goes.</param>
    public static void Draw(Graphics g, Rectangle screen, bool night, bool cornerClear)
    {
        var state = g.Save();
        g.SetClip(screen);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TranslateTransform(screen.X, screen.Y);
        var wide = screen.Width / 1280f;
        var high = screen.Height / 720f;
        var size = Math.Min(wide, high);
        using (var sky = new SolidBrush(Plain(night))) g.FillRectangle(sky, 0, 0, screen.Width, screen.Height);

        // Round things keep their shape on a screen of any shape, and only move with it.
        void At(float x, float y, Action draw)
        {
            var before = g.Save();
            g.TranslateTransform(x * wide, y * high);
            g.ScaleTransform(size, size);
            draw();
            g.Restore(before);
        }
        void Disc(Brush brush, float x, float y, float r) => g.FillEllipse(brush, x - r, y - r, 2 * r, 2 * r);

        if (night)
        {
            var random = new Random(4); // The same stars every time.
            for (var i = 0; i < 130; i++)
            {
                var (x, y) = (random.Next(20, 1260), random.Next(14, 430));
                var (r, light) = (random.Next(3) switch { 0 => 1.2f, 1 => 1.6f, _ => 2.2f }, random.Next(3) switch { 0 => 128, 1 => 178, _ => 230 });
                if (x is > 330 and < 950 && y > 50 || x is > 1010 and < 1170 && y is > 70 and < 215) continue; // Behind the words or the moon.
                using var star = new SolidBrush(Color.FromArgb(light, C("#D9F3EC")));
                At(x, y, () => Disc(star, 0, 0, r));
            }
            At(1085, 144, () =>
            {
                using var moon = new GraphicsPath();
                moon.AddArc(-52, -52, 104, 104, -90, -237.4f);
                moon.AddArc(22 - 45.65f, -12 - 45.65f, 91.3f, 91.3f, 61.2f, 180);
                moon.CloseFigure();
                using var light = new SolidBrush(C("#F6E7B4"));
                g.FillPath(light, moon);
            });
        }
        else
        {
            using var sun = new SolidBrush(C("#FBD36B"));
            using var cloud = new SolidBrush(C("#F8FCFB"));
            At(1040, 452, () => Disc(sun, 0, 0, 92));
            // Flat underneath, at the line the shapes are measured from.
            if (!cornerClear)
                At(200, 176, () =>
                {
                    g.IntersectClip(new RectangleF(-200, -200, 400, 200));
                    Disc(cloud, -37, -32, 46);
                    Disc(cloud, 36.3f, -46.5f, 44);
                    Disc(cloud, 80, -26, 26);
                    g.FillRectangle(cloud, -40, -40, 120, 40);
                });
            At(1080, 130, () =>
            {
                g.IntersectClip(new RectangleF(-200, -200, 400, 200));
                Disc(cloud, -47, -24, 33.2f);
                Disc(cloud, 6.7f, -33.3f, 34);
                Disc(cloud, 40, -20, 20);
                g.FillRectangle(cloud, -50, -30, 90, 30);
            });
        }

        void Hill(string colour, params float[] p)
        {
            var points = p.Chunk(2).Select(c => new PointF(c[0] * wide, c[1] * high)).ToArray();
            using var hill = new GraphicsPath();
            hill.AddBeziers(points);
            hill.AddLine(points[^1], new PointF(screen.Width, screen.Height));
            hill.AddLine(screen.Width, screen.Height, 0, screen.Height);
            hill.CloseFigure();
            using var brush = new SolidBrush(C(colour));
            g.FillPath(brush, hill);
        }
        Hill(night ? "#0F3D42" : "#8CCDBF", 0, 500, 180, 430, 330, 440, 520, 500, 710, 560, 900, 560, 1280, 455);
        Hill(night ? "#0B3236" : "#3E9C8D", 0, 575, 240, 500, 430, 570, 660, 572, 890, 574, 1060, 500, 1280, 560);
        Hill(night ? "#08272B" : "#0F766E", 0, 640, 300, 590, 620, 650, 820, 628, 1020, 606, 1150, 600, 1280, 630);
        g.Restore(state);
    }
}

/// <summary>One line of text on the sky. The end of it can stand out.</summary>
internal sealed class SkyText : Control
{
    public const string Plain = "Segoe UI";
    public const string Light = "Segoe UI Light";

    private readonly PcCover _cover;
    private string _strong = "";
    private Font _font = new(Plain, 12f, GraphicsUnit.Pixel);
    private Font _bold = new(Plain, 12f, FontStyle.Bold, GraphicsUnit.Pixel);

    public SkyText(PcCover cover)
    {
        _cover = cover;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        AccessibleRole = AccessibleRole.StaticText;
    }

    public bool Centred { get; set; } = true;

    public void Set(string text, Color colour, string strong = "")
    {
        if (Text == text && ForeColor == colour && _strong == strong) return;
        Text = text;
        ForeColor = colour;
        _strong = strong;
        AccessibleName = strong.Length > 0 ? $"{text} {strong}" : text;
        Invalidate();
    }

    public void SetFont(string family, float pixels, bool strong)
    {
        _font.Dispose();
        _bold.Dispose();
        _font = new Font(family, pixels, strong ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        _bold = new Font(family, pixels, FontStyle.Bold, GraphicsUnit.Pixel);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        _cover.DrawSky(g, Bounds, Point.Empty);
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        using var format = new StringFormat(StringFormat.GenericTypographic)
        {
            LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoClip,
        };
        var first = _strong.Length > 0 ? Text + " " : Text;
        var one = g.MeasureString(first, _font, PointF.Empty, format).Width;
        var two = _strong.Length > 0 ? g.MeasureString(_strong, _bold, PointF.Empty, format).Width : 0;
        var x = Centred ? Math.Max(0, (Width - one - two) / 2) : 0;
        using var ink = new SolidBrush(ForeColor);
        // A little spare width, because rounding could otherwise cut the last letter.
        g.DrawString(first, _font, ink, new RectangleF(x, 0, Math.Min(Width - x, one + 4), Height), format);
        if (two > 0) g.DrawString(_strong, _bold, ink, new RectangleF(x + one, 0, two + 4, Height), format);
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _font.Dispose(); _bold.Dispose(); }
        base.Dispose(disposing);
    }
}

/// <summary>A pill-shaped button on the sky.</summary>
internal sealed class SkyButton : Button
{
    private readonly PcCover _cover;
    private readonly Color _fill;
    private bool _hover;

    public SkyButton(PcCover cover, string text, Color fill, Color ink)
    {
        _cover = cover;
        _fill = fill;
        Text = text;
        ForeColor = ink;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
    }

    public void SetSize(float pixels, int side, int tall)
    {
        var old = Font;
        Font = new Font(SkyText.Plain, pixels, FontStyle.Bold, GraphicsUnit.Pixel);
        if (!ReferenceEquals(old, Theme.Body) && old.Unit == GraphicsUnit.Pixel) old.Dispose();
        Size = new Size(TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPadding).Width + 2 * side, tall);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        _cover.DrawSky(g, Bounds, Point.Empty);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var white = _fill.GetBrightness() > 0.9f;
        using (var path = Theme.Rounded(new Rectangle(1, 1, Width - 3, Height - 3), (Height - 3) / 2))
        using (var fill = new SolidBrush(_hover ? white ? Theme.AccentLight : Theme.Accent : _fill))
        using (var edge = new Pen(Color.White))
        {
            g.FillPath(fill, path);
            g.DrawPath(edge, path);
        }
        if (Focused && ShowFocusCues)
            using (var path = Theme.Rounded(new Rectangle(4, 4, Width - 9, Height - 9), (Height - 9) / 2))
            using (var ring = new Pen(ForeColor) { DashStyle = DashStyle.Dot })
                g.DrawPath(ring, path);
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, ForeColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }
}

/// <summary>The white card on the sky, with round corners.</summary>
internal sealed class SkyCard : TableLayoutPanel
{
    private readonly PcCover _cover;

    public SkyCard(PcCover cover)
    {
        _cover = cover;
        ColumnCount = 1;
        ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, PcCover.Inside));
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = Color.White;
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        _cover.DrawSky(e.Graphics, Bounds, Point.Empty);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Theme.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), 16);
        e.Graphics.FillPath(Brushes.White, path);
    }
}
