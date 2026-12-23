using FocusGuard.Core;

namespace FocusGuard.Tray;

/// <summary>
/// One line above a list, the same on Apps and Websites: "Rules for …:", the choices in force, and a Change button
/// that opens the page with all of them. Websites also has its on switch here.
/// </summary>
internal sealed class RulesStrip : Card
{
    private readonly OneLine _summary = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly ToolTip _tip = new();

    public FlatButton Change { get; } = new("Change", FlatButton.Kind.Secondary, Theme.Glyph.Settings) { Anchor = AnchorStyles.Right, Margin = new Padding(8, 0, 0, 0) };

    public RulesStrip(string title, ToggleSwitch? toggle = null)
    {
        Padding = new Padding(16, 6, 10, 6);
        Margin = new Padding(0, 0, 0, 8);
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, BackColor = Theme.CardBg, Margin = Padding.Empty };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var name = Theme.Label(title + ":", Theme.BodyBold);
        name.Anchor = AnchorStyles.Left;
        name.Margin = new Padding(0, 0, 6, 0);
        grid.Controls.Add(name, 0, 0);
        grid.Controls.Add(_summary, 1, 0);
        if (toggle is not null)
        {
            toggle.Anchor = AnchorStyles.Right;
            toggle.Margin = new Padding(8, 0, 0, 0);
            grid.Controls.Add(toggle, 2, 0);
        }
        grid.Controls.Add(Change, 3, 0);
        Controls.Add(grid);
        _summary.SizeChanged += (_, _) => FitLater();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        FitLater();
    }

    /// <summary>After the layout that is under way, because the page is laid out again.</summary>
    private void FitLater()
    {
        if (IsHandleCreated) BeginInvoke(Fit);
    }

    /// <summary>Makes its row on the page as high as the choices need, which is up to three lines in a narrow window.</summary>
    private void Fit()
    {
        if (IsDisposed || _summary.Width < 50 || Parent is not TableLayoutPanel page) return;
        var text = _summary.GetPreferredSize(new Size(_summary.Width, 0)).Height;
        var height = Math.Max(LogicalToDeviceUnits(56), text + Padding.Vertical + Margin.Vertical + 2);
        var row = page.RowStyles[page.GetRow(this)];
        if (Math.Abs(row.Height - height) > 0.5f) row.Height = height;
    }

    /// <summary>Shows the choices in force. Only changes what's on screen when they've changed.</summary>
    public void Say(IEnumerable<string> parts)
    {
        var text = string.Join(" · ", parts);
        if (text.Length > 0) text = char.ToUpper(text[0]) + text[1..];
        if (_summary.Text == text) return;
        _summary.Text = text;
        FitLater();
        _tip.SetToolTip(_summary, text); // The whole line, where a narrow window cuts it short.
    }

    /// <summary>Text on one line, cut short with "…" where it doesn't fit. A Label would wrap it onto a second line.</summary>
    private sealed class OneLine : Control
    {
        public OneLine()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Font = Theme.Body;
            BackColor = Theme.CardBg;
            TabStop = false; // Nothing to do here, so Tab skips it.
            AccessibleRole = AccessibleRole.StaticText;
        }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Theme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>What the strip says for apps.</summary>
    public static IEnumerable<string> ForApps(StatusInfo s)
    {
        yield return s.Learning is not null ? "unsorted apps open while learning" : s.DefaultGroup == Group.Blocked ? "unsorted apps blocked" : "unsorted apps allowed";
        yield return s.AutoSortApps ? "new apps sorted for you" : "new apps wait for you";
        yield return s.StopStartupApps ? "blocked apps don't start with the PC" : "apps can start with the PC";
    }

    /// <summary>What the strip says for websites. The switch beside it says whether they're on.</summary>
    public static IEnumerable<string> ForWebsites(StatusInfo s)
    {
        if (s.WebsitesOn && s.SiteListsProblem is { } problem) { yield return problem; yield break; }
        if (!s.WebsitesOn) yield return "off";
        yield return s.SiteDefaultGroup == Group.Always ? "unsorted websites allowed" : "unsorted websites blocked";
        yield return s.OtherBrowsersBlocked || (s.DefaultGroup == Group.Blocked && s.Learning is null) ? "other browsers blocked" : "other browsers allowed";
        yield return s.BrowserGamesOff ? "browser games blocked" : "browser games allowed";
    }
}
