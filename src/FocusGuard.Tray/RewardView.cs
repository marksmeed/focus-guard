using System.Drawing.Drawing2D;
using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>The extra time a child can earn by revising, on their page: how far they are, and a button once there is some to start.</summary>
internal sealed class RewardView : Card
{
    private const int Side = 170, WordsLeft = 86;
    private readonly GlyphBadge _badge = new(46) { BackColor = Theme.CardBg, Glyph = Theme.Glyph.Star, Location = PxPoint(22, 17) };
    private readonly Label _head = Theme.Label("Extra time", Theme.Hint, Theme.TextSecondary);
    private readonly Label _title = Theme.Label("", Theme.CardTitle);
    private readonly Label _detail = Theme.Label("", Theme.Body, Theme.TextSecondary);
    private readonly FlatButton _start = new("Start now", FlatButton.Kind.Primary) { Visible = false };
    private readonly Progress _progress = new() { Visible = false };

    public RewardCard? Card { get; private set; }

    public RewardView(Func<Task> start)
    {
        _title.UseMnemonic = _detail.UseMnemonic = false;
        _head.Location = PxPoint(WordsLeft, 10);
        _title.Location = PxPoint(WordsLeft, 26);
        Controls.AddRange(new Control[] { _badge, _head, _title, _detail, _progress, _start });
        _start.Click += async (_, _) =>
        {
            _start.Enabled = false; // A second click would find nothing left to start.
            await start();
            if (!IsDisposed) _start.Enabled = true;
        };
        SizeChanged += (_, _) => Place(Width);
    }

    public void Set(RewardCard? card)
    {
        Card = card;
        if (card is null) return;
        _title.Text = card.Title;
        _detail.Text = card.Detail;
        _start.Visible = card.CanStart;
        _progress.Visible = !card.CanStart && !card.AllEarned && card.Until is null;
        _progress.Set(card.DoneMinutes, card.EarnMinutes);
        Place(Width);
    }

    /// <summary>How tall it is when it is this wide, with its words on as many lines as they need.</summary>
    public int HeightAt(int width)
    {
        Place(width);
        return Math.Max(Px(80), _detail.Bottom + Px(12));
    }

    private void Place(int width)
    {
        var side = _start.Visible || _progress.Visible ? Px(Side) + Px(18) : 0;
        _title.MaximumSize = _detail.MaximumSize = new Size(Math.Max(Px(100), width - Px(WordsLeft) - side - Px(18)), 0);
        _detail.Location = new Point(Px(WordsLeft), _title.Bottom + Px(1));
        var tall = Math.Max(Px(80), _detail.Bottom + Px(12));
        _start.Location = new Point(width - Px(18) - _start.Width, (tall - _start.Height) / 2);
        _progress.SetBounds(width - Px(18) - Px(Side), (tall - Px(36)) / 2, Px(Side), Px(36));
    }

    private sealed class Progress : DrawnControl
    {
        private int _done, _of = 1;

        public Progress()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.CardBg;
            TabStop = false;
            AccessibleRole = AccessibleRole.ProgressBar;
        }

        public void Set(int done, int of)
        {
            (_done, _of) = (done, Math.Max(1, of));
            AccessibleName = $"{_done} of {_of} minutes done";
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var part = (int)Math.Round((Width - 1) * Math.Min(1, _done / (double)_of));
            foreach (var (wide, colour) in new[] { (Width - 1, Theme.Border), (part > 0 ? Math.Max(part, Px(8)) : 0, Theme.Accent) })
            {
                if (wide == 0) continue;
                using var path = Theme.Rounded(new Rectangle(0, Px(4), wide, Px(8)), Px(4));
                using var fill = new SolidBrush(colour);
                g.FillPath(fill, path);
            }
            TextRenderer.DrawText(g, $"{Format.Minutes(_done)} of {Format.Minutes(_of)}", Theme.Hint, new Rectangle(0, Px(16), Width, Px(20)), Theme.TextSecondary, TextFormatFlags.Right | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        }
    }
}
