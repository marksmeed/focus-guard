using System.Drawing.Drawing2D;

namespace FocusGuard.Tray;

/// <summary>
/// The light teal bar along the bottom of the Now page (Mark's design): a heart, "FocusGuard is free." and a Donate
/// button. It sits outside the page's scrolling, so it stays in view in a small window. Now page only.
/// </summary>
internal sealed class DonateBar : Panel
{
    private static readonly Color Ink = ColorTranslator.FromHtml("#134E4A");
    private const string Heart = "\uEB52"; // HeartFill in Segoe Fluent Icons and Segoe MDL2 Assets
    private readonly FlatButton _donate = new("Donate", FlatButton.Kind.Primary);

    public event EventHandler? Donate;

    public DonateBar()
    {
        Dock = DockStyle.Bottom;
        Height = Px(64);
        BackColor = Theme.AccentLight;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        _donate.Height = Px(36);
        _donate.Width = Math.Max(_donate.Width, Px(112));
        _donate.Click += (_, _) => Donate?.Invoke(this, EventArgs.Empty);
        Controls.Add(_donate);
        AccessibleName = "FocusCollie is free. If it helps your family, please consider a donation.";
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        _donate.Location = new Point(ClientSize.Width - _donate.Width - LogicalToDeviceUnits(28), (ClientSize.Height - _donate.Height) / 2);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        using (var line = new Pen(Theme.Accent, Math.Max(1, LogicalToDeviceUnits(1))))
            g.DrawLine(line, 0, 0, ClientSize.Width, 0);

        var size = LogicalToDeviceUnits(34);
        var circle = new Rectangle(LogicalToDeviceUnits(18), (ClientSize.Height - size) / 2, size, size);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var fill = new SolidBrush(Theme.Accent)) g.FillEllipse(fill, circle);
        using (var icon = Theme.Icon(12f))
            TextRenderer.DrawText(g, Heart, icon, circle, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        var left = circle.Right + LogicalToDeviceUnits(14);
        var room = new Size(Math.Max(0, _donate.Left - left - LogicalToDeviceUnits(12)), ClientSize.Height);
        using var bold = new Font(Theme.Body.FontFamily, Theme.Body.Size, FontStyle.Bold);
        var first = TextRenderer.MeasureText("FocusCollie is free.", bold);
        var second = TextRenderer.MeasureText("If it helps your family, please consider a donation.", Theme.Body);
        var top = (ClientSize.Height - first.Height - second.Height) / 2;
        const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(g, "FocusCollie is free.", bold, new Rectangle(new Point(left, top), new Size(room.Width, first.Height)), Ink, flags);
        TextRenderer.DrawText(g, "If it helps your family, please consider a donation.", Theme.Body,
            new Rectangle(new Point(left, top + first.Height), new Size(room.Width, second.Height)), Ink, flags);
    }
}
